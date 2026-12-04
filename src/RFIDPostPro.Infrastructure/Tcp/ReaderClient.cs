using System;
using System.Net.Sockets;
using System.Threading;
using Kaleidoscope.Utils;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 单台 RFID 读写器的 TCP 客户端（每台一个实例）。
    ///
    /// <para>
    /// 【线程与锁模型（照抄 Kaleidoscope 库的现场口径）】<br/>
    /// · 所有公开方法内部 <c>lock (_sync)</c> 串行化——一台设备同时只会有一个
    ///   收发动作在跑，避免两个线程交错写同一 socket 把帧写乱；<br/>
    /// · 内部有界阻塞（≤ ConnectTimeoutMs / timeoutMs），<b>禁止在 UI 线程调</b>；<br/>
    /// · 读写任何异常都视为"连接已断"并立刻标记断开 + 清理 socket，
    ///   <b>不信任 <c>TcpClient.Connected</c></b>——那个属性只反映最后一次 IO 的状态，
    ///   拔网线后它仍然是 true，这是最容易骗过人的一个坑；<br/>
    /// · 断开后<b>本类不自动重连</b>，由上层 ConnectionMonitor 统一调度
    ///   （多入口各自重连会把对端连接打满，库里的 TcpChannel 也是这个纪律）。
    /// </para>
    ///
    /// <para>
    /// 【半包 / 粘包】每次读到的字节先塞进 <see cref="ReaderFrameParser"/>，
    /// 由它按 <c>A0 + LEN</c> 循环切帧。旧版按"一次读 = 一帧"处理，
    /// 遇到粘包就校验失败（Docs/04 §4.2 的 ~300 次）。
    /// </para>
    ///
    /// <para>
    /// 【帧级重试】<see cref="Transact"/> 内部按 <c>frameRetry</c> 次数重试：
    /// 超时或校验失败都算一次失败，但<b>不重连</b>（重连由上层管）。
    /// 重试用尽返回 null，上层据此记一条 WARN 并继续下一轮轮询，
    /// 绝不让单帧失败拖垮整台设备。
    /// </para>
    /// </summary>
    public sealed class ReaderClient : IReaderClient
    {
        private readonly ReaderConfig _cfg;
        private readonly IReaderChecksum _checksum;
        private readonly int _connectTimeoutMs;
        private readonly int _readTimeoutMs;
        private readonly int _frameRetry;

        /// <summary>连接管理与收发共用的锁（串行化，防交错写帧）。</summary>
        private readonly object _sync = new object();

        private TcpClient _tcp;
        private NetworkStream _stream;
        private readonly ReaderFrameParser _parser = new ReaderFrameParser();
        private readonly byte[] _rxBuffer = new byte[8192];

        private volatile bool _disposed;
        private volatile bool _connected;

        /// <summary>
        /// 最近一次错误文本。写入全部发生在持 <c>_sync</c> 的通讯路径里，
        /// 但读取刻意不加锁（见 <see cref="LastError"/> 注释）。
        /// </summary>
        private volatile string _lastError;

        public event EventHandler<bool> ConnectionChanged;

        /// <summary>帧级异常（校验失败 / 结构不合法），供诊断页标红。</summary>
        public event EventHandler<ReaderFrameIssueEventArgs> FrameIssue;

        /// <summary>
        /// 构造一台读写器的客户端。
        /// </summary>
        /// <param name="cfg">设备配置（不能为 null）</param>
        /// <param name="checksum">校验算法（null = 不校验）</param>
        /// <param name="connectTimeoutMs">连接超时</param>
        /// <param name="readTimeoutMs">单帧读超时</param>
        /// <param name="frameRetry">帧级重试次数（≥1）</param>
        public ReaderClient(ReaderConfig cfg, IReaderChecksum checksum,
            int connectTimeoutMs, int readTimeoutMs, int frameRetry)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));

            _cfg = cfg;
            _checksum = checksum ?? new ReaderChecksumNone();
            _connectTimeoutMs = Math.Max(200, connectTimeoutMs);
            _readTimeoutMs = Math.Max(50, readTimeoutMs);
            _frameRetry = Math.Max(1, frameRetry);
        }

        public ReaderConfig Config { get { return _cfg; } }

        public bool IsConnected { get { return _connected; } }

        /// <summary>
        /// 最近一次错误文本（给界面展示"为什么连不上"）。
        /// <para>
        /// 【为什么无锁读，绝不能用 lock (_sync)】<br/>
        /// 断线时 ReaderPoller 每一轮都在 <see cref="EnsureConnected"/> 里持锁做
        /// 最长 <c>ConnectTimeoutMs</c>（现场配置 3000ms）的连接尝试，ConnectionMonitor
        /// 的重连任务也在抢同一把锁。UI 线程（详情弹窗绑 Text / ToolTip）一旦跟着抢锁，
        /// 弹窗会整段卡死 3 秒——实测就是这样。字符串引用赋值本身是原子的，加 volatile
        /// 保证可见性即可；这个属性只用于展示，读到上一拍的值没有业务影响。
        /// </para>
        /// </summary>
        public string LastError
        {
            get { return _lastError; }
        }

        /// <summary>当前校验算法名（诊断页展示，让工程师确认配的是哪个）。</summary>
        public string ChecksumName { get { return _checksum.Name; } }

        /// <summary>缓冲里未成帧的字节数（诊断页"有 N 字节未成帧"提示）。</summary>
        public int BufferedBytes { get { return _parser.BufferedCount; } }

        /// <summary>累计切帧数 / 丢弃噪声字节数（诊断页）。</summary>
        public long ExtractedFrames { get { return _parser.ExtractedFrames; } }
        public long DiscardedBytes { get { return _parser.DiscardedBytes; } }

        public bool EnsureConnected()
        {
            lock (_sync)
            {
                return EnsureConnectedNoLock();
            }
        }

        /// <summary>
        /// 确保连接可用（调用方必须已持锁）。幂等：已连直接返回 true。
        /// </summary>
        private bool EnsureConnectedNoLock()
        {
            if (_disposed) return false;

            // 注意：这里刻意不用 TcpClient.Connected 作为"仍然在线"的判据——
            // 它只反映最后一次 IO 的状态，拔网线后仍为 true。真正的在线判据是
            // _connected 标志（由收发失败置 false）。Connected 只用来挡"已经 Close 的对象"。
            if (_tcp != null && _connected && _stream != null) return true;

            CleanupNoLock();

            TcpClient tcp = new TcpClient();
            tcp.ReceiveTimeout = _readTimeoutMs;
            tcp.SendTimeout = _readTimeoutMs;

            string err;
            if (!TimeoutConnector.TryConnect(tcp, _cfg.Ip, _cfg.Port, _connectTimeoutMs, out err))
            {
                try { tcp.Close(); } catch { }
                _lastError = err;
                SetConnected(false);
                return false;
            }

            _tcp = tcp;
            _stream = tcp.GetStream();

            // 短间隔 KeepAlive：拔网线/对端断电这类静默断连靠它才能在秒级被发现
            TcpKeepAlive.Configure(tcp);

            _parser.Clear();          // 新连接不能继承上一条连接的残包
            _lastError = null;
            SetConnected(true);
            return true;
        }

        public ReaderFrame Transact(byte[] frame, int timeoutMs)
        {
            if (frame == null || frame.Length == 0) return null;

            lock (_sync)
            {
                if (_disposed) return null;

                for (int attempt = 1; attempt <= _frameRetry; attempt++)
                {
                    if (!EnsureConnectedNoLock()) return null;

                    ReaderFrame reply = TransactOnceNoLock(frame, timeoutMs, out bool fatal);
                    if (reply != null) return reply;

                    // fatal = 连接层错误（对端关闭/写失败），重试没有意义，直接返回
                    if (fatal) return null;

                    // 非致命（超时/校验失败）：已清缓冲，重试一次
                    if (attempt < _frameRetry)
                        Thread.Sleep(20);
                }
                return null;
            }
        }

        /// <summary>
        /// 单次收发。返回 null 时通过 <paramref name="fatal"/> 区分"连接坏了"和"这帧没成"。
        /// </summary>
        private ReaderFrame TransactOnceNoLock(byte[] frame, int timeoutMs, out bool fatal)
        {
            fatal = false;
            try
            {
                _stream.Write(frame, 0, frame.Length);
                _stream.Flush();
            }
            catch (Exception ex)
            {
                _lastError = "发送失败：" + ex.Message;
                fatal = true;
                MarkDisconnectedNoLock();
                return null;
            }

            long deadline = Environment.TickCount + Math.Max(50, timeoutMs);
            while (true)
            {
                // ① 先从缓冲里切完整帧
                byte[] raw;
                while (_parser.TryExtractFrame(out raw))
                {
                    ReaderFrame f = ReaderFrame.Parse(raw);
                    if (f == null)
                    {
                        // 结构不合法（长度/字段对不上）：切掉继续找下一帧，同时让诊断页看见
                        RaiseFrameIssue(raw, "帧结构不合法（已丢弃）", false);
                        continue;
                    }

                    if (!_checksum.Verify(raw))
                    {
                        // 校验失败：丢弃该帧继续切下一帧（不中断连接）——Docs/04 §4.2 对策 3
                        _lastError = "校验失败（算法 " + _checksum.Name + "）：" + ReaderFrame.ToHex(raw);
                        RaiseFrameIssue(raw, "校验失败（算法 " + _checksum.Name + "）", true);
                        continue;
                    }
                    return f;
                }

                // ② 缓冲不够，继续读
                int remain = (int)(deadline - Environment.TickCount);
                if (remain <= 0)
                {
                    _lastError = "等待应答超时（" + timeoutMs + "ms）";
                    return null;                                    // 非致命
                }

                try
                {
                    _stream.ReadTimeout = Math.Min(remain, 500);
                    int n = _stream.Read(_rxBuffer, 0, _rxBuffer.Length);
                    if (n <= 0)
                    {
                        _lastError = "对端关闭连接";
                        fatal = true;
                        MarkDisconnectedNoLock();
                        return null;
                    }
                    _parser.Append(_rxBuffer, n);
                }
                catch (System.IO.IOException)
                {
                    // ReadTimeout 到点会抛 IOException：这是正常的"暂时没数据"，继续等
                    if (Environment.TickCount >= deadline)
                    {
                        _lastError = "等待应答超时（" + timeoutMs + "ms）";
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    _lastError = "接收失败：" + ex.Message;
                    fatal = true;
                    MarkDisconnectedNoLock();
                    return null;
                }
            }
        }

        public bool SendOnly(byte[] frame)
        {
            if (frame == null || frame.Length == 0) return false;

            lock (_sync)
            {
                if (_disposed) return false;
                if (!EnsureConnectedNoLock()) return false;

                try
                {
                    _stream.Write(frame, 0, frame.Length);
                    _stream.Flush();
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = "发送失败：" + ex.Message;
                    MarkDisconnectedNoLock();
                    return false;
                }
            }
        }

        public void Disconnect()
        {
            lock (_sync)
            {
                CleanupNoLock();
                SetConnected(false);
            }
        }

        public void Dispose()
        {
            _disposed = true;

            // 限时抢锁：拿不到就锁外强断网，保证关窗/退出不被后台连接拖死
            // （口径来自 Kaleidoscope DeviceServiceBase / TcpChannel 的 Dispose 纪律）
            if (Monitor.TryEnter(_sync, 300))
            {
                try
                {
                    CleanupNoLock();
                    SetConnected(false);
                }
                finally
                {
                    Monitor.Exit(_sync);
                }
            }
            else
            {
                try { if (_tcp != null) _tcp.Close(); } catch { }
            }
        }

        // ---------- 内部 ----------

        /// <summary>清理连接资源（调用方必须已持锁）。</summary>
        private void CleanupNoLock()
        {
            try { if (_stream != null) _stream.Close(); } catch { }
            try { if (_tcp != null) _tcp.Close(); } catch { }

            _stream = null;
            _tcp = null;
            _parser.Clear();
        }

        private void MarkDisconnectedNoLock()
        {
            CleanupNoLock();
            SetConnected(false);
        }

        /// <summary>状态边沿触发（防事件风暴：只在翻转时抛一次）。</summary>
        private void SetConnected(bool value)
        {
            if (_connected == value) return;

            _connected = value;
            EventHandler<bool> handler = ConnectionChanged;
            if (handler == null) return;

            try { handler(this, value); }
            catch { /* 订阅方异常不影响通讯线程 */ }
        }

        /// <summary>帧级异常上报（订阅方异常一律吞掉，绝不影响通讯）。</summary>
        private void RaiseFrameIssue(byte[] raw, string note, bool checksumFailure)
        {
            EventHandler<ReaderFrameIssueEventArgs> handler = FrameIssue;
            if (handler == null) return;

            ReaderFrameIssueEventArgs e = new ReaderFrameIssueEventArgs();
            e.Raw = raw;
            e.Note = note;
            e.IsChecksumFailure = checksumFailure;

            try { handler(this, e); }
            catch { }
        }
    }
}
