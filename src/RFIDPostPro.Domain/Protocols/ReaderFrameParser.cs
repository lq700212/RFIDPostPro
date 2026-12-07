using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器帧的流式分帧器（解决旧版 1,524 次"17 字节消息接收错误"的同类问题）。
    ///
    /// <para>
    /// 【旧版到底错在哪】旧版把一次读取当成一帧，遇到粘包（两帧连在一起返回）
    /// 就当单帧处理，校验失败（约 300 次）。
    /// </para>
    ///
    /// <para>
    /// 【本类的做法】维护一个累积缓冲，每次 <see cref="Append"/> 后循环调
    /// <see cref="TryExtractFrame"/>：① 找帧头，丢弃前面的噪声；② 读 LEN 算总长
    /// （口径来自帧格式）；③ 不够就等下次（半包）；④ 够了就切出一帧并继续切下一帧。
    /// </para>
    ///
    /// <para>
    /// 【只切不验】校验位不在这里验——切出来的帧交给通讯层验，验不过的帧带着原始
    /// 字节进诊断页，现场才能区分"分帧错位"和"校验算法不对"。
    /// </para>
    ///
    /// <para>
    /// 【线程模型】非线程安全，按设计由单个连接的后台读线程独占使用；
    /// 需要跨线程读缓冲内容时用 <see cref="PeekHex"/>（内部加锁快照）。
    /// </para>
    /// </summary>
    public class ReaderFrameParser
    {
        private readonly object _lock = new object();
        private readonly List<byte> _buffer = new List<byte>(8192);
        private readonly FrameFormatSettings _format;

        /// <param name="format">帧格式（LEN 口径、帧头、最短帧长都取自它）。</param>
        public ReaderFrameParser(FrameFormatSettings format)
        {
            if (format == null) throw new ArgumentNullException(nameof(format));
            _format = format;
        }

        /// <summary>累计丢弃的噪声字节数（诊断用：持续增长说明帧头或波特率对不上）。</summary>
        public long DiscardedBytes { get; private set; }

        /// <summary>累计切出的完整帧数。</summary>
        public long ExtractedFrames { get; private set; }

        /// <summary>当前缓冲里的字节数。</summary>
        public int BufferedCount
        {
            get { lock (_lock) { return _buffer.Count; } }
        }

        /// <summary>清空缓冲（重连时调，防上一次的残包污染新连接）。</summary>
        public void Clear()
        {
            lock (_lock) { _buffer.Clear(); }
        }

        /// <summary>追加收到的原始字节（后台读线程调）。</summary>
        public void Append(byte[] data, int count)
        {
            if (data == null || count <= 0) return;
            lock (_lock)
            {
                for (int i = 0; i < count; i++)
                    _buffer.Add(data[i]);

                // 防御：缓冲无限增长说明对端在发垃圾（或 LEN 口径配错了）。
                // 超过 64KB 直接清空并计数，宁可丢数据也不要吃掉整机内存。
                if (_buffer.Count > 65536)
                {
                    DiscardedBytes += _buffer.Count;
                    _buffer.Clear();
                }
            }
        }

        /// <summary>
        /// 从缓冲里切出下一个完整帧。半包时返回 false（等下次 Append）。
        /// </summary>
        public bool TryExtractFrame(out byte[] frame)
        {
            frame = null;
            lock (_lock)
            {
                while (true)
                {
                    if (_buffer.Count == 0) return false;

                    // ① 有帧头的协议：找帧头（请求帧头或任一应答帧头），丢弃前面的噪声
                    if (_format.HasHeader)
                    {
                        int start = IndexOfAnyHeader();
                        if (start < 0)
                        {
                            DiscardedBytes += _buffer.Count;
                            _buffer.Clear();
                            return false;
                        }
                        if (start > 0)
                        {
                            DiscardedBytes += start;
                            _buffer.RemoveRange(0, start);
                        }
                    }

                    // ② 至少要有 LEN 那个字节才能算总长
                    if (_buffer.Count <= _format.LengthIndex) return false;

                    int total = ReaderFrame.TotalLength(_buffer[_format.LengthIndex], _format);

                    // ③ LEN 明显非法：这是假帧头（或没有帧头时失步了），丢一个字节重找
                    if (total < _format.MinFrameLength || total > ReaderFrame.MaxFrameLength)
                    {
                        DiscardedBytes++;
                        _buffer.RemoveAt(0);
                        continue;
                    }

                    // ④ 半包：等后续字节
                    if (_buffer.Count < total) return false;

                    // ⑤ 切出完整帧
                    frame = new byte[total];
                    _buffer.CopyTo(0, frame, 0, total);
                    _buffer.RemoveRange(0, total);
                    ExtractedFrames++;
                    return true;
                }
            }
        }

        /// <summary>
        /// 把刚切出来、但校验不过的帧"退回"缓冲并丢掉它的第一个字节，让调用方重新找帧。
        /// <para>
        /// 只给<b>没有帧头</b>的协议用：那种协议靠 LEN 同步，一旦错位就只能逐字节退着找，
        /// 直接丢弃整帧会把后面合法的帧一起丢掉。有帧头的协议不需要（下一步自然重新找帧头）。
        /// </para>
        /// </summary>
        public void Resync(byte[] frame)
        {
            if (frame == null || frame.Length <= 1) return;

            lock (_lock)
            {
                _buffer.InsertRange(0, frame);
                _buffer.RemoveAt(0);
            }
        }

        /// <summary>缓冲里第一个候选帧头的位置（找不到为 -1）。</summary>
        private int IndexOfAnyHeader()
        {
            HashSet<byte> headers = _format.HeaderSet;
            for (int i = 0; i < _buffer.Count; i++)
            {
                if (headers.Contains(_buffer[i])) return i;
            }
            return -1;
        }

        /// <summary>缓冲内容快照的十六进制文本（诊断页"有 N 字节未成帧"提示用）。</summary>
        public string PeekHex()
        {
            lock (_lock)
            {
                if (_buffer.Count == 0) return string.Empty;
                return HexTemplate.ToHex(_buffer.ToArray());
            }
        }
    }
}
