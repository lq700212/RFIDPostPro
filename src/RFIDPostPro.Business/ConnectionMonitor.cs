using System;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 连接监控与退避重连（Docs/03 §3.6、Docs/04 §4.1）。
    ///
    /// <para>
    /// 【旧版为什么会出现 9,828 次重连失败】<br/>
    /// 旧版在固定 2 秒周期里"连不上就立刻再连"，服务器短暂不可用时
    /// 每秒打两次连接请求，形成重连风暴。对端（或中间交换机）被 SYN 淹没后
    /// 更连不上，于是日志里连续刷几十条"与服务器重连失败"。
    /// </para>
    ///
    /// <para>
    /// 【本类的对策：指数退避】<br/>
    /// 首次失败后等 5 秒，再失败等 10 秒，再失败 20 秒，上限 30 秒
    /// （Docs/04 §4.1 的 5→10→20→30）。连上后立刻重置退避计数。
    /// 这样服务器恢复的瞬间（最多 30 秒内）就能重连上，
    /// 而断线期间对端只看到零星几次连接尝试。
    /// </para>
    ///
    /// <para>
    /// 【心跳周期必须大于连接超时，否则会"活锁"】<br/>
    /// Docs/03 §3.6 特别提醒过这一点：如果心跳 2 秒而连接超时 3 秒，
    /// 每轮心跳都在"正在连接"状态里被下一轮打断，永远连不上。
    /// 本类用<b>独立 Timer + Task.Run 执行重连</b>解决：
    /// 心跳只负责"发现该连的、派一个后台任务去连"，
    /// 连接本身慢不慢都不阻塞心跳周期。
    /// </para>
    ///
    /// <para>
    /// 【断线绝不弹窗】Docs/07 §4.4：旧版 9,828 次失败如果每次都弹窗，
    /// 操作员会被打断到无法工作。本类只抛事件，由界面变灯 + 记日志。
    /// </para>
    /// </summary>
    public class ConnectionMonitor : IDisposable
    {
        /// <summary>心跳周期（毫秒）。</summary>
        private const int HeartbeatMs = 2000;

        /// <summary>退避起始（毫秒）。</summary>
        private const int BackoffStartMs = 5000;

        /// <summary>读写器退避上限（毫秒）。</summary>
        private const int BackoffMaxMs = 30000;

        /// <summary>MES 退避上限（毫秒），来自 <c>mes.reconnectMaxBackoffMs</c>。</summary>
        private readonly int _mesBackoffMaxMs;

        /// <summary>
        /// 重连失败日志的节流间隔（毫秒）。
        /// 首次失败立即记一条；同一原因之后每 10 分钟最多记一条，原因变化立即记。
        /// 退避封顶 30 秒后重试仍在继续，但长期断网（MES 或未接线的设备）时
        /// 按固定轮次重复写会持续刷满实时日志，节流后只保留"开始失败 / 原因变化 / 阶段提醒"。
        /// </summary>
        private const int FailNoticeIntervalMs = 10 * 60 * 1000;

        private readonly object _lock = new object();
        private readonly List<IReaderClient> _readers = new List<IReaderClient>();
        private IMesClient _mes;
        private Timer _timer;
        private volatile bool _disposed;

        /// <param name="mesBackoffMaxMs">MES 重连退避上限（毫秒）；≤0 用默认 30 秒</param>
        public ConnectionMonitor(int mesBackoffMaxMs = 30000)
        {
            _mesBackoffMaxMs = mesBackoffMaxMs > 0 ? mesBackoffMaxMs : BackoffMaxMs;
        }

        /// <summary>每台设备的下次尝试时刻（Environment.TickCount）。</summary>
        private readonly Dictionary<string, long> _nextAttempt = new Dictionary<string, long>();

        /// <summary>每台设备的连续失败次数（决定退避档位）。</summary>
        private readonly Dictionary<string, int> _failCount = new Dictionary<string, int>();

        /// <summary>每台设备本次连接的建立时刻（Environment.TickCount）。</summary>
        /// <remarks>
        /// 断开时用它算"活了多久"：连上 200ms 就断和连上 30 秒被心跳判死，
        /// 是完全不同的两类故障，日志里必须能区分。
        /// </remarks>
        private readonly Dictionary<string, long> _connectedAt = new Dictionary<string, long>();

        /// <summary>每台设备上次输出"重连失败"日志的时刻（Environment.TickCount），用于节流。</summary>
        private readonly Dictionary<string, long> _failNoticeAt = new Dictionary<string, long>();

        /// <summary>每台设备上次输出"重连失败"日志时的原因（原因变化时立即重新提示）。</summary>
        private readonly Dictionary<string, string> _failNoticeReason = new Dictionary<string, string>();

        /// <summary>
        /// 正在后台连接中的设备 Id。
        /// <para>
        /// 【为什么必须有】连接超时 3 秒比心跳周期 2 秒长。没有这个占位集合时，
        /// 心跳会在同一个连接尝试还没结束时再派一个，同一台设备出现多条并发连接：
        /// 退避时间被后完成的尝试反复覆盖（第 5 次失败比正常早来 25 秒），
        /// 未接线的设备每 2 秒多占一个 socket；真设备还可能因"多客户端互踢"而断线。
        /// 派发前 Add、连接结束（成功/失败/异常）Remove，保证同一设备同时只有一个尝试。
        /// </para>
        /// </summary>
        private readonly HashSet<string> _connecting = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>MES 是否正在后台连接中（同上，防止慢连接时心跳重复派发）。</summary>
        private bool _mesConnecting;

        /// <summary>
        /// 是否暂停了 MES 自动重连（MES 报文对照诊断期间由 <see cref="SetMesPaused"/> 置位）。
        /// 暂停时心跳不派发新的重连；断开现有连接由调用方负责。
        /// </summary>
        private bool _mesPaused;

        private long _mesNextAttempt;
        private int _mesFailCount;

        /// <summary>MES 上次输出"重连失败"日志的时刻（Environment.TickCount），用于节流。</summary>
        private long _mesFailNoticeAt;

        /// <summary>MES 上次输出"重连失败"日志时的原因（原因变化时立即重新提示）。</summary>
        private string _mesFailNoticeReason;

        /// <summary>连接状态变化（设备 Id + 是否已连接）。在后台线程触发。</summary>
        public event EventHandler<ConnectionStateEventArgs> ReaderStateChanged;

        /// <summary>MES 连接状态变化。在后台线程触发。</summary>
        public event EventHandler<bool> MesStateChanged;

        /// <summary>重连尝试的结果通知（用于日志：只记边沿，不刷屏）。</summary>
        public event EventHandler<string> ReconnectNotice;

        /// <summary>当前各设备的连续失败次数（界面"详情"展示用）。</summary>
        public int GetFailCount(string readerId)
        {
            lock (_lock)
            {
                int n;
                return _failCount.TryGetValue(readerId ?? "", out n) ? n : 0;
            }
        }

        /// <summary>注册要监控的设备（必须在 Start 前调）。</summary>
        public void AddReader(IReaderClient reader)
        {
            if (reader == null || reader.Config == null) return;

            lock (_lock)
            {
                _readers.Add(reader);
                _nextAttempt[reader.Config.Id] = 0;      // 0 = 立即允许尝试
                _failCount[reader.Config.Id] = 0;
            }

            // 订阅设备自身的边沿事件，转发给界面（统一从本类出，界面只订一个源）
            reader.ConnectionChanged += OnReaderConnectionChanged;
        }

        /// <summary>设置 MES 客户端（可 null = 不监控）。</summary>
        public void SetMesClient(IMesClient mes)
        {
            _mes = mes;
            if (mes != null)
                mes.ConnectionChanged += OnMesConnectionChanged;
        }

        /// <summary>
        /// 暂停/恢复 MES 自动重连（MES 报文对照诊断期间用）。
        /// <para>
        /// 【为什么】诊断的对照组是独立连接；生产连接还在自动重连的话，
        /// 诊断跑一半就会冒出第二条连接，既抢服务端单连接名额又把结论搅乱
        /// （2026-12-18 现场：生产连接在线时对照组被 RST，误判成端口不接受本机）。
        /// </para>
        /// <para>恢复时清空失败计数与退避，下一轮心跳立即重连。</para>
        /// </summary>
        public void SetMesPaused(bool paused)
        {
            lock (_lock)
            {
                _mesPaused = paused;
                if (!paused)
                {
                    _mesFailCount = 0;
                    _mesNextAttempt = 0;
                    _mesFailNoticeReason = null;
                }
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_timer != null) return;
                _timer = new Timer(Tick, null, HeartbeatMs, HeartbeatMs);
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (_timer != null) _timer.Dispose();
                _timer = null;
            }
        }

        /// <summary>手动"立即重连"（界面按钮）：清掉退避，下一轮心跳立刻尝试。</summary>
        public void ForceReconnect(string readerId)
        {
            lock (_lock)
            {
                if (readerId == null)
                {
                    List<string> keys = new List<string>(_nextAttempt.Keys);
                    for (int i = 0; i < keys.Count; i++)
                    {
                        _nextAttempt[keys[i]] = 0;
                        _failCount[keys[i]] = 0;
                    }
                    _mesNextAttempt = 0;
                    _mesFailCount = 0;
                }
                else
                {
                    _nextAttempt[readerId] = 0;
                    _failCount[readerId] = 0;
                }
            }
        }

        private void Tick(object state)
        {
            if (_disposed) return;

            List<IReaderClient> snapshot;
            lock (_lock)
            {
                snapshot = new List<IReaderClient>(_readers);
            }

            long now = Environment.TickCount;

            for (int i = 0; i < snapshot.Count; i++)
            {
                IReaderClient r = snapshot[i];
                if (r == null || r.Config == null) continue;

                // 已连接：这里什么都不做。探活由 ReaderClient 自己的心跳负责
                // （连续无应答它会自己断开），本类只负责"断了以后重连"。
                // IsConnected 是无锁的只读状态，不会卡心跳线程。
                if (r.IsConnected) continue;

                string id = r.Config.Id;
                long due;
                lock (_lock)
                {
                    if (!_nextAttempt.TryGetValue(id, out due)) due = 0;
                    // 已有连接任务在跑（3 秒超时期间会跨过至少一个 2 秒心跳）：
                    // 不能再派一个，否则并发重连、退避失效。
                    if (_connecting.Contains(id)) continue;
                    if (unchecked(now - due) < 0) continue;   // 还没到重试时刻

                    _connecting.Add(id);                      // 先占位再派发
                }

                // 关键：连接动作丢到后台任务，心跳周期绝不被阻塞（防活锁）
                IReaderClient target = r;
                System.Threading.Tasks.Task.Run(() => TryConnectReader(target));
            }

            // MES 重连（HTTP 每次请求自成一次连接、"不上报"根本没有连接，都不需要重连）
            IMesClient mes = _mes;
            if (mes != null && mes.NeedsReconnect && !mes.IsConnected)
            {
                bool dispatch;
                lock (_lock)
                {
                    dispatch = !_mesPaused && !_mesConnecting && unchecked(now - _mesNextAttempt) >= 0;
                    if (dispatch) _mesConnecting = true;
                }

                if (dispatch)
                {
                    IMesClient target = mes;
                    System.Threading.Tasks.Task.Run(() => TryConnectMes(target));
                }
            }
        }

        private void TryConnectReader(IReaderClient reader)
        {
            string id = reader.Config.Id;

            if (_disposed)
            {
                lock (_lock) { _connecting.Remove(id); }
                return;
            }

            bool ok = false;
            string error = null;

            try
            {
                ok = reader.EnsureConnected();
                if (!ok) error = reader.LastError;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            lock (_lock)
            {
                _connecting.Remove(id);       // 本次尝试结束，允许下一轮心跳派发
                if (_disposed) return;

                if (ok)
                {
                    int prev = 0;
                    _failCount.TryGetValue(id, out prev);
                    _failCount[id] = 0;
                    _nextAttempt[id] = 0;
                    _failNoticeReason.Remove(id);
                    // 只在"之前失败过"时提示恢复（边沿，不刷屏）
                    if (prev > 0) RaiseNotice(LocCore.F("设备[{0}]（{1}）重连成功。", reader.Config.Name, reader.Config.AddressText));
                }
                else
                {
                    int fails = 0;
                    _failCount.TryGetValue(id, out fails);
                    fails++;
                    _failCount[id] = fails;

                    int backoff = ComputeBackoff(fails, BackoffMaxMs);
                    _nextAttempt[id] = unchecked(Environment.TickCount + backoff);

                    // 首次失败 / 原因变化 / 距上次提示满 10 分钟才记一条：
                    // 长期断线（退避封顶 30 秒）不再按轮次反复刷日志。
                    // 带地址：现场"设备三"到底是哪台、是不是 IP 配错/没接线，看这一行就能判断。
                    string reason = error ?? LocCore.T("未知原因");
                    long lastAt = 0;
                    string lastReason = null;
                    bool shouldNotice = fails == 1;
                    if (!shouldNotice)
                    {
                        _failNoticeAt.TryGetValue(id, out lastAt);
                        _failNoticeReason.TryGetValue(id, out lastReason);
                        shouldNotice = !string.Equals(lastReason, reason, StringComparison.Ordinal)
                            || unchecked(Environment.TickCount - lastAt) >= FailNoticeIntervalMs;
                    }

                    if (shouldNotice)
                    {
                        _failNoticeAt[id] = unchecked(Environment.TickCount);
                        _failNoticeReason[id] = reason;
                        RaiseNotice(LocCore.F("设备[{0}]（{1}）重连失败，第 {2} 次，{3} 秒后重试（{4}）",
                            reader.Config.Name, reader.Config.AddressText, fails,
                            backoff / 1000, reason));
                    }
                }
            }
        }

        private void TryConnectMes(IMesClient mes)
        {
            if (_disposed)
            {
                lock (_lock) { _mesConnecting = false; }
                return;
            }

            bool ok = false;
            string error = null;

            try
            {
                ok = mes.EnsureConnected();
                if (!ok) error = mes.LastError;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            bool paused;
            lock (_lock)
            {
                _mesConnecting = false;       // 本次尝试结束，允许下一轮心跳派发
                if (_disposed) return;

                paused = _mesPaused;
                if (!paused)
                {
                    if (ok)
                    {
                        int prev = _mesFailCount;
                        _mesFailCount = 0;
                        _mesNextAttempt = 0;
                        _mesFailNoticeReason = null;
                        if (prev > 0) RaiseNotice(LocCore.T("MES 服务器重连成功。"));
                    }
                    else
                    {
                        _mesFailCount++;
                        int backoff = ComputeBackoff(_mesFailCount, _mesBackoffMaxMs);
                        _mesNextAttempt = unchecked(Environment.TickCount + backoff);

                        // 与设备同一口径：首次失败 / 原因变化 / 满 10 分钟才记一条，避免长期断线刷屏。
                        string reason = error ?? LocCore.T("未知原因");
                        bool shouldNotice = _mesFailCount == 1
                            || !string.Equals(_mesFailNoticeReason, reason, StringComparison.Ordinal)
                            || unchecked(Environment.TickCount - _mesFailNoticeAt) >= FailNoticeIntervalMs;

                        if (shouldNotice)
                        {
                            _mesFailNoticeAt = unchecked(Environment.TickCount);
                            _mesFailNoticeReason = reason;
                            RaiseNotice(LocCore.F("MES 服务器重连失败，第 {0} 次，{1} 秒后重试（{2}）",
                                _mesFailCount, backoff / 1000, reason));
                        }
                    }
                }
            }

            // 连接尝试期间被暂停（诊断刚开始）：刚建立的连接立刻断掉，别和诊断抢单连接名额
            if (paused && ok)
            {
                try { mes.Disconnect(); } catch { }
            }
        }

        /// <summary>5→10→20→30 秒的退避计算（上限可配，低于起始值时按起始值）。</summary>
        private static int ComputeBackoff(int failCount, int maxMs)
        {
            int ceiling = Math.Max(BackoffStartMs, maxMs);
            if (failCount <= 1) return BackoffStartMs;

            long ms = BackoffStartMs;
            for (int i = 2; i <= failCount && ms < ceiling; i++)
                ms *= 2;

            return (int)Math.Min(ms, ceiling);
        }

        private void OnReaderConnectionChanged(object sender, bool connected)
        {
            IReaderClient r = sender as IReaderClient;
            if (r == null || r.Config == null) return;

            string id = r.Config.Id;
            string reason = null;
            int aliveMs = 0;

            lock (_lock)
            {
                if (connected)
                {
                    _connectedAt[id] = Environment.TickCount;
                }
                else
                {
                    long since;
                    if (_connectedAt.TryGetValue(id, out since))
                    {
                        aliveMs = unchecked((int)(Environment.TickCount - since));
                        _connectedAt.Remove(id);
                    }

                    // 断开瞬间的 LastError 由 ReaderClient 在断开路径上写入：
                    // 接收异常 / 发送失败 / 心跳连续无应答 / 主动断开。
                    // 它是 volatile 无锁读，这里拿不到锁内通讯状态，不会卡住心跳线程。
                    reason = r.LastError;
                }
            }

            EventHandler<ConnectionStateEventArgs> handler = ReaderStateChanged;
            if (handler == null) return;

            try { handler(this, new ConnectionStateEventArgs(id, connected, reason, aliveMs)); }
            catch { }
        }

        private void OnMesConnectionChanged(object sender, bool connected)
        {
            EventHandler<bool> handler = MesStateChanged;
            if (handler == null) return;
            try { handler(this, connected); }
            catch { }
        }

        private void RaiseNotice(string message)
        {
            EventHandler<string> handler = ReconnectNotice;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();

            lock (_lock)
            {
                for (int i = 0; i < _readers.Count; i++)
                {
                    if (_readers[i] != null)
                        _readers[i].ConnectionChanged -= OnReaderConnectionChanged;
                }
                _readers.Clear();

                if (_mes != null)
                    _mes.ConnectionChanged -= OnMesConnectionChanged;
                _mes = null;
            }
        }
    }

    /// <summary>设备连接状态变化事件参数。</summary>
    public class ConnectionStateEventArgs : EventArgs
    {
        /// <summary>设备 Id。</summary>
        public string ReaderId { get; private set; }

        /// <summary>是否已连接。</summary>
        public bool Connected { get; private set; }

        /// <summary>
        /// 断开原因（连接事件为空）。取自 <c>ReaderClient.LastError</c>：
        /// "接收失败：..." / "发送失败：..." / "心跳连续 3 次无应答..." / 主动断开时的旧值。
        /// </summary>
        public string Reason { get; private set; }

        /// <summary>本次连接存活时长（毫秒）；连接事件为 0。用于区分"连上就断"和"跑一阵才断"。</summary>
        public int ConnectedMs { get; private set; }

        public ConnectionStateEventArgs(string readerId, bool connected)
            : this(readerId, connected, null, 0)
        {
        }

        public ConnectionStateEventArgs(string readerId, bool connected, string reason, int connectedMs)
        {
            ReaderId = readerId;
            Connected = connected;
            Reason = reason;
            ConnectedMs = connectedMs;
        }
    }
}
