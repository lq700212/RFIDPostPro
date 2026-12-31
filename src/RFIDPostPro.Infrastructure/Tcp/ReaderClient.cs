using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 单台读写器的通讯客户端（每台一个实例，按设备的连接方式挂不同的字节链路）。
    ///
    /// <para>
    /// 【线程与锁模型（照抄 Kaleidoscope 库的现场口径）】
    /// <list type="bullet">
    /// <item>每个连接一条常驻读线程：只管"收字节 → 分帧 → 验校验 → 交给等待者"，
    ///   绝不发命令（发了就要等应答，等应答又得靠它自己读，必然死锁）；</item>
    /// <item>所有"发送 + 等应答"在 <c>_io</c> 锁内串行，一台设备同一时刻只有一个事务，
    ///   不会写乱 socket；</item>
    /// <item>连接管理单独一把 <c>_connLock</c>；给界面看的 <see cref="IsConnected"/> 与
    ///   <see cref="LastError"/> 都是无锁读（断线时轮询线程会持锁做 3 秒连接尝试，
    ///   界面线程跟着抢锁会卡死——v0.0.13 修过这个坑）；</item>
    /// <item>读写任何异常都视为"连接已断"并立刻标记断开 + 清理链路；
    ///   <b>不信任 <c>TcpClient.Connected</c></b>——那个属性只反映最后一次 IO 的状态。</item>
    /// <item>断开后本类<b>不自动重连</b>，由上层 ConnectionMonitor 统一调度。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 【怎么认"这一条的应答"】帧里带到达时刻。事务开始时记下起点，只接受起点之后
    /// 到达、且命令字与本次请求匹配的帧；上一条命令的迟到应答会被自然跳过。
    /// </para>
    ///
    /// <para>
    /// 【心跳】采集一直在轮询时不需要心跳（设备在应答就是活的）；超过半个心跳周期
    /// 没有任何收发时才发一条心跳命令，连续 3 次无应答就断开等重连。
    /// 拔网线、设备死机这类"连着但不回话"只能靠它发现。
    /// </para>
    /// </summary>
    public sealed class ReaderClient : IReaderClient
    {
        /// <summary>心跳连续无应答这么多次就判定设备掉线。</summary>
        private const int HeartbeatMissLimit = 3;

        private readonly ReaderSettings _settings;
        private readonly FrameFormatSettings _format;
        private readonly IFrameChecksum _checksum;
        private readonly IByteLink _link;
        private readonly int _connectTimeoutMs;
        private readonly int _readTimeoutMs;
        private readonly int _frameRetry;
        private readonly int _address;

        /// <summary>发送 + 等应答的串行锁。</summary>
        private readonly object _io = new object();

        /// <summary>连接管理锁。</summary>
        private readonly object _connLock = new object();

        private readonly ReaderFrameParser _parser;
        private readonly ConcurrentQueue<ReaderFrame> _frames = new ConcurrentQueue<ReaderFrame>();
        private readonly SemaphoreSlim _frameSignal = new SemaphoreSlim(0);
        private readonly byte[] _rxBuffer = new byte[8192];

        private readonly byte[] _heartbeatFrame;
        private readonly byte _heartbeatCommand;
        private readonly int _heartbeatIntervalMs;
        private System.Threading.Timer _heartbeatTimer;
        private int _heartbeatMiss;

        private Thread _readerThread;
        private volatile bool _readerRunning;

        /// <summary>连接代数：重连一次加一。旧读线程退出时靠它判断"我是不是已经被新连接取代"。</summary>
        private int _generation;

        private volatile bool _disposed;
        private volatile bool _connected;
        private volatile string _lastError;

        /// <summary>当前是否有事务在等应答；只有这时读线程才把帧放进等待队列。</summary>
        private volatile bool _waiting;
        private long _waitStartTick;

        /// <summary>最近一次收发时刻（心跳据此判断设备是否空闲）。</summary>
        private long _lastIoTick;

        public event EventHandler<bool> ConnectionChanged;
        public event EventHandler<ReaderFrameIssueEventArgs> FrameIssue;
        public event EventHandler<ReaderFrameEventArgs> FrameArrived;
        public event EventHandler<string> Notice;

        /// <summary>
        /// 构造一台读写器的客户端（内部使用，外部一律走
        /// <see cref="ReaderClientFactory.Create"/>，由它按连接方式配好链路并启动心跳）。
        /// </summary>
        /// <param name="cfg">设备配置（连接方式、地址、串口）</param>
        /// <param name="settings">全局读写器配置（帧格式、命令模板、超时、心跳）</param>
        /// <param name="link">字节链路</param>
        internal ReaderClient(ReaderConfig cfg, ReaderSettings settings, IByteLink link)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (link == null) throw new ArgumentNullException(nameof(link));

            Config = cfg;
            _settings = settings;
            _format = settings.Frame ?? new FrameFormatSettings();
            _checksum = _format.CreateChecksum();
            _link = link;

            _connectTimeoutMs = Math.Max(200, settings.ConnectTimeoutMs);
            _readTimeoutMs = Math.Max(50, settings.ReadTimeoutMs);
            _frameRetry = Math.Max(1, settings.FrameRetry);
            _address = cfg.EffectiveAddress(settings.Address);

            _parser = new ReaderFrameParser(_format);

            // 心跳帧只依赖设备地址，构造时渲染一次长期复用
            _heartbeatIntervalMs = Math.Max(0, settings.HeartbeatIntervalSeconds) * 1000;
            _heartbeatFrame = null;
            _heartbeatCommand = 0;
            if (_heartbeatIntervalMs > 0 && settings.Commands != null
                && !string.IsNullOrWhiteSpace(settings.Commands.Heartbeat))
            {
                string error;
                _heartbeatFrame = ReaderCommandSet.BuildFrame(settings.Commands.Heartbeat,
                    ReaderCommandSet.BaseVariables(_address, settings), _format, _checksum, out error);

                if (_heartbeatFrame == null)
                    _heartbeatIntervalMs = 0;
                else
                    _heartbeatCommand = _heartbeatFrame[_format.PrefixLength - 1];
            }

            // 服务端模式：对端什么时候接入不受我们控制，接入后立刻开始读
            TcpServerLink server = link as TcpServerLink;
            if (server != null)
                server.PeerConnected += OnPeerConnected;
        }

        public ReaderConfig Config { get; private set; }

        public bool IsConnected { get { return _connected; } }

        /// <summary>
        /// 最近一次错误文本（给界面展示"为什么连不上"）。
        /// 无锁读，理由见类注释；写入全部发生在持锁路径内，字符串引用赋值本身是原子的。
        /// </summary>
        public string LastError
        {
            get { return _lastError; }
        }

        /// <summary>当前校验算法名（诊断页展示）。</summary>
        public string ChecksumName { get { return _checksum.Name; } }

        /// <summary>缓冲里未成帧的字节数。</summary>
        public int BufferedBytes { get { return _parser.BufferedCount; } }

        /// <summary>累计切帧数 / 丢弃噪声字节数。</summary>
        public long ExtractedFrames { get { return _parser.ExtractedFrames; } }
        public long DiscardedBytes { get { return _parser.DiscardedBytes; } }

        // ==================== 连接 ====================

        public bool EnsureConnected()
        {
            lock (_connLock)
            {
                if (_disposed) return false;
                if (_connected && _link.IsOpen) return true;

                StopReaderNoLock();

                string error;
                if (!_link.Open(_connectTimeoutMs, out error))
                {
                    _lastError = error;
                    SetConnected(false);
                    return false;
                }

                // 新连接不能继承上一条连接的残包与旧帧
                _parser.Clear();
                DrainFrames();
                Interlocked.Exchange(ref _heartbeatMiss, 0);
                _lastIoTick = Environment.TickCount;

                StartReaderNoLock();

                _lastError = null;
                SetConnected(true);

                QueueStartupCommands();
                return true;
            }
        }

        private void StartReaderNoLock()
        {
            int generation = ++_generation;
            _readerRunning = true;

            Thread thread = new Thread(() => ReadLoop(generation));
            thread.IsBackground = true;
            thread.Name = "ReaderClient.Read." + (Config == null ? "?" : Config.Id);
            thread.Start();

            _readerThread = thread;
        }

        private void StopReaderNoLock()
        {
            _readerRunning = false;
            _generation++;          // 让旧读线程知道"别再管连接状态"
            try { _link.Close(); } catch { }
            DrainFrames();
        }

        /// <summary>
        /// 读线程主体：收字节 → 分帧 → 验校验 → 交给等待者。只收不发。
        /// </summary>
        private void ReadLoop(int generation)
        {
                    string reason = LocCore.T("对端关闭连接");
            long linkGeneration = LinkGeneration();

            try
            {
                while (_readerRunning && !_disposed)
                {
                    int n = _link.Read(_rxBuffer, 0, _rxBuffer.Length, 200);
                    if (n < 0) break;
                    if (n == 0) continue;

                    _parser.Append(_rxBuffer, n);

                    byte[] raw;
                    while (_parser.TryExtractFrame(out raw))
                        HandleFrame(raw);
                }
            }
            catch (Exception ex)
            {
                        reason = LocCore.F("接收失败：{0}", ex.Message);
            }

            // ---- 线程退出后的收尾（C# 不允许在 finally 里 return，所以放在这里）----
            // 已被新连接取代（重连 / 主动断开）就什么都不动，别把新连接关掉
            if (generation != Volatile.Read(ref _generation)) return;

            lock (_connLock)
            {
                if (generation != Volatile.Read(ref _generation)) return;

                if (_disposed)
                {
                    try { _link.Close(); } catch { }
                    SetConnected(false);
                    return;
                }

                // 服务端模式：旧连接断的同时对端已经重连上了（链路的接入代数变了）。
                // 这时不能关链路，直接用新连接接着读，连接状态也不用翻转。
                if (LinkGeneration() != linkGeneration)
                {
                    _parser.Clear();
                    DrainFrames();
                    StartReaderNoLock();
                    return;
                }

                if (_readerRunning) _lastError = reason;
                try { _link.Close(); } catch { }
                SetConnected(false);
            }
        }

        /// <summary>连续重同步次数（只对没有帧头的协议计数）。</summary>
        private int _resyncStreak;

        private void HandleFrame(byte[] raw)
        {
            long tick = Environment.TickCount;

            ReaderFrame frame = ReaderFrame.Parse(raw, _format);
            bool broken = frame == null || !frame.VerifyChecksum(_format, _checksum);

            if (broken)
            {
                if (frame == null)
                {
                RaiseIssue(raw, LocCore.T("帧结构不合法（已丢弃）"), false);
                }
                else
                {
                    _lastError = LocCore.F("校验失败（算法 {0}）：{1}", _checksum.Name, HexTemplate.ToHex(raw));
                RaiseIssue(raw, LocCore.F("校验失败（算法 {0}）", _checksum.Name), true);
                }

                // 没有帧头的协议靠 LEN 同步，错位后只能退一个字节重新找，
                // 直接丢整帧会把后面合法的帧一起丢掉。连续太多次说明缓冲里全是噪声，清空。
                if (!_format.HasHeader)
                {
                    if (++_resyncStreak > 256)
                    {
                        _parser.Clear();
                        _resyncStreak = 0;
                    }
                    else
                    {
                        _parser.Resync(raw);
                    }
                }
                return;
            }

            _resyncStreak = 0;
            frame.ReceivedTick = tick;
            frame.ReceivedAt = DateTime.Now;

            // 只有事务在等的时候才入队，其余帧只通知订阅者（被动接收 / 诊断），不积压
            if (_waiting && unchecked(tick - Volatile.Read(ref _waitStartTick)) >= 0)
            {
                _frames.Enqueue(frame);
                _frameSignal.Release();
            }

            EventHandler<ReaderFrameEventArgs> handler = FrameArrived;
            if (handler != null)
            {
                try { handler(this, new ReaderFrameEventArgs(frame)); } catch { }
            }
        }

        /// <summary>链路的接入代数（非服务端模式恒为 0）。</summary>
        private long LinkGeneration()
        {
            TcpServerLink server = _link as TcpServerLink;
            return server == null ? 0 : server.AcceptGeneration;
        }

        private void OnPeerConnected()
        {
            // 监听线程触发的：对端接入了，立刻开始读（否则要等下一次重连检查）
            if (_connected || _disposed) return;
            try { System.Threading.Tasks.Task.Run(() => { try { EnsureConnected(); } catch { } }); } catch { }
        }

        // ==================== 收发 ====================

        public ReaderFrame Transact(byte[] frame, byte command, int timeoutMs)
        {
            if (frame == null || frame.Length == 0) return null;

            lock (_io)
            {
                if (_disposed) return null;

                for (int attempt = 1; attempt <= _frameRetry; attempt++)
                {
                    if (!EnsureConnected()) return null;

                    bool fatal;
                    ReaderFrame reply = TransactOnce(frame, command, timeoutMs, out fatal);
                    if (reply != null) return reply;

                    if (fatal) return null;         // 连接层错误：重试没有意义

                    // 超时（非致命）：稍等后重试一次
                    if (attempt < _frameRetry)
                        Thread.Sleep(20);
                }
                return null;
            }
        }

        public List<ReaderFrame> TransactMulti(byte[] frame, byte command, int timeoutMs,
            Func<ReaderFrame, bool> endPredicate, Action<ReaderFrame> onFrame = null)
        {
            List<ReaderFrame> list = new List<ReaderFrame>();
            if (frame == null || frame.Length == 0) return list;

            lock (_io)
            {
                if (_disposed) return list;
                if (!EnsureConnected()) return list;

                BeginWait();
                try
                {
                    _link.Write(frame, 0, frame.Length);
                    _lastIoTick = Environment.TickCount;

                    long deadline = Environment.TickCount + Math.Max(100, timeoutMs);
                    while (true)
                    {
                        ReaderFrame f;
                        while (TryTakeReply(command, out f))
                        {
                            list.Add(f);

                            // 流式交付：盘存标签帧一到就回调（上层立即交管道/上报），不等结束帧或超时。
                            // 回调异常不能拖垮收发事务（不当作"发送失败"），但也不能静默丢标签：
                            // 写一条通知日志，否则「某工位读不到」查无实据。
                            if (onFrame != null)
                            {
                                try { onFrame(f); }
                                catch (Exception ex)
                                {
                                    RaiseNotice(LocCore.F("处理上传帧异常：{0}", ex.Message));
                                }
                            }

                            if (endPredicate != null && endPredicate(f)) return list;
                        }

                        int remain = unchecked((int)(deadline - Environment.TickCount));
                        if (remain <= 0)
                        {
                            if (list.Count == 0) _lastError = LocCore.F("等待应答超时（{0}ms）", timeoutMs);
                            return list;
                        }

                        _frameSignal.Wait(Math.Min(remain, 50));
                    }
                }
                catch (Exception ex)
                {
                    _lastError = LocCore.F("发送失败：{0}", ex.Message);
                    DisconnectAfterFailure();
                    return list;
                }
                finally
                {
                    _waiting = false;
                }
            }
        }

        public bool SendOnly(byte[] frame)
        {
            if (frame == null || frame.Length == 0) return false;

            lock (_io)
            {
                if (_disposed) return false;
                if (!EnsureConnected()) return false;

                try
                {
                    _link.Write(frame, 0, frame.Length);
                    _lastIoTick = Environment.TickCount;
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = LocCore.F("发送失败：{0}", ex.Message);
                    DisconnectAfterFailure();
                    return false;
                }
            }
        }

        /// <summary>
        /// 单次收发。返回 null 时通过 <paramref name="fatal"/> 区分"连接坏了"和"这一帧没等到"。
        /// 调用方必须已持 <c>_io</c> 锁。
        /// </summary>
        private ReaderFrame TransactOnce(byte[] frame, byte command, int timeoutMs, out bool fatal)
        {
            fatal = false;
            BeginWait();

            try
            {
                _link.Write(frame, 0, frame.Length);
                _lastIoTick = Environment.TickCount;

                long deadline = Environment.TickCount + Math.Max(50, timeoutMs);
                while (true)
                {
                    ReaderFrame reply;
                    if (TryTakeReply(command, out reply)) return reply;

                    int remain = unchecked((int)(deadline - Environment.TickCount));
                    if (remain <= 0)
                    {
                    _lastError = LocCore.F("等待应答超时（{0}ms）", timeoutMs);
                        return null;            // 非致命
                    }

                    _frameSignal.Wait(Math.Min(remain, 50));
                }
            }
            catch (Exception ex)
            {
                    _lastError = LocCore.F("接收失败：{0}", ex.Message);
                fatal = true;
                DisconnectAfterFailure();
                return null;
            }
            finally
            {
                _waiting = false;
            }
        }

        /// <summary>开始一次等待：清掉上一次事务残留的帧，记下起点。</summary>
        private void BeginWait()
        {
            DrainFrames();
            _waitStartTick = Environment.TickCount;
            _waiting = true;
        }

        /// <summary>从等待队列取本命令的应答；别的命令的迟到应答直接丢掉。</summary>
        private bool TryTakeReply(byte command, out ReaderFrame reply)
        {
            ReaderFrame f;
            while (_frames.TryDequeue(out f))
            {
                if (f.IsReplyTo(command, _format))
                {
                    reply = f;
                    return true;
                }
            }

            reply = null;
            return false;
        }

        private void DrainFrames()
        {
            ReaderFrame discarded;
            while (_frames.TryDequeue(out discarded)) { }
            while (_frameSignal.Wait(0)) { }
        }

        public void Disconnect()
        {
            // 外部主动断开（停止采集 / 配置热更 / 换绑）：原因明确写上，
            // 避免把上一次轮询超时的 LastError 误当成这次断开的原因。
            DisconnectCore(LocCore.T("主动断开（停止采集/重新配置）"), true);
        }

        /// <summary>
        /// 出错路径内部使用：<c>_lastError</c> 已由调用方写成具体原因（发送失败 / 心跳超限），
        /// 这里只负责关链路，不再覆盖原因。
        /// </summary>
        private void DisconnectAfterFailure()
        {
            DisconnectCore(null, false);
        }

        private void DisconnectCore(string reason, bool overwriteReason)
        {
            lock (_connLock)
            {
                if (overwriteReason && _connected)
                    _lastError = reason;

                StopReaderNoLock();
                SetConnected(false);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 限时抢连接锁：拿不到就锁外强断链路，保证关窗 / 退出不被后台连接拖死
            if (Monitor.TryEnter(_connLock, 300))
            {
                try
                {
                    StopReaderNoLock();
                    SetConnected(false);
                }
                finally
                {
                    Monitor.Exit(_connLock);
                }
            }
            else
            {
                _readerRunning = false;
                try { _link.Close(); } catch { }
            }

            DisposeTimer();
            try { _link.Dispose(); } catch { }
            try { _frameSignal.Dispose(); } catch { }
        }

        // ==================== 心跳 ====================

        /// <summary>启动心跳定时器（由工厂在构造完成后调用，避免构造期间触发回调）。</summary>
        internal void StartHeartbeat()
        {
            if (_heartbeatIntervalMs <= 0 || _heartbeatFrame == null) return;

            lock (_connLock)
            {
                if (_heartbeatTimer != null || _disposed) return;
                _heartbeatTimer = new System.Threading.Timer(OnHeartbeatTick, null, _heartbeatIntervalMs, _heartbeatIntervalMs);
            }
        }

        private void DisposeTimer()
        {
            System.Threading.Timer timer = _heartbeatTimer;
            _heartbeatTimer = null;
            try { if (timer != null) timer.Dispose(); } catch { }
        }

        private void OnHeartbeatTick(object state)
        {
            if (_disposed || !_connected) return;

            try { System.Threading.Tasks.Task.Run(() => HeartbeatOnce()); } catch { }
        }

        private void HeartbeatOnce()
        {
            if (_disposed || !_connected) return;

            // 最近半个周期内还有收发，说明设备在被正常访问，不用探活
            if (unchecked(Environment.TickCount - _lastIoTick) < _heartbeatIntervalMs / 2) return;

            // 有事务正在进行（说明有人在用这台设备），同样跳过
            if (!Monitor.TryEnter(_io)) return;

            try
            {
                if (_disposed || !_connected) return;

                bool fatal;
                ReaderFrame reply = TransactOnce(_heartbeatFrame, _heartbeatCommand, _readTimeoutMs, out fatal);
                if (reply != null)
                {
                    Interlocked.Exchange(ref _heartbeatMiss, 0);
                    return;
                }

                if (fatal) return;        // 连接已断，重连交给 ConnectionMonitor

                int miss = Interlocked.Increment(ref _heartbeatMiss);
                if (miss >= HeartbeatMissLimit)
                {
                    _lastError = LocCore.F("心跳连续 {0} 次无应答，已断开等待重连", HeartbeatMissLimit);
                RaiseNotice(LocCore.F("设备[{0}] {1}", Config.Name ?? Config.Id, _lastError));
                    DisconnectAfterFailure();
                }
            }
            finally
            {
                Monitor.Exit(_io);
            }
        }

        // ==================== 初始化命令 ====================

        /// <summary>
        /// 连接成功后，在后台依次下发初始化命令（设蜂鸣器、临时功率等）。
        /// 与轮询共用 <c>_io</c> 锁串行，谁先拿到锁谁先发，顺序不影响结果。
        /// </summary>
        private void QueueStartupCommands()
        {
            if (_settings.Commands == null) return;

            string[] templates = _settings.StartupCommandList;
            if (templates.Length == 0) return;

            try
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(_address, _settings);

                    for (int i = 0; i < templates.Length; i++)
                    {
                        string template = templates[i];
                        if (_disposed || !_connected) return;

                        string error;
                        byte[] frame = ReaderCommandSet.BuildFrame(template, vars, _format, _checksum, out error);
                        if (frame == null)
                        {
                    RaiseNotice(LocCore.F("启动命令「{0}」无效：{1}", template, error));
                            continue;
                        }

                        bool fatal;
                        ReaderFrame reply;
                        lock (_io)
                        {
                            if (_disposed || !_connected) return;
                            reply = TransactOnce(frame, frame[_format.PrefixLength - 1], _readTimeoutMs, out fatal);
                        }

                        if (fatal) return;
                        if (reply == null)
                    RaiseNotice(LocCore.F("启动命令「{0}」没有收到应答", template));
                        else if (!reply.IsSuccess(_format))
                    RaiseNotice(LocCore.F("启动命令「{0}」设备返回：{1}", template, ReaderErrorCode.Describe(reply.StatusCode)));
                    }
                });
            }
            catch
            {
                // 任务排不上（进程正在退出）就算了，初始化命令不是必需的
            }
        }

        // ==================== 内部 ====================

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

        private void RaiseIssue(byte[] raw, string note, bool checksumFailure)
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

        private void RaiseNotice(string message)
        {
            EventHandler<string> handler = Notice;
            if (handler == null) return;
            try { handler(this, message); } catch { }
        }
    }

    /// <summary>按设备的连接方式创建读写器客户端。</summary>
    public static class ReaderClientFactory
    {
        public static IReaderClient Create(ReaderConfig cfg, ReaderSettings settings)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));

            IByteLink link;
            switch (cfg.TransportValue)
            {
                case ReaderTransport.Serial:
                    link = new SerialLink(cfg.SerialPort, cfg.BaudRate);
                    break;

                case ReaderTransport.TcpServer:
                    link = new TcpServerLink(cfg.Port, cfg.Ip);
                    break;

                default:
                    link = new TcpClientLink(cfg.Ip, cfg.Port);
                    break;
            }

            ReaderClient client = new ReaderClient(cfg, settings, link);
            client.StartHeartbeat();
            return client;
        }
    }
}
