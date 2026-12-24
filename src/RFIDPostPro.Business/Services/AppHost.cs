using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kaleidoscope.Security;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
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
    /// </para>
    ///
    /// <para>
    /// 【装配完全由配置驱动】这里不出现任何协议细节：帧格式、命令模板、连接方式、
    /// 采集方式、上报策略都从 <see cref="AppSettings"/> 读，各自封装在自己的组件里。
    /// 换一种读写器 / 换一家 MES = 改配置，不改本文件。
    /// </para>
    ///
    /// <para>
    /// 【热更纪律】
    /// 改配置（增删设备/改 IP/改协议/改映射）= <see cref="TryApplySettings"/>：
    /// 先停全部轮询 → 释放旧组件 → 按新配置重建 → 重新启动。
    /// 不试图"就地改某个字段"，因为客户端持有 socket 与配置快照，
    /// 就地改会让状态半新半旧（这是热更最典型的 bug 来源）。
    /// </para>
    ///
    /// <para>
    /// 【上报闸门】<c>mes.reportEnabled=false</c> 或传输方式为"不上报"时，采集照常、
    /// 记录照常生成，但<b>不发给 MES</b>：记录直接标成 <see cref="ReadStatus.Skipped"/>，
    /// 不进待发队列。现场调试时先关着闸门看采集对不对，确认后再打开。
    /// </para>
    ///
    /// <para>
    /// 【线程】<see cref="Start"/>/<see cref="Stop"/>/<see cref="TryApplySettings"/>
    /// 应在后台线程调用（内部有 Join 等待）；界面层用 Task.Run 包一层。
    /// 所有事件在后台线程触发，订阅方自己封送 UI。
    /// </para>
    /// </summary>
    public class AppHost : IDisposable
    {
        /// <summary>在场扫描周期（毫秒）：进出事件模式的"离开"记录与过期清理都靠它。</summary>
        private const int SweepIntervalMs = 1000;

        private readonly object _lock = new object();

        private AppSettings _settings;
        private JsonConfigRepository _configRepo;
        private DailyFileLogger _logger;

        private DedupStore _dedup;
        private PendingQueue _pending;
        private IMesClient _mesClient;
        private TagPipeline _pipeline;
        private ConnectionMonitor _monitor;
        private ResendScheduler _resend;
        private FeedbackService _feedback;
        private UserAccountStore _accounts;
        private LoginHistoryStore _loginHistory;
        private ReadRecordStore _readRecords;
        private Timer _sweepTimer;

        /// <summary>上次按保留天数清理读取记录库的日期（每日最多清一次，避免重复大 DELETE）。</summary>
        private DateTime _lastRecordCleanupDate = DateTime.MinValue;

        private readonly List<IReaderClient> _readerClients = new List<IReaderClient>();
        private readonly List<ReaderPoller> _pollers = new List<ReaderPoller>();

        private long _sequence;
        private long _recordId;
        private int _configRevision;
        private volatile bool _running;
        private volatile bool _disposed;

        /// <summary>
        /// MES 本次连接建立的时刻（Environment.TickCount），断开日志用它算存活时长。
        /// 0 = 未记录。存活时长能区分两种现场：连上几百毫秒就被踢（多客户端互踢/服务器拒绝）
        /// 与跑一段时间才断（空闲超时/网络中间设备回收）。
        /// </summary>
        private int _mesConnectedAt;

        // ================= 对外只读状态 =================

        /// <summary>当前生效的配置（改配置请走 <see cref="TryApplySettings"/>）。</summary>
        public AppSettings Settings { get { return _settings; } }

        /// <summary>
        /// 配置修订号：每次保存配置（<see cref="SaveConfigOnly"/>）或热更整份配置成功
        /// （<see cref="TryApplySettings"/>）都递增。
        /// <para>
        /// 【为什么不能只看 <see cref="Settings"/> 引用】工位映射 / 设备编辑 / 通用配置保存
        /// 都是原地改 <see cref="AppSettings"/> 里的字段再落盘，对象引用不变。
        /// 像天线感应灯墙这样"构造时快照配置"的页面若只比引用，保存映射后灯格会一直显示
        /// 旧的工位号 / 读点名 / 启用状态，必须靠修订号发现配置已经变了。
        /// </para>
        /// </summary>
        public int ConfigRevision { get { return Volatile.Read(ref _configRevision); } }

        /// <summary>日志器（界面日志页订阅 <c>EntryWritten</c>）。</summary>
        public DailyFileLogger Logger { get { return _logger; } }

        /// <summary>去重表（界面显示条目数）。</summary>
        public DedupStore Dedup { get { return _dedup; } }

        /// <summary>待发队列（界面显示队列深度）。</summary>
        public PendingQueue Pending { get { return _pending; } }

        /// <summary>MES 客户端。</summary>
        public IMesClient MesClient { get { return _mesClient; } }

        /// <summary>连接监控（界面"全部重连"调它）。</summary>
        public ConnectionMonitor Monitor { get { return _monitor; } }

        /// <summary>上报调度器（统计用）。</summary>
        public ResendScheduler Resend { get { return _resend; } }

        /// <summary>标签管道（统计与解析试算用）。</summary>
        public TagPipeline Pipeline { get { return _pipeline; } }

        /// <summary>现场反馈（声音 / 读写器结果命令）。</summary>
        public FeedbackService Feedback { get { return _feedback; } }

        /// <summary>
        /// 账号仓储（登录 / 改密 / 增删账号）。
        /// <para>
        /// 【为什么挂在 AppHost 上】账号文件是运行数据，启动时随宿主一起初始化；
        /// 界面层（登录框 / 用户管理）只拿这个只读引用，不自己 new 仓储，
        /// 避免多处各持一份路径、各读写一份文件。
        /// </para>
        /// </summary>
        public UserAccountStore Accounts { get { return _accounts; } }

        /// <summary>
        /// 登录历史仓储（记住登录过的账号与上次登录账号）。
        /// <para>
        /// 与账号仓储同理：属于运行数据，启动时装配一次；热更配置不重建，
        /// 界面层只拿只读引用，不自己 new。
        /// </para>
        /// </summary>
        public LoginHistoryStore LoginHistory { get { return _loginHistory; } }

        /// <summary>
        /// 读取记录仓储（data\read-records.db，SQLite）。
        /// <para>
        /// 与账号/登录历史同理：属于运行数据，Initialize 时建一次；热更配置不重建、不关闭，
        /// 避免改配置把正在写的记录库连接断掉。界面层只拿只读引用，不自己 new。
        /// 库没就绪（IsReady=false）时写 API 降级 no-op、读返回空。
        /// </para>
        /// </summary>
        public ReadRecordStore ReadRecords { get { return _readRecords; } }

        /// <summary>是否已启动采集。</summary>
        public bool IsRunning { get { return _running; } }

        /// <summary>配置加载警告（配置文件损坏/首次生成等，界面顶部提示）。</summary>
        public string ConfigWarning { get; private set; }

        /// <summary>
        /// 上报闸门是否打开（当前配置）。关着的时候记录只采集不上报。
        /// 读取的是配置对象的实时值，所以配置页改了开关、还没点保存时这里就能反映出来。
        /// </summary>
        public bool ReportingEnabled
        {
            get
            {
                AppSettings s = _settings;
                if (s == null || s.Mes == null) return false;
                return s.Mes.ReportEnabled && s.Mes.TransportValue != MesTransport.None;
            }
        }

        /// <summary>取某台设备的客户端（详情弹窗看 LastError 等）。没启动过时为 null。</summary>
        public IReaderClient FindReaderClient(string readerId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _readerClients.Count; i++)
                {
                    IReaderClient c = _readerClients[i];
                    if (c != null && c.Config != null &&
                        string.Equals(c.Config.Id, readerId, StringComparison.Ordinal))
                        return c;
                }
            }
            return null;
        }

        /// <summary>取某台设备的轮询器（详情弹窗看当前天线/统计）。没启动过时为 null。</summary>
        public ReaderPoller FindPoller(string readerId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _pollers.Count; i++)
                {
                    ReaderPoller p = _pollers[i];
                    if (p != null && p.Config != null &&
                        string.Equals(p.Config.Id, readerId, StringComparison.Ordinal))
                        return p;
                }
            }
            return null;
        }

        // ================= 事件（全部后台线程触发） =================

        /// <summary>新记录产生（界面实时流水）。</summary>
        public event EventHandler<ReadRecord> RecordProduced;

        /// <summary>记录状态更新（收到 REC/ERR 后、闸门关闭时标成已跳过）。</summary>
        public event EventHandler<ReadRecord> RecordUpdated;

        /// <summary>设备连接状态变化。</summary>
        public event EventHandler<ConnectionStateEventArgs> ReaderStateChanged;

        /// <summary>MES 连接状态变化。</summary>
        public event EventHandler<bool> MesStateChanged;

        /// <summary>需要提示给用户的消息（重连、告警等，界面写日志 + 可选提示）。</summary>
        public event EventHandler<string> Notice;

        /// <summary>采集运行状态变化（Start 成功 / Stop 成功 / Start 被授权门禁拒绝）。</summary>
        public event EventHandler RunningChanged;

        /// <summary>
        /// 启动采集被授权门禁拒绝（<see cref="Start"/> 内 <see cref="LicenseGate.CheckFeature"/> 为 false）。
        /// 界面据此标记"被授权拦截停采"，激活成功后自动恢复采集；用户主动暂停不会触发本事件。
        /// </summary>
        public event EventHandler LicenseBlocked;

        /// <summary>通讯报文（诊断页抓包）。只在抓包开关打开时才有订阅者。</summary>
        public event EventHandler<CommTraceEventArgs> Trace;

        /// <summary>标签被管道丢弃（未映射 / 被过滤 / 解析失败 / 重复）。诊断页用。</summary>
        public event EventHandler<TagSkippedEventArgs> TagSkipped;

        /// <summary>轮询观察到一张标签（天线感应灯墙用；不依赖抓包开关）。</summary>
        public event EventHandler<TagObservedEventArgs> TagObserved;

        /// <summary>某天线口完成一次轮询（天线感应灯墙用；不依赖抓包开关）。</summary>
        public event EventHandler<AntennaPolledEventArgs> AntennaPolled;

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

                // 日志器：先建，后面所有组件都用它（不分等级，统一写 RunLog）
                _logger = new DailyFileLogger(_settings.Logging.Directory, _settings.Logging.RetainDays);
                _logger.CleanupOldFiles();
                _logger.EntryWritten += OnLogEntryWritten;

                // 库日志接管：Kaleidoscope 内部（TcpKeepAlive 等）的日志并入本项目的日志体系
                Kaleidoscope.Utils.LogHelper.LogAction = (level, message) =>
                {
                    _logger.Write(LocCore.F("[库] {0}", message));
                };

                _logger.Write(LocCore.T("========== 程序启动 =========="));
                if (!fromFile && !string.IsNullOrEmpty(ConfigWarning))
                    _logger.Write(ConfigWarning);

                // 账号仓储：data\users.json（首次启动播种 dev/dev123 与 admin/123456）。
                // 只在这里建一次——热更（ApplySettings）不重建它，账号不会因改设备配置而丢。
                string usersPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "data", "users.json");
                _accounts = new UserAccountStore(usersPath);
                _accounts.EnsureSeeded();
                _logger.Write(LocCore.F("账号仓储已就绪：{0}（账号 {1} 个）", usersPath,
                    _accounts.LoadAll().Count));

                // 登录历史：data\login-history.json（只记账号名，不记密码；缺失时按空历史）
                string loginHistoryPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "data", "login-history.json");
                _loginHistory = new LoginHistoryStore(loginHistoryPath);
                _logger.Write(_loginHistory.LastUserName.Length > 0
                    ? LocCore.F("登录历史已就绪：{0}（已记住 {1} 个账号，上次登录 {2}）",
                        loginHistoryPath, _loginHistory.UserNames.Count, _loginHistory.LastUserName)
                    : LocCore.F("登录历史已就绪：{0}（已记住 {1} 个账号）",
                        loginHistoryPath, _loginHistory.UserNames.Count));

                // 读取记录仓储：data\read-records.db（SQLite，单写线程队列 + 独立短连接读）。
                // 落盘后数据查询页可按日期范围跨天查历史，程序重启不丢；保留天数跟随 Logging.RetainDays。
                // 只在这里建一次——热更（TryApplySettings）不重建也不关闭它。
                string readRecordsPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "data", ReadRecordStore.DefaultFileName);
                if (_readRecords != null)
                {
                    try { _readRecords.Close(); } catch { }
                }
                _readRecords = new ReadRecordStore(readRecordsPath);
                // 库自身日志（建库失败/队列积压/单条落库失败等）并入本项目日志体系
                _readRecords.Log = message =>
                {
                    DailyFileLogger logger = _logger;
                    if (logger != null) logger.Write(LocCore.F("[库] {0}", message));
                };
                if (_readRecords.Register())
                {
                    // 重启后 Id 继续递增：用库里最大 Id 预热，避免与历史记录撞主键（INSERT OR REPLACE 会覆盖旧记录）
                    long maxId = _readRecords.GetMaxId();
                    if (maxId > _recordId) _recordId = maxId;
                    _logger.Write(LocCore.F("读取记录库已就绪：{0}（历史最大记录号 {1}）",
                        readRecordsPath, maxId));

                    // 清理超过保留天数的旧记录（后台执行，不阻塞启动；后续每天随扫描定时器最多清一次）
                    _lastRecordCleanupDate = DateTime.Today;
                    CleanupExpiredRecords();
                }
                else
                {
                    // 库不可用时不调度每天的清理（避免每轮扫描都起一次空任务）
                    _lastRecordCleanupDate = DateTime.Today;
                    _logger.Write(LocCore.F("读取记录库不可用：{0}（数据查询页将读不到历史记录）", readRecordsPath));
                }

                // 配置里写错的地方（命令模板非法、正则无效等）在启动时一次性报出来
                string configError = _settings.Validate();
                if (configError != null)
                {
                    ConfigWarning = string.IsNullOrEmpty(ConfigWarning)
                        ? configError
                        : ConfigWarning + "；" + configError;
                    _logger.Write(LocCore.F("配置有问题：{0}", configError));
                }

                BuildComponents();

                string report = _settings.Mes.TransportValue == MesTransport.None
                    ? LocCore.T("不上报")
                    : (_settings.Mes.ReportEnabled
                        ? LocCore.F("MES {0}", _settings.Mes.TransportValue)
                        : LocCore.F("MES {0}（闸门关闭）", _settings.Mes.TransportValue));
                _logger.Write(LocCore.F("配置已加载：{0}（设备 {1} 台，工位 {2} 个，采集方式 {3}，{4}）",
                    _configRepo.ConfigPath, _settings.Reader.Devices.Count, _settings.Stations.Count,
                    _settings.Reader.InventoryModeValue, report));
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

            // —— 去重表与待发队列 ——
            _dedup = new DedupStore(
                System.IO.Path.Combine(dataDir, "dedup.snapshot.json"),
                _settings.Queue.SnapshotIntervalSeconds);

            _pending = new PendingQueue(
                _settings.Queue.MaxPending,
                System.IO.Path.Combine(dataDir, "pending.queue.json"),
                _settings.Queue.SnapshotIntervalSeconds);

            // —— 标签管道 ——
            _pipeline = new TagPipeline(_settings, _dedup, NextRecordId);
            if (!string.IsNullOrEmpty(_pipeline.ParserError))
                _logger.Write(_pipeline.ParserError);

            _pipeline.RecordProduced += OnRecordProduced;
            _pipeline.PipelineWarning += (s, msg) => { _logger.Write(msg); RaiseNotice(msg); };
            _pipeline.TagSkipped += (s, e) => RaiseTagSkipped(e);

            // —— MES 客户端（传输方式决定实现：TCP 客户端/服务端、串口、HTTP、不上报） ——
            _mesClient = MesClientFactory.Create(_settings.Mes);
            // 连接状态只走 ConnectionMonitor 一条路（SetMesClient 已订阅 ConnectionChanged）。
            // 这里不要再直接订阅：两处都转 RaiseMesState 会让每次状态变化执行两遍，
            // 日志里同一毫秒出现两行"MES 服务器 已连接"（v0.0.25 现场日志实测）。
            _mesClient.ReplyReceived += OnMesReply;
            _mesClient.AliveSent += (s, aliveText) =>
            {
                DailyFileLogger logger = _logger;
                if (logger != null) logger.Write(OperationLog.FormatAlive(aliveText));
            };

            // —— 读写器客户端 + 轮询器 ——
            for (int i = 0; i < _settings.Reader.Devices.Count; i++)
            {
                ReaderConfig cfg = _settings.Reader.Devices[i];
                if (cfg == null) continue;
                if (!cfg.Enabled)
                {
                    _logger.Write(LocCore.F("设备[{0}] 配置为停用，跳过连接", cfg.Name));
                    continue;
                }

                IReaderClient client;
                try
                {
                    client = ReaderClientFactory.Create(cfg, _settings.Reader);
                }
                catch (Exception ex)
                {
                    _logger.Write(LocCore.F("设备[{0}] 创建客户端失败", cfg.Name), ex);
                    continue;
                }

                ReaderPoller poller = new ReaderPoller(client, _settings.Reader, _pipeline);

                poller.ReadAttempt += (s, e) =>
                {
                    if (e == null) return;
                    RaiseTrace(e.IsSend, e.ReaderId, e.Raw, e.Note, e.IsAbnormal, e.IsChecksumFailure);
                };
                poller.TagObserved += (s, e) => RaiseTagObserved(e);
                poller.AntennaPolled += (s, e) => RaiseAntennaPolled(e);
                poller.Warning += (s, msg) => { _logger.Write(msg); RaiseNotice(msg); };
                client.Notice += OnReaderNotice;

                _readerClients.Add(client);
                _pollers.Add(poller);
            }

            // —— 连接监控 ——
            _monitor = new ConnectionMonitor(_settings.Mes.ReconnectMaxBackoffMs);
            for (int i = 0; i < _readerClients.Count; i++)
                _monitor.AddReader(_readerClients[i]);
            _monitor.SetMesClient(_mesClient);
            _monitor.ReaderStateChanged += (s, e) => RaiseReaderState(e);
            _monitor.MesStateChanged += (s, connected) => RaiseMesState(connected);
            _monitor.ReconnectNotice += (s, msg) => { _logger.Write(msg); RaiseNotice(msg); };

            // —— 上报调度 ——
            _resend = new ResendScheduler(_mesClient, _pending, _settings.Business, _settings.Mes, NextSequence);
            _resend.EnforceLicense = true; // 生产装配启用上报前多点授权校验（测试直建默认关闭）
            _resend.RecordUpdated += OnRecordUpdated;
            _resend.Warning += (s, msg) => { _logger.Write(msg); RaiseNotice(msg); };
            _resend.Trace += (s, e) =>
            {
                if (e == null) return;

                // 诊断报文流继续走 Trace；同时像旧版监控程序那样，在运行日志留一行十进制
                // 「上传数据 @X0028&4106_1:OK」（重发写「重发数据」），现场看日志就是十进制。
                if (e.IsSend && string.Equals(e.Channel, "MES", StringComparison.Ordinal) && _logger != null)
                {
                    // 用语言无关的 IsResend 判定，不能拿中文 Note 前缀比较（切外语后比较必失效）
                    _logger.Write(OperationLog.FormatUpload(Decode(e.Raw), e.IsResend));
                }

                RaiseTrace(e.IsSend, e.Channel, e.Raw, e.Note, e.IsAbnormal, e.IsChecksumFailure, e.IsResend);
            };

            // —— 现场反馈（没配任何动作就不订阅，零开销） ——
            _feedback = new FeedbackService(_settings.Feedback, _settings.Reader,
                FindReaderClient, msg => { _logger.Write(msg); RaiseNotice(msg); });
        }

        /// <summary>
        /// 启动采集（连设备、开始轮询与上报）。
        /// <para>
        /// 【授权门禁】未激活 / 已过期 / 设备指纹异常 / 自校验失败时拒绝启动（唯一判定口
        /// <see cref="LicenseGate.CheckFeature"/>），写日志并通知界面；
        /// 不改变 _running。调用前宿主应在 UI 线程调过 <see cref="LicenseGate.Refresh"/>。
        /// </para>
        /// </summary>
        public void Start()
        {
            lock (_lock)
            {
                if (_running || _disposed) return;

                // 授权门禁兜底：任何路径调 Start 都必须再过一次，避免绕过界面检查假启动。
                // 用 CheckFeature(1) 而不是单点 bool：native 按 feature 独立判定并返回令牌。
                if (!LicenseGate.CheckFeature(1))
                {
                    string message = LocCore.F("授权校验未通过（{0}），已拒绝启动采集", DescribeLicenseState());
                    _logger.Write(message);
                    RaiseNotice(message);
                    RaiseLicenseBlocked();
                    RaiseRunningChanged();
                    return;
                }

                _monitor.Start();
                for (int i = 0; i < _pollers.Count; i++)
                    _pollers[i].Start();

                if (ReportingEnabled) _resend.Start();

                if (_sweepTimer == null)
                    _sweepTimer = new Timer(OnSweepTick, null, SweepIntervalMs, SweepIntervalMs);

                _running = true;
                _logger.Write(ReportingEnabled
                    ? LocCore.F("采集已启动（设备 {0} 台）", _pollers.Count)
                    : LocCore.F("采集已启动（设备 {0} 台，上报闸门关闭：只采集不上报）", _pollers.Count));
                RaiseRunningChanged();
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
                _logger.Write(LocCore.T("采集已停止"));
                RaiseRunningChanged();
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

            if (_sweepTimer != null)
            {
                try { _sweepTimer.Dispose(); } catch { }
                _sweepTimer = null;
            }
        }

        /// <summary>
        /// 应用新配置（热更）：停采集 → 释放旧组件 → 按新配置重建 → 恢复原运行状态。
        /// 配置校验不通过时<b>不应用</b>，旧配置继续运行。
        /// </summary>
        /// <param name="newSettings">新配置（null = 用内存里的 _settings）</param>
        /// <param name="persist">是否写回 appsettings.json</param>
        /// <returns>null = 已生效；否则是没生效的原因</returns>
        public string TryApplySettings(AppSettings newSettings, bool persist)
        {
            lock (_lock)
            {
                if (_disposed) return LocCore.T("程序正在退出");

                AppSettings target = newSettings ?? _settings;

                string error = target.Validate();
                if (error != null)
                {
                    string message = LocCore.F("配置未生效：{0}", error);
                    _logger.Write(message);
                    RaiseNotice(message);
                    return error;
                }

                bool wasRunning = _running;

                _settings = target;
                // 热更即使传的是同一个 AppSettings 对象（原地改字段后调 SaveAndApply）也算配置变更
                Interlocked.Increment(ref _configRevision);

                if (persist && _configRepo != null)
                {
                    try
                    {
                        _configRepo.Save(_settings);
                        _logger.Write(LocCore.F("配置已保存：{0}", _configRepo.ConfigPath));
                    }
                    catch (Exception ex)
                    {
                        _logger.Write(LocCore.T("配置保存失败"), ex);
                        RaiseNotice(LocCore.F("配置保存失败：{0}", ex.Message));
                    }
                }

                // 先彻底释放旧组件（含 socket / 线程 / 定时器），再重建
                DisposeComponentsNoLock();
                BuildComponents();

                _running = false;
                if (wasRunning) Start();

                _logger.Write(LocCore.F("配置已生效（设备 {0} 台）", _settings.Reader.Devices.Count));
                return null;
            }
        }

        /// <summary><see cref="TryApplySettings"/> 的无返回值版本（旧调用点用）。未生效的原因通过 <see cref="Notice"/> 发出。</summary>
        public void ApplySettings(AppSettings newSettings, bool persist)
        {
            TryApplySettings(newSettings, persist);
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
                IReaderClient c = _readerClients[i];
                if (c == null) continue;

                // 先摘掉本类挂上去的订阅，再释放（避免释放过程中还回调宿主）
                try { c.Notice -= OnReaderNotice; } catch { }
                try { c.Dispose(); } catch { }
            }
            _readerClients.Clear();

            if (_resend != null) { try { _resend.Dispose(); } catch { } _resend = null; }
            if (_monitor != null) { try { _monitor.Dispose(); } catch { } _monitor = null; }
            if (_mesClient != null) { try { _mesClient.Dispose(); } catch { } _mesClient = null; }
            if (_dedup != null) { try { _dedup.Dispose(); } catch { } _dedup = null; }
            if (_pending != null) { try { _pending.Dispose(); } catch { } _pending = null; }

            _feedback = null;
            _pipeline = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_lock)
            {
                _running = false;
                DisposeComponentsNoLock();

                // 关闭读取记录库：停止接收新写入并排干写队列（等写线程最多 5 秒），
                // 必须在释放日志器之前做——写线程收尾可能经 LogHelper 写日志。
                if (_readRecords != null)
                {
                    try { _readRecords.Close(); } catch { }
                    // 排干完成后再摘掉库日志转发，避免残留写线程在日志器释放后回调
                    try { _readRecords.Log = null; } catch { }
                    _readRecords = null;
                }

                if (_logger != null)
                {
                    _logger.Write(LocCore.T("========== 程序退出 =========="));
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
            if (_logger != null) _logger.Write(LocCore.F("待发队列已被手动清空（{0} 条剩余）", q.Count));
        }

        /// <summary>清空去重表（危险操作）。在场状态与路线进度一并清，否则换了映射旧状态会误判。</summary>
        public void ClearDedup()
        {
            DedupStore d = _dedup;
            if (d == null) return;

            d.Clear();
            if (_pipeline != null) _pipeline.ClearState();
            if (_logger != null) _logger.Write(LocCore.T("去重表已被手动清空（在场状态与路线进度同时清空）"));
        }

        /// <summary>立即重连（单台或全部）。</summary>
        public void Reconnect(string readerId)
        {
            ConnectionMonitor m = _monitor;
            if (m == null) return;

            m.ForceReconnect(readerId);
            if (_logger != null)
                _logger.Write(readerId == null
                    ? LocCore.T("已请求全部设备立即重连")
                    : LocCore.F("已请求设备[{0}]立即重连", readerId));
        }

        /// <summary>
        /// MES 报文对照诊断期间暂停生产上报：停自动重连、停上报发送、断开当前生产连接。
        /// <para>
        /// 【为什么必须】诊断的对照组是"只连接不发送"的独立连接；生产连接还连着时，
        /// 服务端若限制单连接，第二条连接会被 RST，诊断就会误判成"6001 不接受本机连接"
        /// （2026-12-18 现场已验证踩过）。调用方必须在 finally 里调
        /// <see cref="ResumeMesAfterDiagnostics"/> 恢复。
        /// </para>
        /// </summary>
        public void PauseMesForDiagnostics()
        {
            ConnectionMonitor monitor = _monitor;
            if (monitor != null) monitor.SetMesPaused(true);

            ResendScheduler resend = _resend;
            if (resend != null) resend.SetPaused(true);

            IMesClient mes = _mesClient;
            if (mes != null)
            {
                try { mes.Disconnect(); } catch { }
            }

            if (_logger != null) _logger.Write(LocCore.T("MES 报文对照诊断：已暂停生产连接与上报"));
        }

        /// <summary>诊断结束恢复生产上报（清掉重连退避，下一轮心跳立即重连）。</summary>
        public void ResumeMesAfterDiagnostics()
        {
            ResendScheduler resend = _resend;
            if (resend != null) resend.SetPaused(false);

            ConnectionMonitor monitor = _monitor;
            if (monitor != null) monitor.SetMesPaused(false);

            if (_logger != null) _logger.Write(LocCore.T("MES 报文对照诊断结束：已恢复生产连接与上报"));
        }

        /// <summary>保存配置并热更（界面"保存"按钮）。</summary>
        public void SaveAndApply()
        {
            TryApplySettings(_settings, true);
        }

        /// <summary>把配置写回磁盘（不热更，设置页"保存"用）。</summary>
        public void SaveConfigOnly()
        {
            lock (_lock)
            {
                // 调用方在调用前已把改动原地写进 _settings（映射 / 设备 / 通用配置都是这样），
                // 对象引用不变但内容已变；无论写盘是否成功都递增修订号，让快照型页面重建。
                Interlocked.Increment(ref _configRevision);
                if (_configRepo == null) return;
                try
                {
                    _configRepo.Save(_settings);
                    if (_logger != null) _logger.Write(LocCore.F("配置已保存：{0}", _configRepo.ConfigPath));
                }
                catch (Exception ex)
                {
                    if (_logger != null) _logger.Write(LocCore.T("配置保存失败"), ex);
                    RaiseNotice(LocCore.F("配置保存失败：{0}", ex.Message));
                }
            }
        }

        /// <summary>
        /// 打开/关闭上报闸门并立即生效（只影响"新记录发不发给 MES"，不必重建组件）。
        /// 界面顶栏的闸门开关调它；保存与否由调用方决定（<see cref="SaveConfigOnly"/>）。
        /// </summary>
        public void SetReportingEnabled(bool enabled)
        {
            if (_settings.Mes == null) return;

            bool before = ReportingEnabled;
            _settings.Mes.ReportEnabled = enabled;
            bool after = ReportingEnabled;

            lock (_lock)
            {
                // 闸门从关到开：上报线程此前没启动，这里补上（已经在跑就不重复启动）
                if (_running && after && _resend != null) _resend.Start();
            }

            if (before != after && _logger != null)
                _logger.Write(after
                    ? LocCore.T("上报闸门已打开：新记录将发给 MES")
                    : LocCore.T("上报闸门已关闭：新记录只采集不上报"));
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

        /// <summary>管道产出一条记录：决定入不入队（上报闸门），落盘并通知界面。</summary>
        private void OnRecordProduced(object sender, ReadRecord record)
        {
            if (record == null) return;

            bool reporting = ReportingEnabled;
            if (!reporting)
            {
                // 闸门关着：记录照样生成、照样能在流水里看到，但不进待发队列、不发给 MES
                record.Status = ReadStatus.Skipped;
                record.MesResult = MesResult.None;
            }

            // 先落库（字段快照）再通知待发/上报：同一记录的「新增」必须早于 RESEND 线程产生的「更新」入队，
            // 否则更新先执行会回退成 INSERT，随后旧快照的新增把终态覆盖回初始状态。
            ReadRecordStore store = _readRecords;
            if (store != null) store.EnqueueInsert(record);

            if (reporting)
            {
                PendingQueue q = _pending;
                if (q != null) q.Enqueue(record);

                ResendScheduler rs = _resend;
                if (rs != null) rs.NotifyEnqueued();
            }

            // 运行日志与界面实时日志：只写十进制载体号 + 工位号，不灌原始 EPC 十六进制
            if (_logger != null)
                _logger.Write(OperationLog.FormatTagRead(record, ReportingEnabled));

            RaiseRecordEvent(RecordProduced, record);

            // 顺序不能反：界面先把记录加进列表，后面的状态刷新才找得到它
            if (record.Status == ReadStatus.Skipped) RaiseRecordEvent(RecordUpdated, record);
        }

        private void OnRecordUpdated(object sender, ReadRecord record)
        {
            if (record == null) return;

            // 收到 REC/ERR、重发计数变化、失败终态等：整行覆盖更新落盘
            ReadRecordStore store = _readRecords;
            if (store != null) store.EnqueueUpdate(record);

            RaiseRecordEvent(RecordUpdated, record);

            FeedbackService feedback = _feedback;
            if (feedback != null && feedback.HasAction)
            {
                try { feedback.OnRecordUpdated(record); }
                catch { }
            }
        }

        private void OnMesReply(object sender, MesReplyEventArgs e)
        {
            // 回包也进诊断（无论抓包开关，回包量不大）
            if (e == null) return;

            MesReply reply = e.Reply;
            if (reply == null)
                reply = MesMessageCodec.ClassifyReply(e.RawLine, _settings.Mes, null);

            // 运行日志留一行回复原文：按 REC / ERR 区分成功/失败前缀（认不出的按失败）
            if (_logger != null && !string.IsNullOrWhiteSpace(e.RawLine))
                _logger.Write(OperationLog.FormatMesReply(e.RawLine,
                    reply != null && reply.Result == MesResult.Rec));

            RaiseTrace(false, "MES", Encode(e.RawLine),
                reply == null ? LocCore.T("未识别回包") : LocCore.F("服务器回复 {0}", reply.Result),
                reply == null);
        }

        private byte[] Encode(string text)
        {
            if (string.IsNullOrEmpty(text)) return new byte[0];
            try { return MesMessageCodec.ResolveEncoding(_settings.Mes).GetBytes(text); }
            catch { return System.Text.Encoding.ASCII.GetBytes(text); }
        }

        private string Decode(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return string.Empty;
            try { return MesMessageCodec.ResolveEncoding(_settings.Mes).GetString(raw); }
            catch { return System.Text.Encoding.ASCII.GetString(raw); }
        }

        private void OnReaderNotice(object sender, string message)
        {
            if (_logger != null) _logger.Write(message);
            RaiseNotice(message);
        }

        private void OnSweepTick(object state)
        {
            if (_disposed) return;

            // 每跨一天清理一次超过保留天数的读取记录（后台执行，不占扫描线程）
            DateTime today = DateTime.Today;
            if (today != _lastRecordCleanupDate)
            {
                _lastRecordCleanupDate = today;
                CleanupExpiredRecords();
            }

            TagPipeline pipeline = _pipeline;
            if (pipeline == null) return;

            try { pipeline.Sweep(); }
            catch (Exception ex)
            {
                if (_logger != null) _logger.Write(LocCore.T("在场扫描异常"), ex);
            }
        }

        /// <summary>
        /// 后台清理超过保留天数的读取记录（保留天数取 <c>Logging.RetainDays</c>，&lt;=0 表示不清理）。
        /// 不阻塞调用线程；库未就绪/正在退出时安全跳过。
        /// </summary>
        private void CleanupExpiredRecords()
        {
            ReadRecordStore store = _readRecords;
            AppSettings settings = _settings;
            if (store == null || !store.IsReady || settings == null || settings.Logging == null) return;

            int retainDays = settings.Logging.RetainDays;
            if (retainDays <= 0) return;

            DateTime cutoff = DateTime.Now.AddDays(-retainDays);
            Task.Run(() =>
            {
                try
                {
                    int deleted = store.CleanupBefore(cutoff);
                    if (deleted > 0 && !_disposed)
                    {
                        DailyFileLogger logger = _logger;
                        if (logger != null)
                            logger.Write(LocCore.F("已清理 {0} 条超过 {1} 天的读取记录", deleted, retainDays));
                    }
                }
                catch (Exception ex)
                {
                    if (!_disposed)
                    {
                        DailyFileLogger logger = _logger;
                        if (logger != null) logger.Write(LocCore.T("清理过期读取记录失败"), ex);
                    }
                }
            });
        }

        private void OnLogEntryWritten(object sender, LogEntry entry)
        {
            EventHandler<LogEntry> handler = LogWritten;
            if (handler == null) return;
            try { handler(this, entry); }
            catch { }
        }

        private static void RaiseRecordEvent(EventHandler<ReadRecord> handler, ReadRecord record)
        {
            if (handler == null) return;
            try { handler(null, record); }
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

                // 日志带上 IP:Port 与重连耗时/原因：
                // 现场"一直断连重连"必须能看出是哪台、活了多久、谁先断的。
                // 否则只能看到一堆"连接已断开"，无法区分对端拒绝、命令帧不认、
                // 还是多客户端互踢（读写器通常只允许 1 个 TCP 客户端）。
                string where = cfg == null ? "" : LocCore.F("（{0}:{1}）", cfg.Ip, cfg.Port);
                if (e.Connected)
                {
                    _logger.Write(LocCore.F("设备[{0}]{1} 已连接", name, where));
                }
                else
                {
                    string reason = string.IsNullOrEmpty(e.Reason)
                        ? LocCore.T("未记录（多为主动断开）")
                        : e.Reason;
                    _logger.Write(LocCore.F("设备[{0}]{1} 连接已断开（存活 {2}ms，原因：{3}），后台将持续自动重连",
                        name, where, e.ConnectedMs, reason));
                }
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
            string how = _mesClient == null ? "" : LocCore.F("（{0}）", _mesClient.TransportText);

            if (connected) _mesConnectedAt = Environment.TickCount;

            if (_logger != null)
            {
                if (connected)
                {
                    _logger.Write(LocCore.F("MES 服务器{0} 已连接", how));
                }
                else
                {
                    // 断开原因取自客户端（"对端关闭连接" / "接收失败：…" / "发送失败：…"），
                    // 与设备断开日志同一口径：现场要能看出是谁先断的、活了多久。
                    // 以前只写一句固定文案，MES 断线只能靠抓包定位（2026-12-18 现场问题）。
                    string reason = _mesClient == null ? null : _mesClient.LastError;
                    if (string.IsNullOrEmpty(reason)) reason = LocCore.T("未记录，多为主动断开");

                    string alive = _mesConnectedAt == 0
                        ? ""
                        : LocCore.F("，存活 {0}ms", unchecked(Environment.TickCount - _mesConnectedAt));

                    _logger.Write(LocCore.F("MES 服务器{0} 连接已断开（{1}{2}），后台将持续自动重连",
                        how, reason, alive));
                }
            }

            if (!connected) _mesConnectedAt = 0;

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

        private void RaiseRunningChanged()
        {
            EventHandler handler = RunningChanged;
            if (handler == null) return;
            try { handler(this, EventArgs.Empty); }
            catch { }
        }

        private void RaiseLicenseBlocked()
        {
            EventHandler handler = LicenseBlocked;
            if (handler == null) return;
            try { handler(this, EventArgs.Empty); }
            catch { }
        }

        /// <summary>授权状态短标签（日志/通知本地化用；不直接用库内硬编码中文原因）。</summary>
        private static string DescribeLicenseState()
        {
            switch (LicenseGate.CurrentState)
            {
                case LicenseState.Permanent: return LocCore.T("已激活");
                case LicenseState.Trial: return LocCore.T("试用中");
                case LicenseState.Expired: return LocCore.T("已过期");
                case LicenseState.FingerprintError: return LocCore.T("指纹异常");
                default: return LocCore.T("未激活");
            }
        }

        private void RaiseTagSkipped(TagSkippedEventArgs e)
        {
            EventHandler<TagSkippedEventArgs> handler = TagSkipped;
            if (handler == null) return;
            try { handler(this, e); }
            catch { }
        }

        private void RaiseTagObserved(TagObservedEventArgs e)
        {
            EventHandler<TagObservedEventArgs> handler = TagObserved;
            if (handler == null || e == null) return;
            try { handler(this, e); }
            catch { }
        }

        private void RaiseAntennaPolled(AntennaPolledEventArgs e)
        {
            EventHandler<AntennaPolledEventArgs> handler = AntennaPolled;
            if (handler == null || e == null) return;
            try { handler(this, e); }
            catch { }
        }

        private void RaiseTrace(bool isSend, string channel, byte[] raw, string note,
            bool abnormal = false, bool checksumFailure = false, bool isResend = false)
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
            e.IsResend = isResend;

            try { handler(this, e); }
            catch { }
        }
    }
}
