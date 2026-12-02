using System;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Logging;
using RFIDPostPro.Infrastructure.Security;
using RFIDPostPro.Infrastructure.Storage;
using RFIDPostPro.Infrastructure.Tcp;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 应用宿主门面：装配并编排全部业务组件（界面只依赖它）。
    ///
    /// <para>
    /// 【为什么要有这一层】<br/>
    /// 界面（ViewModel）如果直接 new ReaderClient / DedupStore / ReaderPoller，
    /// 会把"设备生命周期"知识散落到各个页面里——改一个重连策略要翻十个文件。
    /// 本类把"装配 + 启停 + 热更 + 释放"收在一处，
    /// 界面只做三件事：读状态、订事件、发命令。
    /// 这个范式与 Kaleidoscope 库的 DeviceHub 同源（库的 AGENTS.md 把
    /// "业务层禁止自己 new TcpClient"列为红线）。
    /// </para>
    ///
    /// <para>
    /// 【热更纪律】<br/>
    /// 改配置（增删设备/改 IP/改工位映射）= <see cref="ApplySettings"/>：
    /// 先停全部轮询 → 释放旧客户端 → 按新配置重建 → 重新启动。
    /// 不试图"就地改某个字段"，因为客户端持有 socket 与配置快照，
    /// 就地改会让状态半新半旧（这是热更最典型的 bug 来源）。
    /// </para>
    ///
    /// <para>
    /// 【线程】<see cref="Start"/>/<see cref="Stop"/>/<see cref="ApplySettings"/>
    /// 应在后台线程调用（内部有 Join 等待）；界面层用 Task.Run 包一层。
    /// 所有事件在后台线程触发，订阅方自己封送 UI。
    /// </para>
    /// </summary>
    public class AppHost : IDisposable
    {
        private readonly object _lock = new object();

        private AppSettings _settings;
        private JsonConfigRepository _configRepo;
        private DailyFileLogger _logger;

        private DedupStore _dedup;
        private PendingQueue _pending;
        private MesClient _mesClient;
        private EpcParser _epcParser;
        private TagPipeline _pipeline;
        private ConnectionMonitor _monitor;
        private ResendScheduler _resend;
        private UserAccountStore _accounts;

        private readonly List<ReaderClient> _readerClients = new List<ReaderClient>();
        private readonly List<ReaderPoller> _pollers = new List<ReaderPoller>();

        private long _sequence;
        private long _recordId;
        private volatile bool _running;
        private volatile bool _disposed;

        // ================= 对外只读状态 =================

        /// <summary>当前生效的配置（改配置请走 <see cref="ApplySettings"/>）。</summary>
        public AppSettings Settings { get { return _settings; } }

        /// <summary>日志器（界面日志页订阅 <c>EntryWritten</c>）。</summary>
        public DailyFileLogger Logger { get { return _logger; } }

        /// <summary>去重表（界面显示条目数）。</summary>
        public DedupStore Dedup { get { return _dedup; } }

        /// <summary>待发队列（界面显示队列深度）。</summary>
        public PendingQueue Pending { get { return _pending; } }

        /// <summary>MES 客户端。</summary>
        public MesClient MesClient { get { return _mesClient; } }

        /// <summary>连接监控（界面"全部重连"调它）。</summary>
        public ConnectionMonitor Monitor { get { return _monitor; } }

        /// <summary>上报调度器（统计用）。</summary>
        public ResendScheduler Resend { get { return _resend; } }

        /// <summary>标签管道（统计用）。</summary>
        public TagPipeline Pipeline { get { return _pipeline; } }

        /// <summary>
        /// 账号仓储（登录 / 改密 / 增删账号）。
        /// <para>
        /// 【为什么挂在 AppHost 上】账号文件是运行数据，启动时随宿主一起初始化；
        /// 界面层（登录框 / 账号中心 / 用户管理）只拿这个只读引用，不自己 new 仓储，
        /// 避免多处各持一份路径、各读写一份文件。
        /// </para>
        /// </summary>
        public UserAccountStore Accounts { get { return _accounts; } }

        /// <summary>是否已启动采集。</summary>
        public bool IsRunning { get { return _running; } }

        /// <summary>配置加载警告（配置文件损坏/首次生成等，界面顶部提示）。</summary>
        public string ConfigWarning { get; private set; }

        /// <summary>取某台设备的客户端（详情弹窗看 LastError 等）。</summary>
        public ReaderClient FindReaderClient(string readerId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _readerClients.Count; i++)
                {
                    if (_readerClients[i].Config != null &&
                        string.Equals(_readerClients[i].Config.Id, readerId, StringComparison.Ordinal))
                        return _readerClients[i];
                }
            }
            return null;
        }

        /// <summary>取某台设备的轮询器（详情弹窗看当前天线/统计）。</summary>
        public ReaderPoller FindPoller(string readerId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _pollers.Count; i++)
                {
                    ReaderPoller p = _pollers[i];
                    if (p != null && _readerClients.Count > i &&
                        _readerClients[i].Config != null &&
                        string.Equals(_readerClients[i].Config.Id, readerId, StringComparison.Ordinal))
                        return p;
                }
            }
            return null;
        }

        // ================= 事件（全部后台线程触发） =================

        /// <summary>新记录产生（界面实时流水）。</summary>
        public event EventHandler<ReadRecord> RecordProduced;

        /// <summary>记录状态更新（收到 REC/ERR 后）。</summary>
        public event EventHandler<ReadRecord> RecordUpdated;

        /// <summary>设备连接状态变化。</summary>
        public event EventHandler<ConnectionStateEventArgs> ReaderStateChanged;

        /// <summary>MES 连接状态变化。</summary>
        public event EventHandler<bool> MesStateChanged;

        /// <summary>需要提示给用户的消息（重连、告警等，界面写日志 + 可选提示）。</summary>
        public event EventHandler<string> Notice;

        /// <summary>通讯报文（诊断页抓包）。只在抓包开关打开时才有订阅者。</summary>
        public event EventHandler<CommTraceEventArgs> Trace;

        /// <summary>日志条目（界面日志页）。</summary>
        public event EventHandler<LogEntry> LogWritten;

        // ================= 生命周期 =================

        /// <summary>
        /// 初始化（不启动采集）：加载配置、建日志器、装配组件。
        /// </summary>
        /// <param name="configPath">配置文件路径（相对程序目录或绝对路径）</param>
        public void Initialize(string configPath)
        {
            lock (_lock)
            {
                _configRepo = new JsonConfigRepository(configPath);

                AppSettings loaded;
                bool fromFile = _configRepo.Load(out loaded);
                _settings = loaded;
                ConfigWarning = _configRepo.LastWarning;

                // 日志器：先建，后面所有组件都用它
                LogLevel minLevel = DailyFileLogger.ParseLevel(_settings.Logging.MinLevel);
                _logger = new DailyFileLogger(_settings.Logging.Directory, _settings.Logging.RetainDays, minLevel);
                _logger.CleanupOldFiles();
                _logger.EntryWritten += OnLogEntryWritten;

                // 库日志接管：Kaleidoscope 内部（TcpKeepAlive 等）的日志并入本项目的日志体系
                Kaleidoscope.Utils.LogHelper.LogAction = (level, message) =>
                {
                    switch (level)
                    {
                        case "ERROR": _logger.Error("[库] " + message); break;
                        case "WARN": _logger.Warn("[库] " + message); break;
                        default: _logger.Info("[库] " + message); break;
                    }
                };

                _logger.Info("========== 程序启动 ==========");
                if (!fromFile && !string.IsNullOrEmpty(ConfigWarning))
                    _logger.Warn(ConfigWarning);

                // 账号仓储：data\users.json（首次启动播种 dev/dev123 与 admin/123456）。
                // 只在这里建一次——热更（ApplySettings）不重建它，账号不会因改设备配置而丢。
                string usersPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "data", "users.json");
                _accounts = new UserAccountStore(usersPath);
                _accounts.EnsureSeeded();
                _logger.Info("账号仓储已就绪：" + usersPath
                    + "（账号 " + _accounts.LoadAll().Count + " 个）");

                BuildComponents();

                _logger.Info("配置已加载：" + _configRepo.ConfigPath
                    + "（设备 " + _settings.Reader.Devices.Count + " 台，工位 " + _settings.Stations.Count + " 个）");
            }
        }

        /// <summary>
        /// 按当前配置重建全部通讯组件（初始化与热更共用）。
        /// 调用方必须已持有 <see cref="_lock"/>。
        /// </summary>
        private void BuildComponents()
        {
            StopInternalNoLock();

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string dataDir = System.IO.Path.Combine(baseDir, "data");

            // —— 去重表 ——
            _dedup = new DedupStore(
                System.IO.Path.Combine(dataDir, "dedup.snapshot.json"),
                _settings.Queue.SnapshotIntervalSeconds);

            // —— 待发队列 ——
            _pending = new PendingQueue(
                _settings.Queue.MaxPending,
                System.IO.Path.Combine(dataDir, "pending.queue.json"),
                _settings.Queue.SnapshotIntervalSeconds);

            // —— EPC 解析器 ——
            _epcParser = new EpcParser(_settings.Business.EpcParseRegex);
            if (!string.IsNullOrEmpty(_epcParser.LastError))
                _logger.Warn(_epcParser.LastError);

            // —— 标签管道 ——
            _pipeline = new TagPipeline(_epcParser,
                TimeSpan.FromSeconds(Math.Max(1, _settings.Business.DedupWindowSeconds)),
                NextRecordId);
            _pipeline.RecordProduced += OnRecordProduced;
            _pipeline.PipelineWarning += (s, msg) => { _logger.Warn(msg); RaiseNotice(msg); };

            // —— MES 客户端 ——
            _mesClient = new MesClient(_settings.Mes);
            _mesClient.ConnectionChanged += (s, connected) => RaiseMesState(connected);
            _mesClient.ReplyReceived += (s, e) =>
            {
                // 回包也进诊断（无论抓包开关，回包量不大）
                if (e != null)
                    RaiseTrace(false, "MES", System.Text.Encoding.ASCII.GetBytes(e.RawLine ?? ""),
                        e.Reply == null ? "未识别回包" : ("服务器回复 " + e.Reply.Result),
                        e.Reply == null);
            };

            // —— 读写器客户端 + 轮询器 ——
            string checksumWarning;
            IReaderChecksum checksum = ReaderChecksumRegistry.Create(_settings.Reader.Checksum, out checksumWarning);
            if (!string.IsNullOrEmpty(checksumWarning))
                _logger.Warn(checksumWarning);

            for (int i = 0; i < _settings.Reader.Devices.Count; i++)
            {
                ReaderConfig cfg = _settings.Reader.Devices[i];
                if (cfg == null) continue;
                if (!cfg.Enabled)
                {
                    _logger.Info("设备[" + cfg.Name + "] 配置为停用，跳过连接");
                    continue;
                }

                ReaderClient client = new ReaderClient(cfg, checksum,
                    _settings.Reader.ConnectTimeoutMs,
                    _settings.Reader.ReadTimeoutMs,
                    _settings.Reader.FrameRetry);

                ReaderPoller poller = new ReaderPoller(client, _pipeline, _dedup,
                    _settings.Reader.PollIntervalMs,
                    _settings.Reader.ReadTimeoutMs);

                poller.ReadAttempt += (s, e) =>
                {
                    if (e == null) return;
                    RaiseTrace(e.IsSend, e.ReaderId, e.Raw, e.Note, e.IsAbnormal, e.IsChecksumFailure);
                };
                poller.Warning += (s, msg) => { _logger.Warn(msg); RaiseNotice(msg); };

                _readerClients.Add(client);
                _pollers.Add(poller);
            }

            // —— 连接监控 ——
            _monitor = new ConnectionMonitor();
            for (int i = 0; i < _readerClients.Count; i++)
                _monitor.AddReader(_readerClients[i]);
            _monitor.SetMesClient(_mesClient);
            _monitor.ReaderStateChanged += (s, e) => RaiseReaderState(e);
            _monitor.MesStateChanged += (s, connected) => RaiseMesState(connected);
            _monitor.ReconnectNotice += (s, msg) => { _logger.Info(msg); RaiseNotice(msg); };

            // —— 上报调度 ——
            _resend = new ResendScheduler(_mesClient, _pending, _settings.Business, _settings.Mes, NextSequence);
            _resend.RecordUpdated += (s, r) => RaiseRecordUpdated(r);
            _resend.Warning += (s, msg) => { _logger.Warn(msg); RaiseNotice(msg); };
            _resend.Trace += (s, e) => RaiseTrace(e.IsSend, e.Channel, e.Raw, e.Note,
                e.IsAbnormal, e.IsChecksumFailure);
        }

        /// <summary>启动采集（连设备、开始轮询与上报）。</summary>
        public void Start()
        {
            lock (_lock)
            {
                if (_running || _disposed) return;

                _monitor.Start();
                for (int i = 0; i < _pollers.Count; i++)
                    _pollers[i].Start();
                _resend.Start();

                _running = true;
                _logger.Info("采集已启动（设备 " + _pollers.Count + " 台）");
            }
        }

        /// <summary>停止采集（不释放组件，可再次 Start）。</summary>
        public void Stop()
        {
            lock (_lock)
            {
                if (!_running) return;
                StopInternalNoLock();
                _running = false;
                _logger.Info("采集已停止");
            }
        }

        /// <summary>停全部轮询/监控/上报（不置 _running，供 Start/Stop/热更共用）。</summary>
        private void StopInternalNoLock()
        {
            if (_monitor != null) _monitor.Stop();

            for (int i = 0; i < _pollers.Count; i++)
            {
                try { _pollers[i].Stop(); } catch { }
            }

            if (_resend != null) _resend.Stop();
        }

        /// <summary>
        /// 应用新配置（热更）：停采集 → 释放旧组件 → 按新配置重建 → 恢复原运行状态。
        /// </summary>
        /// <param name="newSettings">新配置（null = 用内存里的 _settings）</param>
        /// <param name="persist">是否写回 appsettings.json</param>
        public void ApplySettings(AppSettings newSettings, bool persist)
        {
            lock (_lock)
            {
                if (_disposed) return;

                bool wasRunning = _running;

                _settings = newSettings ?? _settings;

                if (persist && _configRepo != null)
                {
                    try
                    {
                        _configRepo.Save(_settings);
                        _logger.Info("配置已保存：" + _configRepo.ConfigPath);
                    }
                    catch (Exception ex)
                    {
                        _logger.Error("配置保存失败", ex);
                        RaiseNotice("配置保存失败：" + ex.Message);
                    }
                }

                // 先彻底释放旧组件（含 socket / 线程 / 定时器），再重建
                DisposeComponentsNoLock();
                BuildComponents();

                _running = false;
                if (wasRunning) Start();

                _logger.Info("配置已生效（设备 " + _settings.Reader.Devices.Count + " 台）");
            }
        }

        /// <summary>释放组件（不置 _disposed，供热更复用）。</summary>
        private void DisposeComponentsNoLock()
        {
            for (int i = 0; i < _pollers.Count; i++)
            {
                try { _pollers[i].Dispose(); } catch { }
            }
            _pollers.Clear();

            for (int i = 0; i < _readerClients.Count; i++)
            {
                try { _readerClients[i].Dispose(); } catch { }
            }
            _readerClients.Clear();

            if (_resend != null) { try { _resend.Dispose(); } catch { } _resend = null; }
            if (_monitor != null) { try { _monitor.Dispose(); } catch { } _monitor = null; }
            if (_mesClient != null) { try { _mesClient.Dispose(); } catch { } _mesClient = null; }
            if (_dedup != null) { try { _dedup.Dispose(); } catch { } _dedup = null; }
            if (_pending != null) { try { _pending.Dispose(); } catch { } _pending = null; }

            _pipeline = null;
            _epcParser = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_lock)
            {
                _running = false;
                DisposeComponentsNoLock();

                if (_logger != null)
                {
                    _logger.Info("========== 程序退出 ==========");
                    _logger.EntryWritten -= OnLogEntryWritten;
                    try { _logger.Dispose(); } catch { }
                    _logger = null;
                }

                // 解除库日志接管（进程退出前，避免写已释放的日志器）
                Kaleidoscope.Utils.LogHelper.LogAction = null;
            }
        }

        // ================= 命令（界面按钮） =================

        /// <summary>清空待发队列（危险操作，界面必须二次确认）。</summary>
        public void ClearPendingQueue()
        {
            PendingQueue q = _pending;
            if (q == null) return;

            q.Clear();
            if (_logger != null) _logger.Warn("待发队列已被手动清空（" + q.Count + " 条剩余）");
        }

        /// <summary>清空去重表（危险操作）。</summary>
        public void ClearDedup()
        {
            DedupStore d = _dedup;
            if (d == null) return;

            d.Clear();
            if (_logger != null) _logger.Warn("去重表已被手动清空");
        }

        /// <summary>立即重连（单台或全部）。</summary>
        public void Reconnect(string readerId)
        {
            ConnectionMonitor m = _monitor;
            if (m == null) return;

            m.ForceReconnect(readerId);
            if (_logger != null)
                _logger.Info(readerId == null ? "已请求全部设备立即重连" : "已请求设备[" + readerId + "]立即重连");
        }

        /// <summary>保存配置并热更（界面"保存"按钮）。</summary>
        public void SaveAndApply()
        {
            ApplySettings(_settings, true);
        }

        /// <summary>把配置写回磁盘（不热更，设置页"保存"用）。</summary>
        public void SaveConfigOnly()
        {
            lock (_lock)
            {
                if (_configRepo == null) return;
                try
                {
                    _configRepo.Save(_settings);
                    if (_logger != null) _logger.Info("配置已保存：" + _configRepo.ConfigPath);
                }
                catch (Exception ex)
                {
                    if (_logger != null) _logger.Error("配置保存失败", ex);
                    RaiseNotice("配置保存失败：" + ex.Message);
                }
            }
        }

        /// <summary>取配置文件的绝对路径（设置页展示）。</summary>
        public string ConfigPath
        {
            get { return _configRepo == null ? "" : _configRepo.ConfigPath; }
        }

        // ================= 内部：Id 与事件转发 =================

        private long NextRecordId()
        {
            return Interlocked.Increment(ref _recordId);
        }

        private long NextSequence()
        {
            return Interlocked.Increment(ref _sequence);
        }

        private void OnRecordProduced(object sender, ReadRecord record)
        {
            if (record == null) return;

            // 补工位名（管道不知道工位表，宿主知道）
            Station st = FindStation(record.StationId);
            if (st != null) record.StationName = st.DisplayName;

            PendingQueue q = _pending;
            if (q != null) q.Enqueue(record);

            ResendScheduler rs = _resend;
            if (rs != null) rs.NotifyEnqueued();

            EventHandler<ReadRecord> handler = RecordProduced;
            if (handler != null)
            {
                try { handler(this, record); }
                catch { }
            }
        }

        private Station FindStation(string stationId)
        {
            if (_settings == null || _settings.Stations == null) return null;

            for (int i = 0; i < _settings.Stations.Count; i++)
            {
                Station s = _settings.Stations[i];
                if (s != null && string.Equals(s.StationId, stationId, StringComparison.Ordinal))
                    return s;
            }
            return null;
        }

        private void OnLogEntryWritten(object sender, LogEntry entry)
        {
            EventHandler<LogEntry> handler = LogWritten;
            if (handler == null) return;
            try { handler(this, entry); }
            catch { }
        }

        private void RaiseRecordUpdated(ReadRecord r)
        {
            EventHandler<ReadRecord> handler = RecordUpdated;
            if (handler == null) return;
            try { handler(this, r); }
            catch { }
        }

        private void RaiseReaderState(ConnectionStateEventArgs e)
        {
            if (e == null) return;

            if (_logger != null)
            {
                string name = e.ReaderId;
                ReaderConfig cfg = FindReaderConfig(e.ReaderId);
                if (cfg != null) name = cfg.Name;

                _logger.Info("设备[" + name + "]" + (e.Connected ? " 已连接" : " 连接已断开，后台将持续自动重连"));
            }

            EventHandler<ConnectionStateEventArgs> handler = ReaderStateChanged;
            if (handler == null) return;
            try { handler(this, e); }
            catch { }
        }

        private ReaderConfig FindReaderConfig(string readerId)
        {
            if (_settings == null || _settings.Reader == null) return null;

            for (int i = 0; i < _settings.Reader.Devices.Count; i++)
            {
                ReaderConfig c = _settings.Reader.Devices[i];
                if (c != null && string.Equals(c.Id, readerId, StringComparison.Ordinal)) return c;
            }
            return null;
        }

        private void RaiseMesState(bool connected)
        {
            if (_logger != null)
                _logger.Info("MES 服务器" + (connected ? " 已连接" : " 连接已断开，后台将持续自动重连"));

            EventHandler<bool> handler = MesStateChanged;
            if (handler == null) return;
            try { handler(this, connected); }
            catch { }
        }

        private void RaiseNotice(string message)
        {
            EventHandler<string> handler = Notice;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }

        private void RaiseTrace(bool isSend, string channel, byte[] raw, string note,
            bool abnormal = false, bool checksumFailure = false)
        {
            EventHandler<CommTraceEventArgs> handler = Trace;
            if (handler == null) return;    // 没人订阅（抓包关）就零开销

            CommTraceEventArgs e = new CommTraceEventArgs();
            e.IsSend = isSend;
            e.Channel = channel;
            e.Raw = raw;
            e.Note = note;
            e.IsAbnormal = abnormal;
            e.IsChecksumFailure = checksumFailure;

            try { handler(this, e); }
            catch { }
        }
    }
}
