using System;
using System.Collections.Generic;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器帧的流式分帧器（解决旧版 1,524 次"17 字节消息接收错误"的同类问题）。
    ///
    /// <para>
    /// 【旧版到底错在哪】<br/>
    /// 旧版按**定长**读服务器回复，遇到 19 字节的 <c>_1</c> 报文就报
    /// "17字节消息接收错误，对等端口关闭了连接"（1,524 次，Docs/01 §5 缺陷 #2）。
    /// 读写器侧也有同类问题：错误日志里能看到
    /// <c>01 8B 06 00 A0 04 01 74 10 D7</c> 这种**粘包**（两个帧连在一起返回），
    /// 旧版当单帧处理 → 校验失败（~300 次，Docs/04 §4.2）。
    /// </para>
    ///
    /// <para>
    /// 【本类的做法】<br/>
    /// 维护一个累积缓冲，每次 <see cref="Append"/> 后循环调 <see cref="TryExtractFrame"/>：
    /// ① 找帧头 0xA0，丢弃前面的噪声；② 读 LEN 算总长；③ 不够就等下次（半包）；
    /// ④ 够了就切出一帧并从缓冲移除，**继续切下一帧**（不是只切一帧）。
    /// </para>
    ///
    /// <para>
    /// 【线程模型】非线程安全，按设计由单个连接的后台读线程独占使用。
    /// 需要跨线程读取缓冲内容时用 <see cref="PeekHex"/>（内部加锁快照）。
    /// </para>
    /// </summary>
    public class ReaderFrameParser
    {
        private readonly object _lock = new object();
        private readonly List<byte> _buffer = new List<byte>(8192);

        /// <summary>累计丢弃的噪声字节数（诊断用：持续增长说明帧头/波特率对不上）。</summary>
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

                // 防御：缓冲无限增长说明对端在发垃圾（或 LEN 语义与我们理解不同）。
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

                    // ① 找帧头，丢弃前面的噪声
                    int start = _buffer.IndexOf(ReaderFrame.Header);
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

                    // ② 至少要有 A0 + LEN 两个字节才能算总长
                    if (_buffer.Count < 2) return false;

                    byte len = _buffer[1];
                    int total = ReaderFrame.TotalLength(len);

                    // ③ LEN 明显非法：这个 0xA0 是假帧头（数据区里的 0xA0），跳过后重找
                    if (total < ReaderFrame.MinFrameLength || total > ReaderFrame.MaxFrameLength)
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

        /// <summary>缓冲内容快照的十六进制文本（诊断页"有 N 字节未成帧"提示用）。</summary>
        public string PeekHex()
        {
            lock (_lock)
            {
                if (_buffer.Count == 0) return string.Empty;
                byte[] snap = _buffer.ToArray();
                return ReaderFrame.ToHex(snap);
            }
        }
    }
}
