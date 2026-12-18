using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.Business;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Tcp;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 通讯诊断页 VM（设计稿 page=diagnostics）。
    ///
    /// <para>
    /// 【为什么这页必须有】Docs/06 §1.2 最后一行：旧版最大的痛点就是通讯
    /// （9,828 次重连失败、1,524 次定长读错位）。没有原始报文监视，
    /// 现场只能靠猜——"到底是设备没回，还是我们解析错了？"
    /// 这页把每个字节都摆出来，让问题一眼可见。
    /// </para>
    ///
    /// <para>
    /// 【性能红线：高频刷新必须节流】<br/>
    /// 6 台设备 × 8 天线 × 每 200ms 一轮 = 峰值约 240 条/秒。
    /// 每条都直接往 ObservableCollection 里加会让 UI 线程被淹。
    /// 做法：后台只往环形缓冲里塞（无锁），UI 用 200ms 定时器批量取一批渲染。
    /// 这是高频日志窗口的标准解法（Docs/07 data-points 第 3 条"高频刷新用节流"）。
    /// </para>
    ///
    /// <para>
    /// 【最多保留 5000 条】设计稿写的"最多保留 5,000 条"。再多内存吃紧，
    /// 且人眼根本翻不到。
    /// </para>
    /// </summary>
    public class DiagnosticsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        private const int MaxRows = 5000;
        private const int BatchPerTick = 200;      // 每 200ms 最多渲染 200 条

        /// <summary>后台缓冲（通讯线程写，UI 定时器读）。</summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<CommTraceEventArgs> _buffer =
            new System.Collections.Concurrent.ConcurrentQueue<CommTraceEventArgs>();

        /// <summary>已渲染过的报文（筛选切换时重建视图用，最多 5000 条）。</summary>
        private readonly System.Collections.Generic.List<CommTraceEventArgs> _all =
            new System.Collections.Generic.List<CommTraceEventArgs>();

        public ObservableCollection<TraceRowViewModel> Rows { get; private set; }

        private bool _isCapturing;
        private bool _onlyAbnormal;
        private bool _showHex = true;
        /// <summary>方向筛选的稳定键（永不翻译，只用于比较）。</summary>
        private const string DirectionKeySend = "send";
        private const string DirectionKeyReceive = "receive";

        private LocalizedOption _deviceFilter;
        private LocalizedOption _directionFilter;

        private long _sentFrames;
        private long _receivedFrames;
        private long _checksumFailures;
        private double _averageRoundTripMs;

        /// <summary>每个链路最近一次发送时刻（用于估算往返耗时）。</summary>
        private readonly System.Collections.Generic.Dictionary<string, DateTime> _lastSendAt =
            new System.Collections.Generic.Dictionary<string, DateTime>();

        public ObservableCollection<LocalizedOption> DeviceOptions { get; private set; }
        public ObservableCollection<LocalizedOption> DirectionOptions { get; private set; }

        public ICommand ToggleCaptureCommand { get; private set; }
        public ICommand ClearCommand { get; private set; }

        /// <summary>把已抓到的报文流导出成 .log 文件（现场发给研发排障用）。</summary>
        public ICommand ExportTraceCommand { get; private set; }

        // ==================== 通信体检（调试助手） ====================
        //
        // 【为什么体检和抓包放在同一个页面】
        // 现场排障的真实顺序是：先确认"通不通"（体检），再确认"通了之后在传什么"（抓包）。
        // 分成两个页面会逼着人来回切，而且体检失败时还要自己去另一个页面找证据。
        // 合在一起后，体检的每一步都能直接给出原始报文，抓包就在下面。

        /// <summary>体检步骤行（构造时先铺 6 个"待检测"，让用户知道要查什么）。</summary>
        public ObservableCollection<ProbeRowViewModel> ProbeRows { get; private set; }

        /// <summary>可检测的设备（来自 appsettings.json 的 reader.devices）。</summary>
        public ObservableCollection<ProbeTargetOption> ProbeTargets { get; private set; }

        public ICommand RunProbeCommand { get; private set; }
        public ICommand ToggleProbePanelCommand { get; private set; }
        public ICommand CopyProbeReportCommand { get; private set; }

        private ProbeTargetOption _selectedProbeTarget;
        private string _probeIp;
        private string _probePortText;
        private bool _isProbing;
        private bool _isProbeExpanded = true;

        private string _probeSummaryText = Loc.T("点「开始检测」，自动检查 6 项。");
        private string _probeSummaryTone = "Plain";
        private string _probeNextActionText;
        private bool _hasProbeNextAction;

        /// <summary>本次体检的原始结果（总结与复制报告都读它，不受界面行数影响）。</summary>
        private readonly List<ProbeStep> _probeSteps = new List<ProbeStep>();

        /// <summary>新行追加（View 判断贴底滚动）。</summary>
        public event EventHandler RowsAppended;

        public DiagnosticsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Rows = new ObservableCollection<TraceRowViewModel>();
            DeviceOptions = new ObservableCollection<LocalizedOption>();
            DirectionOptions = new ObservableCollection<LocalizedOption>
            {
                new LocalizedOption("", "全部方向"),
                new LocalizedOption(DirectionKeySend, "仅发送"),
                new LocalizedOption(DirectionKeyReceive, "仅接收")
            };

            ProbeRows = new ObservableCollection<ProbeRowViewModel>();
            ProbeTargets = new ObservableCollection<ProbeTargetOption>();

            ToggleCaptureCommand = new RelayCommand(ToggleCapture);
            ClearCommand = new RelayCommand(Clear);
            ExportTraceCommand = new RelayCommand(ExportTrace);
            RunProbeCommand = new RelayCommand(RunProbe);
            ToggleProbePanelCommand = new RelayCommand(ToggleProbePanel);
            CopyProbeReportCommand = new RelayCommand(CopyProbeReport);

            ReloadDeviceOptions();
            ReloadProbeTargets();
            ResetProbeRows();

            // UI 定时器批量消费缓冲（200ms 一批）
            System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(200);
            timer.Tick += (s, e) => FlushBuffer();
            timer.Start();
        }

        /// <summary>是否正在抓包（决定是否订阅 AppHost.Trace）。</summary>
        public bool IsCapturing
        {
            get { return _isCapturing; }
            private set
            {
                if (Set(ref _isCapturing, value))
                {
                    RaiseAll(nameof(CaptureButtonText), nameof(IsEmpty),
                             nameof(EmptyTitleText), nameof(EmptyHintText));
                }
            }
        }

        public string CaptureButtonText
        {
            get { return _isCapturing ? Loc.T("停止抓包") : Loc.T("开始抓包"); }
        }

        /// <summary>只显示异常帧（粘包/校验失败）。</summary>
        public bool OnlyAbnormal
        {
            get { return _onlyAbnormal; }
            set
            {
                if (!Set(ref _onlyAbnormal, value)) return;
                RebuildView();
            }
        }

        /// <summary>十六进制显示（关掉显示可读文本）。</summary>
        public bool ShowHex
        {
            get { return _showHex; }
            set
            {
                if (!Set(ref _showHex, value)) return;

                for (int i = 0; i < Rows.Count; i++)
                    Rows[i].ShowHex = value;
            }
        }

        public LocalizedOption DeviceFilter
        {
            get { return _deviceFilter; }
            set
            {
                if (!Set(ref _deviceFilter, value)) return;
                RebuildView();
            }
        }

        public LocalizedOption DirectionFilter
        {
            get { return _directionFilter; }
            set
            {
                if (!Set(ref _directionFilter, value)) return;
                RebuildView();
            }
        }

        public long SentFrames
        {
            get { return _sentFrames; }
            private set { if (Set(ref _sentFrames, value)) Raise(nameof(SentFramesText)); }
        }

        public long ReceivedFrames
        {
            get { return _receivedFrames; }
            private set { if (Set(ref _receivedFrames, value)) Raise(nameof(ReceivedFramesText)); }
        }

        public long ChecksumFailures
        {
            get { return _checksumFailures; }
            private set { if (Set(ref _checksumFailures, value)) Raise(nameof(ChecksumFailuresText)); }
        }

        public double AverageRoundTripMs
        {
            get { return _averageRoundTripMs; }
            private set { if (Set(ref _averageRoundTripMs, value)) Raise(nameof(AverageRoundTripText)); }
        }

        public string SentFramesText { get { return _sentFrames.ToString("N0"); } }
        public string ReceivedFramesText { get { return _receivedFrames.ToString("N0"); } }
        public string ChecksumFailuresText { get { return _checksumFailures.ToString("N0"); } }
        public string AverageRoundTripText { get { return _averageRoundTripMs.ToString("0"); } }

        public bool IsEmpty
        {
            get { return Rows.Count == 0; }
        }

        /// <summary>空态标题：抓包已开但还没数据时不能再说“未开始抓包”。</summary>
        public string EmptyTitleText
        {
            get { return _isCapturing ? Loc.T("等待报文…") : Loc.T("未开始抓包"); }
        }

        /// <summary>空态提示：区分“没点开始”和“点了但设备没回”。</summary>
        public string EmptyHintText
        {
            get
            {
                return _isCapturing
                    ? Loc.T("抓包已开启，正在等待设备收发；若长时间没有数据，请检查顶栏是否在采集、设备是否已连接")
                    : Loc.T("点右上角「开始抓包」，会实时显示收发报文");
            }
        }

        public string BufferText
        {
            get { return Loc.F("缓冲 {0} / {1}", Rows.Count.ToString("N0"), MaxRows.ToString("N0")); }
        }

        public string HeaderSubText
        {
            get { return Loc.F("实时 · 最多保留 {0} 条", MaxRows.ToString("N0")); }
        }

        // ---------- 抓包控制 ----------

        private void ToggleCapture()
        {
            if (_isCapturing)
            {
                _host.Trace -= OnTrace;
                IsCapturing = false;
                _main.Logs.AppendNotice(Loc.T("已停止抓包"));
            }
            else
            {
                _host.Trace += OnTrace;
                IsCapturing = true;
                _main.Logs.AppendNotice(Loc.T("已开始抓包（会略微增加 CPU 占用，排障后建议关闭）"));
            }
        }

        /// <summary>通讯线程调：只入缓冲，不做任何 UI 操作。</summary>
        private void OnTrace(object sender, CommTraceEventArgs e)
        {
            if (e == null) return;

            // 无锁入队（ConcurrentQueue），UI 定时器批量取
            _buffer.Enqueue(e);
        }

        /// <summary>UI 定时器调：批量取出并渲染（每批最多 200 条）。</summary>
        private void FlushBuffer()
        {
            int n = 0;
            CommTraceEventArgs e;

            while (n < BatchPerTick && _buffer.TryDequeue(out e))
            {
                n++;

                // 统计（不受筛选影响，KPI 要反映真实总数）
                if (e.IsSend)
                {
                    SentFrames++;
                    _lastSendAt[e.Channel] = e.Time;
                }
                else
                {
                    ReceivedFrames++;

                    // 平均往返：同一链路「发送 → 接收」的间隔，做指数滑动平均。
                    // 不做严格请求配对（协议无序号），但趋势足够判断链路是否变慢。
                    DateTime lastSend;
                    if (!string.IsNullOrEmpty(e.Channel) &&
                        _lastSendAt.TryGetValue(e.Channel, out lastSend))
                    {
                        double ms = (e.Time - lastSend).TotalMilliseconds;
                        if (ms >= 0 && ms < 60000)
                        {
                            double avg = _averageRoundTripMs;
                            AverageRoundTripMs = avg <= 0 ? ms : avg * 0.8 + ms * 0.2;
                        }
                    }
                }

                if (e.IsChecksumFailure) ChecksumFailures++;

                // 全量缓冲：筛选条件变了可以重建（KPI 与视图互不影响）
                _all.Add(e);
                while (_all.Count > MaxRows)
                    _all.RemoveAt(0);

                // 筛选
                if (!Matches(e)) continue;

                Rows.Add(new TraceRowViewModel(e, _showHex));

                while (Rows.Count > MaxRows)
                    Rows.RemoveAt(0);
            }

            if (n == 0) return;

            RaiseAll(nameof(BufferText), nameof(IsEmpty));

            EventHandler handler = RowsAppended;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }

        private void Clear()
        {
            Rows.Clear();
            _all.Clear();
            _lastSendAt.Clear();
            SentFrames = 0;
            ReceivedFrames = 0;
            ChecksumFailures = 0;
            AverageRoundTripMs = 0;

            while (_buffer.TryDequeue(out _)) { }   // 清空后台残留

            RaiseAll(nameof(BufferText), nameof(IsEmpty));
        }

        /// <summary>
        /// 导出报文流到 .log 文件。
        ///
        /// <para>
        /// 【导出哪一份】导 <c>_all</c>（抓包全量缓冲，最多 5000 条），不是界面当前筛选视图。
        /// 现场反馈问题时，筛选往往只是临时看一眼；研发需要的是完整上下文，
        /// 所以导出全量，并在文件头注明当前筛选与统计，避免"以为导的是筛选后"。
        /// </para>
        ///
        /// <para>
        /// 【为什么带 BOM】现场多数用记事本 / 写字板打开，UTF-8 无 BOM 会把中文备注
        /// 显示成乱码（与 CSV 导出同一原因）。日志文件给研发看，也按带 BOM 写。
        /// </para>
        /// </summary>
        private void ExportTrace()
        {
            if (_all.Count == 0)
            {
                DialogService.ShowMessage(Loc.T("导出报文流"), Loc.T("当前还没有抓到报文。先点「开始抓包」，等出现收发帧后再导出。"));
                return;
            }

            string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "exports");
            try { System.IO.Directory.CreateDirectory(dir); } catch { }

            string defaultName = Loc.T("报文流") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log";
            string path = DialogService.ShowSaveFile(
                Loc.T("导出报文流"),
                Loc.T("日志文件") + " (*.log)|*.log|" + Loc.T("文本文件") + " (*.txt)|*.txt|" + Loc.T("所有文件") + " (*.*)|*.*",
                defaultName, dir);

            if (string.IsNullOrEmpty(path)) return;

            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(Loc.T("# RFID 产线数据采集 · 通讯调试助手报文流"));
                sb.AppendLine("# 导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("# 抓包统计：发送 " + SentFrames + " · 接收 " + ReceivedFrames
                              + " · 校验失败 " + ChecksumFailures + " · 平均 " + AverageRoundTripText + " ms");
                sb.AppendLine("# 导出条数：" + _all.Count + " 条（内存最多保留 " + MaxRows + " 条）");
                sb.AppendLine("# 当前筛选：设备=" + _deviceFilter + " · 方向=" + _directionFilter
                              + " · 只显示异常=" + (_onlyAbnormal ? "是" : "否"));
                sb.AppendLine(Loc.T("# 格式：时间  方向 链路  | 报文(HEX)  | 备注"));
                sb.AppendLine();

                for (int i = 0; i < _all.Count; i++)
                {
                    CommTraceEventArgs e = _all[i];
                    if (e == null) continue;

                    sb.Append(e.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                    sb.Append("  ");
                    sb.Append(e.IsSend ? "→ " : "← ");
                    sb.Append(e.Channel ?? "");
                    sb.Append("  | ");
                    sb.Append(e.Raw == null || e.Raw.Length == 0 ? "" : ReaderFrame.ToHex(e.Raw));
                    sb.Append("  | ");
                    sb.Append(e.Note ?? "");
                    if (e.IsChecksumFailure) sb.Append(Loc.T("  [校验失败]"));
                    else if (e.IsAbnormal) sb.Append(Loc.T("  [异常]"));
                    sb.AppendLine();
                }

                System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));

                _main.Logs.AppendNotice(Loc.F("报文流已导出：{0}", path));
                DialogService.ShowMessage(Loc.T("导出完成"), "报文流已导出：\n" + path);
            }
            catch (Exception ex)
            {
                DialogService.ShowMessage(Loc.T("导出失败"), "写文件失败：" + ex.Message, MessageBoxImage.Warning);
            }
        }

        /// <summary>当前筛选条件是否命中一条报文。</summary>
        private bool Matches(CommTraceEventArgs e)
        {
            if (_onlyAbnormal && !e.IsAbnormal) return false;

            // 设备筛选：Key 为空 = 全部设备；否则与通道名比对
            string deviceKey = _deviceFilter == null ? null : _deviceFilter.Key;
            if (!string.IsNullOrEmpty(deviceKey) && e.Channel != deviceKey) return false;

            string directionKey = _directionFilter == null ? null : _directionFilter.Key;
            if (directionKey == DirectionKeySend && !e.IsSend) return false;
            if (directionKey == DirectionKeyReceive && e.IsSend) return false;

            return true;
        }

        /// <summary>筛选条件变化后从全量缓冲重建报文视图。</summary>
        private void RebuildView()
        {
            Rows.Clear();
            for (int i = 0; i < _all.Count; i++)
            {
                if (Matches(_all[i]))
                    Rows.Add(new TraceRowViewModel(_all[i], _showHex));
            }

            RaiseAll(nameof(BufferText), nameof(IsEmpty));
        }

        /// <summary>
        /// 语言切换后刷新下拉项显示文本（DeviceOptions / DirectionOptions 都是 LocalizedOption）。
        /// </summary>
        public void RefreshLanguage()
        {
            LocalizedOptions.RefreshAll(DeviceOptions);
            LocalizedOptions.RefreshAll(DirectionOptions);
            RaiseAll(nameof(DeviceFilter), nameof(DirectionFilter));
        }

        private void ReloadDeviceOptions()
        {
            DeviceOptions.Clear();
            DeviceOptions.Add(new LocalizedOption("", "全部设备"));

            if (_host.Settings == null || _host.Settings.Reader == null) return;

            for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
            {
                var cfg = _host.Settings.Reader.Devices[i];
                if (cfg == null) continue;
                // 设备名是配置数据（不翻译），只把 Key 用作通道比对
                DeviceOptions.Add(new LocalizedOption(cfg.Id, cfg.Name ?? cfg.Id));
            }

            DeviceOptions.Add(new LocalizedOption("MES", "MES"));
        }

        /// <summary>
        /// 每次进入本页时刷新设备清单。
        /// <para>
        /// 【为什么必须刷】体检下拉列的是"可检测设备"，来源是 appsettings.json 的
        /// reader.devices。现场调试的常见动作是：先在「设备与通讯」页把 IP 改对，
        /// 再来调试助手检测——如果下拉不刷新，选中的还是改之前的旧 IP，
        /// 用户会以为"改了配置也没用"，白白折腾。
        /// </para>
        /// </summary>
        public void Refresh()
        {
            ReloadDeviceOptions();
            ReloadProbeTargets();
        }

        // ==================== 通信体检：公开属性 ====================

        /// <summary>当前选中的待检设备（切换时自动带出 IP / 端口）。</summary>
        public ProbeTargetOption SelectedProbeTarget
        {
            get { return _selectedProbeTarget; }
            set
            {
                if (!Set(ref _selectedProbeTarget, value)) return;
                if (value == null || value.Target == null) return;

                ProbeIp = value.Target.Ip;
                ProbePortText = value.Target.Port.ToString();
            }
        }

        /// <summary>要检测的 IP（可从下拉带出，也可手改——现场设备未必按配置来）。</summary>
        public string ProbeIp
        {
            get { return _probeIp; }
            set { Set(ref _probeIp, value); }
        }

        /// <summary>要检测的端口（默认 4001）。</summary>
        public string ProbePortText
        {
            get { return _probePortText; }
            set { Set(ref _probePortText, value); }
        }

        /// <summary>是否正在检测（按钮变文字 + 禁止重复点）。</summary>
        public bool IsProbing
        {
            get { return _isProbing; }
            private set
            {
                if (Set(ref _isProbing, value))
                {
                    RaiseAll(nameof(ProbeButtonText), nameof(CanEditProbeTarget));
                }
            }
        }

        /// <summary>检测期间不允许改目标，避免"检测到一半换了 IP"。</summary>
        public bool CanEditProbeTarget
        {
            get { return !_isProbing; }
        }

        public string ProbeButtonText
        {
            get { return _isProbing ? Loc.T("检测中…") : Loc.T("开始检测"); }
        }

        /// <summary>体检面板是否展开（抓包时想多留点高度就收起）。</summary>
        public bool IsProbeExpanded
        {
            get { return _isProbeExpanded; }
            private set { if (Set(ref _isProbeExpanded, value)) Raise(nameof(ProbePanelToggleText)); }
        }

        public string ProbePanelToggleText
        {
            get { return _isProbeExpanded ? Loc.T("收起") : Loc.T("展开"); }
        }

        /// <summary>一句人话结论。</summary>
        public string ProbeSummaryText
        {
            get { return _probeSummaryText; }
            private set { Set(ref _probeSummaryText, value); }
        }

        /// <summary>结论文案的语气（Ok / Warn / Ng / Info / Plain），直接喂给 ChipPresenter。</summary>
        public string ProbeSummaryTone
        {
            get { return _probeSummaryTone; }
            private set { Set(ref _probeSummaryTone, value); }
        }

        /// <summary>下一步该干什么（没有就为空，界面自动隐藏）。</summary>
        public string ProbeNextActionText
        {
            get { return _probeNextActionText; }
            private set { Set(ref _probeNextActionText, value); }
        }

        public bool HasProbeNextAction
        {
            get { return _hasProbeNextAction; }
            private set { Set(ref _hasProbeNextAction, value); }
        }

        // ==================== 通信体检：命令实现 ====================

        /// <summary>
        /// 一键检测。
        ///
        /// <para>
        /// 【为什么用 async void】命令接口是 <c>ICommand.Execute</c>，没有返回值；
        /// 内部所有异常都已捕获，不会出现"未观察的异常把进程带崩"。
        /// </para>
        ///
        /// <para>
        /// 【线程】<see cref="ReaderProbe.Run"/> 是阻塞的，必须丢给 <c>Task.Run</c>；
        /// 进度用 <see cref="Progress{T}"/> 回报，它在 UI 线程创建，回调会自动封送回来，
        /// 所以 <see cref="OnProbeStep"/> 里可以直接改 <c>ObservableCollection</c>。
        /// </para>
        /// </summary>
        private async void RunProbe()
        {
            if (_isProbing) return;

            ProbeTarget target = BuildProbeTarget();
            if (target == null) return;

            IsProbing = true;
            ResetProbeRows();
            _probeSteps.Clear();

            ProbeSummaryText = Loc.T("正在检测，请稍候…");
            ProbeSummaryTone = "Info";
            ProbeNextActionText = "";
            HasProbeNextAction = false;

            IProgress<ProbeStep> progress = new Progress<ProbeStep>(OnProbeStep);

            // 体检优先复用生产采集连接：这样"体检通过"就等于"生产链路能正常收发"。
            // 设备停用 / 还没启动 / 手动输入了别的 IP 时返回 null，引擎会自动退回独立探针。
            IReaderClient productionClient = null;
            ReaderSettings productionSettings = null;
            if (!string.IsNullOrEmpty(target.DeviceId)
                && !string.Equals(target.DeviceId, "manual", StringComparison.Ordinal))
            {
                productionClient = _host.FindReaderClient(target.DeviceId);
                productionSettings = _host.Settings == null ? null : _host.Settings.Reader;
            }

            try
            {
                await Task.Run(() =>
                {
                    ReaderProbe.Run(target, 2500, 1500, progress, CancellationToken.None,
                        productionClient, productionSettings);
                });
            }
            catch (Exception ex)
            {
                ProbeSummaryText = Loc.F("检测过程出错：{0}", ex.Message);
                ProbeSummaryTone = "Ng";
            }
            finally
            {
                IsProbing = false;
            }

            FinishProbe();
        }

        /// <summary>把引擎报回来的一步写到界面行上（按 Key 定位，重复报就更新）。</summary>
        private void OnProbeStep(ProbeStep step)
        {
            if (step == null) return;

            // 汇总缓冲：同一个 Key 后报的覆盖先报的（引擎会先报 Running 再报结论）
            int index = _probeSteps.FindIndex(
                x => string.Equals(x.Key, step.Key, StringComparison.OrdinalIgnoreCase));

            if (index >= 0) _probeSteps[index] = step;
            else _probeSteps.Add(step);

            ProbeRowViewModel row = FindProbeRow(step.Key);
            if (row != null) row.Apply(step);

            // 检测中实时更新结论条，别让人干等
            if (step.Level == ProbeLevel.Fail)
            {
                ProbeSummaryText = Loc.F("发现问题：{0}", step.Detail ?? "");
                ProbeSummaryTone = "Ng";
            }
        }

        private void FinishProbe()
        {
            ProbeLevel level;
            string nextAction;
            string conclusion = ReaderProbe.BuildConclusion(_probeSteps, out level, out nextAction);

            ProbeSummaryText = conclusion;
            ProbeSummaryTone = ProbeRowViewModel.ToneOf(level);
            ProbeNextActionText = nextAction ?? "";
            HasProbeNextAction = !string.IsNullOrWhiteSpace(nextAction);
        }

        private void ToggleProbePanel()
        {
            IsProbeExpanded = !IsProbeExpanded;
        }

        /// <summary>
        /// 复制整份体检报告到剪贴板。
        /// <para>
        /// 现场排障最后一步往往是"把结果发给厂家"，没有复制功能就只能拍照。
        /// 报告里包含原始报文，厂家一眼能看出设备回的是什么。
        /// </para>
        /// </summary>
        private void CopyProbeReport()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Loc.T("RFID 读写器通讯体检报告"));
            sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("目标：" + (_probeIp ?? "") + " : " + (_probePortText ?? ""));
            sb.AppendLine();

            for (int i = 0; i < ProbeRows.Count; i++)
            {
                ProbeRowViewModel r = ProbeRows[i];
                sb.AppendLine(r.IndexText + ". " + r.StepTitle + " —— " + r.StatusText);

                if (!string.IsNullOrWhiteSpace(r.Detail))
                    sb.AppendLine("   " + r.Detail);

                if (!string.IsNullOrWhiteSpace(r.Advice))
                    sb.AppendLine("   建议：" + r.Advice);

                if (!string.IsNullOrWhiteSpace(r.Evidence))
                {
                    sb.AppendLine(Loc.T("   报文："));
                    string[] lines = r.Evidence.Replace("\r\n", "\n").Split('\n');
                    for (int k = 0; k < lines.Length; k++)
                        sb.AppendLine("     " + lines[k]);
                }

                sb.AppendLine();
            }

            sb.AppendLine("结论：" + ProbeSummaryText);
            if (HasProbeNextAction)
                sb.AppendLine("下一步：" + ProbeNextActionText);

            string error;
            if (ClipboardService.TrySetText(sb.ToString(), out error))
            {
                _main.Logs.AppendNotice(Loc.T("体检报告已复制到剪贴板"));
            }
            else
            {
                _main.Logs.AppendNotice(Loc.F("复制体检报告失败（剪贴板被占用）：{0}", error));
            }
        }

        /// <summary>按配置铺出可检测的设备，一个都没有时给一个出厂默认值兜底。</summary>
        private void ReloadProbeTargets()
        {
            ProbeTargets.Clear();

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null) continue;

                    int mapped = 0;
                    if (cfg.Antennas != null)
                    {
                        for (int a = 0; a < cfg.Antennas.Count; a++)
                        {
                            AntennaMapping m = cfg.Antennas[a];
                            if (m != null && m.Enabled && m.IsMapped) mapped++;
                        }
                    }

                    ProbeTargets.Add(new ProbeTargetOption
                    {
                        Display = (cfg.Name ?? cfg.Id) + " · " + cfg.AddressText
                                  + (cfg.Enabled ? "" : "（停用）"),
                        Target = new ProbeTarget
                        {
                            DeviceId = cfg.Id,
                            DeviceName = cfg.Name ?? cfg.Id,
                            Ip = cfg.Ip,
                            Port = cfg.Port,
                            Enabled = cfg.Enabled,
                            MappedAntennas = mapped,
                            IsSerial = cfg.TransportValue == ReaderTransport.Serial,
                            ConfiguredLengthOffset = _host.Settings.Reader.Frame == null
                                ? 2
                                : _host.Settings.Reader.Frame.LengthOffset
                        }
                    });
                }
            }

            if (ProbeTargets.Count == 0)
            {
                ProbeTargets.Add(new ProbeTargetOption
                {
                    Display = Loc.T("手动输入（配置里没有设备）"),
                    Target = new ProbeTarget
                    {
                        DeviceId = "manual",
                        DeviceName = Loc.T("手动输入"),
                        Ip = "192.168.0.178",   // R2000 模块出厂默认 IP
                        Port = 4001,
                        Enabled = true,
                        MappedAntennas = 1,
                        ConfiguredLengthOffset = _host.Settings.Reader.Frame == null
                            ? 2
                            : _host.Settings.Reader.Frame.LengthOffset
                    }
                });
            }

            SelectedProbeTarget = ProbeTargets[0];
        }

        /// <summary>把界面上的输入读成一个探测目标（IP 以手输为准，容错留空）。</summary>
        private ProbeTarget BuildProbeTarget()
        {
            int port;
            if (!int.TryParse((_probePortText ?? "").Trim(), out port))
                port = 4001;

            string ip = (_probeIp ?? "").Trim();

            ProbeTargetOption option = _selectedProbeTarget;
            if (option != null && option.Target != null)
            {
                return new ProbeTarget
                {
                    DeviceId = option.Target.DeviceId,
                    DeviceName = option.Target.DeviceName,
                    Ip = ip,
                    Port = port,
                    Enabled = option.Target.Enabled,
                    MappedAntennas = option.Target.MappedAntennas,
                    IsSerial = option.Target.IsSerial,
                    ConfiguredLengthOffset = option.Target.ConfiguredLengthOffset
                };
            }

            return new ProbeTarget
            {
                DeviceId = "manual",
                DeviceName = Loc.T("手动输入"),
                Ip = ip,
                Port = port,
                Enabled = true,
                MappedAntennas = 1
            };
        }

        /// <summary>
        /// 复位成 6 个"待检测"行。
        /// <para>
        /// 【为什么要预铺满】空白面板等于"我不知道这页能干什么"。
        /// 先列出要检查的 6 项，用户一眼知道覆盖范围，也知道检测会往哪走。
        /// </para>
        /// </summary>
        private void ResetProbeRows()
        {
            ProbeRows.Clear();
            ProbeRows.Add(new ProbeRowViewModel("config", "1", "配置核对",
                "设备是否启用、IP 和端口填得对不对"));
            ProbeRows.Add(new ProbeRowViewModel("subnet", "2", "本机网络环境",
                "工控机网卡是否和设备在同一网段"));
            ProbeRows.Add(new ProbeRowViewModel("ping", "3", "物理连通（Ping）",
                "设备是否上电、网线是否通"));
            ProbeRows.Add(new ProbeRowViewModel("tcp", "4", "TCP 端口",
                "4001 端口能否建立连接"));
            ProbeRows.Add(new ProbeRowViewModel("firmware", "5", "读取固件版本",
                "设备是否按 R2000 协议应答"));
            ProbeRows.Add(new ProbeRowViewModel("antenna", "6", "读取工作天线",
                "设备当前使用的天线口"));
        }

        private ProbeRowViewModel FindProbeRow(string key)
        {
            for (int i = 0; i < ProbeRows.Count; i++)
            {
                if (string.Equals(ProbeRows[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return ProbeRows[i];
            }
            return null;
        }
    }

    /// <summary>报文流的一行。</summary>
        public class TraceRowViewModel
        {
        public TraceRowViewModel(CommTraceEventArgs e, bool showHex)
        {
            TimeText = e.Time.ToString("HH:mm:ss.fff");
            Channel = e.Channel;
            DirectionText = e.IsSend ? "→ " + e.Channel : "← " + e.Channel;
            IsSend = e.IsSend;
            IsAbnormal = e.IsAbnormal;
            Note = e.Note;
            _raw = e.Raw;
            _showHex = showHex;
        }

        private readonly byte[] _raw;
        private bool _showHex;

        /// <summary>切换十六进制 / 可读文本（界面开关直接改它，历史行一起刷新）。</summary>
        public bool ShowHex
        {
            get { return _showHex; }
            set
            {
                if (_showHex == value) return;
                _showHex = value;
                RaisePayload();
            }
        }

        private void RaisePayload()
        {
            // TraceRowViewModel 不是 ViewModelBase（高频行，省通知开销），
            // 这里手动触发一次 PropertyChanged 即可。
            var handler = PropertyChanged;
            if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("PayloadText"));
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public string PayloadText
        {
            get
            {
                if (_raw == null || _raw.Length == 0) return "";
                return _showHex
                    ? ReaderFrame.ToHex(_raw)
                    : System.Text.Encoding.ASCII.GetString(_raw).Trim();
            }
        }

        public string TimeText { get; private set; }
        public string Channel { get; private set; }
        public string DirectionText { get; private set; }
        public bool IsSend { get; private set; }
        public bool IsAbnormal { get; private set; }
        public string Note { get; private set; }
    }

    /// <summary>
    /// 体检下拉框的一项（显示文本 + 背后完整的探测目标）。
    /// <para>
    /// 【为什么不直接用字符串】下拉项里要带出 IP / 端口 / 是否启用 / 已映射天线数，
    /// 从 "设备一 · 192.168.0.171 : 4001" 这种文本里反解析既脆弱又难维护。
    /// </para>
    /// </summary>
    public sealed class ProbeTargetOption
    {
        /// <summary>下拉框显示文本。</summary>
        public string Display { get; set; }

        /// <summary>对应的探测目标。</summary>
        public ProbeTarget Target { get; set; }

        public override string ToString()
        {
            return Display ?? "";
        }
    }

    /// <summary>
    /// 体检步骤的一行（6 行固定步骤的界面载体）。
    ///
    /// <para>
    /// 【为什么不做成"写完再渲染"】<br/>
    /// 体检要 5~10 秒，逐行亮起来能让现场知道"它还在跑、跑到哪一步了"。
    /// 每步的 <see cref="Tone"/> 直接喂给 <c>ChipPresenter</c>，
    /// 颜色跟随主题，不在 VM 里存画刷快照（换肤后会失效，见 AGENTS.md 坑位表）。
    /// </para>
    /// </summary>
    public class ProbeRowViewModel : ViewModelBase
    {
        public ProbeRowViewModel(string key, string indexText, string title, string hint)
        {
            Key = key;
            IndexText = indexText;
            _stepTitle = title;
            _level = ProbeLevel.Pending;
            _statusText = Loc.T("待检测");
            _tone = "Plain";
            _iconText = "○";
            _detail = hint ?? "";
        }

        /// <summary>稳定标识，与引擎的 <see cref="ProbeStep.Key"/> 对应。</summary>
        public string Key { get; private set; }

        /// <summary>序号（"1"~"6"）。</summary>
        public string IndexText { get; private set; }

        private string _stepTitle;
        public string StepTitle
        {
            get { return _stepTitle; }
            private set { Set(ref _stepTitle, value); }
        }

        private ProbeLevel _level;
        public ProbeLevel Level
        {
            get { return _level; }
            private set { Set(ref _level, value); }
        }

        private string _statusText;
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>"Ok" / "Warn" / "Ng" / "Info" / "Plain"，给 ChipPresenter 用。</summary>
        private string _tone;
        public string Tone
        {
            get { return _tone; }
            private set { Set(ref _tone, value); }
        }

        private string _iconText;
        public string IconText
        {
            get { return _iconText; }
            private set { Set(ref _iconText, value); }
        }

        private string _detail;
        public string Detail
        {
            get { return _detail; }
            private set { Set(ref _detail, value); }
        }

        private string _advice;
        public string Advice
        {
            get { return _advice; }
            private set
            {
                if (Set(ref _advice, value))
                    Raise(nameof(ShowAdvice));
            }
        }

        private string _evidence;
        public string Evidence
        {
            get { return _evidence; }
            private set
            {
                if (!Set(ref _evidence, value)) return;
                RaiseAll(nameof(ShowEvidence), nameof(EvidenceOneLine));
            }
        }

        public bool ShowAdvice
        {
            get { return !string.IsNullOrWhiteSpace(_advice); }
        }

        public bool ShowEvidence
        {
            get { return !string.IsNullOrWhiteSpace(_evidence); }
        }

        /// <summary>
        /// 证据的单行版本（卡片里只占一行，鼠标悬停看全文）。
        /// <para>
        /// 完整报文是多行的（发送/接收/口径/校验），直接铺开会把 6 格网格撑得参差不齐。
        /// </para>
        /// </summary>
        public string EvidenceOneLine
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_evidence)) return "";
                return _evidence.Replace("\r\n", "  ").Replace("\n", "  ");
            }
        }

        /// <summary>把引擎结果贴到这一行上。</summary>
        public void Apply(ProbeStep step)
        {
            if (step == null) return;

            if (!string.IsNullOrWhiteSpace(step.Title))
                StepTitle = step.Title;

            Level = step.Level;
            StatusText = StatusOf(step.Level);
            Tone = ToneOf(step.Level);
            IconText = IconOf(step.Level);
            Detail = step.Detail ?? "";
            Advice = step.Advice ?? "";
            Evidence = step.Evidence ?? "";
        }

        public static string ToneOf(ProbeLevel level)
        {
            switch (level)
            {
                case ProbeLevel.Pass: return "Ok";
                case ProbeLevel.Warn: return "Warn";
                case ProbeLevel.Fail: return "Ng";
                case ProbeLevel.Running: return "Info";
                default: return "Plain";
            }
        }

        private static string StatusOf(ProbeLevel level)
        {
            switch (level)
            {
                case ProbeLevel.Pass: return Loc.T("通过");
                case ProbeLevel.Warn: return Loc.T("注意");
                case ProbeLevel.Fail: return Loc.T("失败");
                case ProbeLevel.Running: return Loc.T("检测中");
                case ProbeLevel.Skip: return Loc.T("跳过");
                default: return Loc.T("待检测");
            }
        }

        /// <summary>
        /// 图标只用项目已验证过的字符（✓ ⚠ ◐ ○）。
        /// 生僻符号在微软雅黑里缺字形时 WPF 不报错，只画一个空心方框（见 AGENTS.md 坑位表）。
        /// </summary>
        private static string IconOf(ProbeLevel level)
        {
            switch (level)
            {
                case ProbeLevel.Pass: return "✓";
                case ProbeLevel.Warn: return "⚠";
                case ProbeLevel.Fail: return "✕";
                case ProbeLevel.Running: return "◐";
                case ProbeLevel.Skip: return "–";
                default: return "○";
            }
        }
    }
}
