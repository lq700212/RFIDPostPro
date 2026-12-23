using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 运行总览页 VM（设计稿 v2 page=main）。
    ///
    /// <para>
    /// 【v2 重排】旧版是"产线轨道 + 载体胶囊"，v2 设计稿改成操作员更好读的三块：
    /// ① 顶部一条仪表条（今日读取 / MES 成功率 / 在线设备 / 采集状态）；
    /// ② 左侧 9 行工位表（编号 + 名称、今日读取、最近一次读取、状态）；
    /// ③ 右侧读写器方块（最多 6 台，超出折叠成提示行）+ 最近读取流水。
    /// 状态口径见 Docs/00_项目总纲.md §5.1：30 秒内读到=在读、≥30 秒无读取=空闲
    /// （2026-12-23 取消原「超时」「停滞」档，超 30 秒统一「空闲」，避免被客户当成故障），
    /// 工位来源设备全断=断线（比"未读到"更严重，必须先标红）。
    /// </para>
    ///
    /// <para>
    /// 【为什么每秒刷新状态而不是 30 秒】状态灯是操作员判断"产线还活着吗"的第一信号，
    /// 1 秒刷新只遍历 9 行、几乎不耗 CPU；KPI 数字本身由记录事件驱动，不靠轮询。
    /// </para>
    /// </summary>
    public class MainOverviewViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        /// <summary>工位行（按 SortOrder，工位号不连续也照实显示）。</summary>
        public ObservableCollection<StationRowViewModel> Stations { get; private set; }

        /// <summary>读写器方块（全部设备，数量任意；启用设备排前面）。</summary>
        public ObservableCollection<DeviceTileViewModel> Readers { get; private set; }

        /// <summary>
        /// 读写器区实际渲染的方块（折叠后，最多 <see cref="MaxVisibleReaders"/> 个）。
        /// <para>
        /// 【为什么多一个集合】绑定 <see cref="Readers"/> 的话，设备一多整张卡
        /// 无限变高，把下面的实时日志挤没。视图绑这个"可见集合"，
        /// 超出部分折叠成一行提示，VM 层就把多出来的设备剔掉了。
        /// </para>
        /// </summary>
        public ObservableCollection<DeviceTileViewModel> VisibleReaders { get; private set; }

        /// <summary>最近读取流水（最新在上，界面滚动显示）。</summary>
        public ObservableCollection<FlowRowViewModel> RecentReads { get; private set; }

        /// <summary>
        /// 首屏实时日志（原独立"日志查看"页下线后搬到右下角）。
        /// <para>
        /// 【为什么复用 LogsViewModel】日志的订阅、两级缓冲、关键词筛选、清空/打开目录
        /// 都已经在 LogsViewModel 里验证过，首屏只是换一个更紧凑的视图展示同一份数据。
        /// 新建一份会变成两个订阅者各存一份缓冲，内存与行为都不一致。
        /// </para>
        /// </summary>
        public LogsViewModel Logs { get { return _main.Logs; } }

        private const int MaxRecentReads = 200;

        private long _todayReadCount;
        private long _recCount;
        private long _errCount;
        private int _onlineDevices;
        private int _totalDevices;
        private DateTime? _lastAckAt;
        private readonly Queue<DateTime> _recentReadTimes = new Queue<DateTime>();

        /// <summary>
        /// 今日明细缓存上限。
        /// <para>
        /// 【为什么是 5 万】单日峰值实测约 3 万条（2026-06-15，29,525 条），
        /// 5 万留出余量；每条 ReadRecord 约 200 字节，5 万条约 10MB，可以接受。
        /// 超上限后停止缓存（KPI 继续计数），弹窗里会明确提示"明细只保留最近 N 条"，
        /// 不做 RemoveAt(0) ——那样每条新记录都要搬 5 万元素，白天高峰会卡 UI 线程。
        /// </para>
        /// </summary>
        /// <summary>今日明细缓存上限（弹窗截断提示也用它，所以是 public const）。</summary>
        public const int MaxTodayRecords = 50000;

        /// <summary>今天一共生成过多少条记录（不受明细缓存上限影响，与 KPI 同源）。</summary>
        private readonly List<ReadRecord> _todayRecords = new List<ReadRecord>(4096);
        private bool _todayTruncated;

        /// <summary>"今日"的日期（跨天检测用）与今日起算时刻（页脚"HH:mm 起算"用）。</summary>
        private DateTime _countDate = DateTime.Today;
        private DateTime _todayStartAt = DateTime.Now;

        public MainOverviewViewModel(AppHost host, MainViewModel main)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (main == null) throw new ArgumentNullException(nameof(main));

            _host = host;
            _main = main;

            Stations = new ObservableCollection<StationRowViewModel>();
            Readers = new ObservableCollection<DeviceTileViewModel>();
            VisibleReaders = new ObservableCollection<DeviceTileViewModel>();
            RecentReads = new ObservableCollection<FlowRowViewModel>();

            OpenTodayReadsCommand = new RelayCommand(() => OpenReadDetail(null, null));

            BuildStations();
            BuildReaders();

            host.RecordProduced += OnRecordProduced;
            host.RecordUpdated += OnRecordUpdated;
            host.ReaderStateChanged += (s, e) => UiInvoke(RefreshDeviceStats);
            host.MesStateChanged += (s, e) => UiInvoke(RefreshDeviceStats);

            DispatcherTimer timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.Tick += (s, e) => Tick();
            timer.Start();

            RefreshDeviceStats();
        }

        // ================= 仪表条 =================

        public string TodayReadText
        {
            get { return _todayReadCount.ToString("N0"); }
        }

        public string RecentMinuteText
        {
            get { return Loc.F("最近 1 分钟 {0} 条", _recentReadTimes.Count); }
        }

        /// <summary>
        /// 点「今日读取」大数字 → 打开今天全部读取明细。
        /// <para>
        /// 口径与 KPI 完全同源（同一个 <see cref="ReadRecord"/> 事件流），
        /// 不会出现"数字 5、点开只有 3 条"的对不上情况；唯一例外是超过
        /// <see cref="MaxTodayRecords"/> 后明细截断，弹窗里有明确提示。
        /// </para>
        /// </summary>
        public System.Windows.Input.ICommand OpenTodayReadsCommand { get; private set; }

        /// <summary>成功率文本：无数据时显示“—”，避免 0.0% 被误读成“全部失败”。</summary>
        public string SuccessRateText
        {
            get
            {
                long total = _recCount + _errCount;
                if (total == 0) return "—";
                return ((double)_recCount / total * 100.0).ToString("0.0") + "%";
            }
        }

        /// <summary>成功率大数字部分（不含 % 号，% 单独小一号显示）。</summary>
        public string SuccessRateValueText
        {
            get
            {
                long total = _recCount + _errCount;
                if (total == 0) return "—";
                return ((double)_recCount / total * 100.0).ToString("0.0");
            }
        }

        public string SuccessUnitText
        {
            get { return _recCount + _errCount == 0 ? "" : "%"; }
        }

        public bool IsSuccessUnknown
        {
            get { return _recCount + _errCount == 0; }
        }

        public bool HasMesFailures
        {
            get { return _errCount > 0; }
        }

        public string SuccessSubText
        {
            get
            {
                int pending = _host.Pending == null ? 0 : _host.Pending.Count;
                string ack = _lastAckAt.HasValue ? _lastAckAt.Value.ToString("HH:mm:ss") : "—";
                return Loc.F("待重发 {0} 条 · 最近回包 {1}", pending, ack);
            }
        }

        public string OnlineDeviceText
        {
            get { return _onlineDevices + " / " + _totalDevices; }
        }

        /// <summary>在线大数字部分（"5"）。</summary>
        public string OnlineValueText
        {
            get { return _onlineDevices.ToString(); }
        }

        /// <summary>在线总数部分（"/6"，小一号显示）。</summary>
        public string OnlineTotalText
        {
            get { return "/" + _totalDevices; }
        }

        public bool IsAllOnline
        {
            get { return _totalDevices > 0 && _onlineDevices == _totalDevices; }
        }

        public bool IsAllOffline
        {
            get { return _totalDevices > 0 && _onlineDevices == 0; }
        }

        /// <summary>"N/6 在线"胶囊语义色：全在线=Ok、全断线=Ng、部分断线=Warn（ChipPresenter.Tone）。</summary>
        public string ReaderOnlineTone
        {
            get
            {
                if (IsAllOnline) return "Ok";
                if (IsAllOffline) return "Ng";
                return "Warn";
            }
        }

        public bool HasPartialOffline
        {
            get { return _totalDevices > 0 && _onlineDevices > 0 && _onlineDevices < _totalDevices; }
        }

        public string OnlineSubText
        {
            get
            {
                if (_totalDevices == 0) return Loc.T("尚未配置读写器");
                if (_onlineDevices == _totalDevices) return Loc.T("全部在线");
                if (_onlineDevices == 0) return Loc.T("设备全部断线 · 自动重连中");

                string first = null;
                for (int i = 0; i < Readers.Count; i++)
                {
                    if (!Readers[i].IsConnected)
                    {
                        first = Readers[i].Name;
                        break;
                    }
                }
                return Loc.F("{0}断线 · 自动重连中", first ?? Loc.T("部分设备"));
            }
        }

        public string CollectingHintText
        {
            get { return Loc.F("{0} 起算 · 实时刷新", _todayStartAt.ToString("HH:mm")); }
        }

        public bool IsEmpty
        {
            get { return _totalDevices == 0; }
        }

        public bool ShowOfflineBanner
        {
            get { return !IsEmpty && IsAllOffline; }
        }

        public string OfflineBannerTitle
        {
            get { return Loc.F("{0} 台设备全部断线", _totalDevices); }
        }

        /// <summary>工位表脚统计（在读 / 空闲 / 断线 / 未接入）。</summary>
        public string StationFootText
        {
            get
            {
                int active = 0, idle = 0, offline = 0, unmapped = 0;
                for (int i = 0; i < Stations.Count; i++)
                {
                    switch (Stations[i].StatusKind)
                    {
                        case "Ok": active++; break;
                        case "Ng": offline++; break;
                        default:
                            // 状态只有 Ok / Idle / Ng 三档，非在读、非断线统一计入空闲；
                            // 没有启用读点的站单列未接入。
                            if (Stations[i].HasAntennas) idle++;
                            else unmapped++;
                            break;
                    }
                }

                string text = Loc.F("在读 {0} · 空闲 {1} · 断线 {2}", active, idle, offline);
                // 只有真的存在未接线工位时才追加，避免正常产线多一段无意义文案
                return unmapped > 0 ? text + Loc.F(" · 未接入 {0}", unmapped) : text;
            }
        }

        public string StationCountText
        {
            get
            {
                int antennas = 0;
                int mapped = 0;
                int enabled = 0;

                if (_host.Settings != null && _host.Settings.Reader != null)
                {
                    for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                    {
                        ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                        if (cfg == null) continue;

                        // 分母按"设备实际物理口数"算：配置里只存了部分口、
                        // 或换设备改了口数时，都不能把没生成映射的口漏掉。
                        int count = cfg.EffectiveAntennaCount;
                        antennas += count;

                        if (cfg.Antennas == null) continue;

                        for (int a = 0; a < cfg.Antennas.Count; a++)
                        {
                            AntennaMapping m = cfg.Antennas[a];
                            if (m == null || m.Index >= count) continue;

                            if (m.IsMapped) mapped++;
                            if (m.Enabled && m.IsMapped) enabled++;
                        }
                    }
                }

                // 出厂默认按逐口确认表全部映射，只有少数空口 Enabled=false。
                // 此时不能再报"46 / 48 已映射"——那是"漏配两个口"的意思，
                // 现场会去查不存在的接线错误；应报"46 / 48 个天线口启用"。
                string points;
                if (antennas == 0)
                    points = Loc.T("未配置天线");
                else if (mapped == antennas)
                    points = enabled == antennas
                        ? Loc.F("{0} 个天线口", antennas)
                        : Loc.F("{0} / {1} 个天线口启用", enabled, antennas);
                else
                    points = Loc.F("{0} / {1} 个天线口已映射", mapped, antennas);

                return Loc.F("{0} 个工位 · {1}", Stations.Count, points);
            }
        }

        public string ReaderOnlineText
        {
            get { return Loc.F("{0}/{1} 在线", _onlineDevices, _totalDevices); }
        }

        /// <summary>
        /// 读写器区的网格列数。
        /// <para>
        /// 【为什么不用固定列数】右栏宽度有限，设备从 6 台涨到 12 台是现场常态
        /// （每台 8 天线 = 48 读取点）。固定 2 列会把右栏撑到十几行，
        /// 把下面的实时日志挤没——日志才是操作员看得最多的。
        /// </para>
        /// <para>
        /// 【列数怎么定】看**实际可见**的设备数（折叠后最多 6 台），
        /// 在 {2,3} 里挑一个让末行最整齐的：
        /// <list type="bullet">
        /// <item>2 台 → 1 列？太窄，固定 2 列（1 行 × 2）</item>
        /// <item>3 台 → 3 列（1 行填满，比 2 列留 1 空好）</item>
        /// <item>4 台 → 2 列（2×2 满）</item>
        /// <item>5 台 → 3 列（3+2，只差 1）</item>
        /// <item>6 台 → 3 列（2 行 × 3 满）或 2 列（3 行 × 2 满），取 3 列更高更省高度</item>
        /// </list>
        /// </para>
        /// </summary>
        public int ReaderGridColumns
        {
            get
            {
                // 右栏卡片宽 412：固定 2 列（每张 ~185px），长状态词（Offline / Нет связи / 断开等）
                // 才放得下且不挤掉设备名；最多显示 6 台 = 2 列 × 3 行，仍在卡高上限内。
                return 2;
            }
        }

        /// <summary>
        /// 读写器区"折叠显示"的设备数上限。
        /// <para>
        /// 【为什么要有上限】读写器区是概览，看个大概就够；
        /// 具体每台设备的配置去「设备与通讯」页看，这里只负责一眼看全在线状态。
        /// 超出的设备折叠成一行提示，点「查看全部」跳设备页。
        /// </para>
        /// <para>
        /// 【为什么是 6 不是 8】上限必须与网格列数配合成"整齐矩形"，
        /// 否则末行缺 1~2 个卡，右边空一大块很难看。
        /// 6 = 2 列 × 3 行、3 列 × 2 行，两种列数下都填满。
        /// </para>
        /// </summary>
        public const int MaxVisibleReaders = 6;

        /// <summary>读写器区实际显示的设备数（折叠后）。</summary>
        public int VisibleReaderCount
        {
            get { return Readers.Count <= MaxVisibleReaders ? Readers.Count : MaxVisibleReaders; }
        }

        /// <summary>被折叠掉的设备数（0 = 全部显示）。</summary>
        public int HiddenReaderCount
        {
            get { return Readers.Count - VisibleReaderCount; }
        }

        /// <summary>是否有设备被折叠（控制"还有 N 台"提示行的显隐）。</summary>
        public bool HasHiddenReaders
        {
            get { return HiddenReaderCount > 0; }
        }

        /// <summary>"还有 N 台…"提示文案（折叠时才有）。</summary>
        public string HiddenReadersText
        {
            get
            {
                int hidden = HiddenReaderCount;
                if (hidden <= 0) return "";

                // 只点名前 2 台：这一行宽度有限，名字太多会挤掉「查看全部设备」链接。
                // 完整清单去「设备与通讯」页看（那里本来就是设备明细）。
                List<string> names = new List<string>();
                for (int i = MaxVisibleReaders; i < Readers.Count && names.Count < 2; i++)
                    names.Add(Readers[i].Name);

                string list = string.Join("、", names.ToArray());
                if (hidden > names.Count) list += " …";

                return Loc.F("还有 {0} 台未显示：{1}", hidden, list);
            }
        }

        // ================= 页面跳转（横幅 / 卡脚链接） =================

        public System.Windows.Input.ICommand GoDevicesCommand { get { return _main.GoDevicesCommand; } }

        public System.Windows.Input.ICommand GoStationsCommand { get { return _main.GoStationsCommand; } }

        public System.Windows.Input.ICommand GoRecordsCommand { get { return _main.GoRecordsCommand; } }

        public System.Windows.Input.ICommand GoDiagnosticsCommand { get { return _main.GoDiagnosticsCommand; } }

        // ================= 事件 =================

        private void OnRecordProduced(object sender, ReadRecord record)
        {
            if (record == null) return;

            UiInvoke(() =>
            {
                _todayReadCount++;

                // 明细缓存：尾部追加 O(1)，弹窗打开时倒序读（最新在上）。
                // 超上限只置标记、不驱逐旧数据（见 MaxTodayRecords 注释）。
                if (_todayRecords.Count < MaxTodayRecords)
                    _todayRecords.Add(record);
                else
                    _todayTruncated = true;

                _recentReadTimes.Enqueue(record.ReadAt);

                StationRowViewModel row = FindStation(record.StationId);
                if (row != null) row.RegisterRead(record);

                RecentReads.Insert(0, new FlowRowViewModel(record));
                while (RecentReads.Count > MaxRecentReads)
                    RecentReads.RemoveAt(RecentReads.Count - 1);

                RefreshLastFlag();
                RaiseAll(nameof(TodayReadText), nameof(RecentMinuteText),
                         nameof(StationFootText));
            });
        }

        private void OnRecordUpdated(object sender, ReadRecord record)
        {
            if (record == null) return;

            UiInvoke(() =>
            {
                if (record.MesResult == MesResult.Rec)
                {
                    _recCount++;
                    _lastAckAt = record.AckedAt ?? DateTime.Now;
                }
                else if (record.MesResult == MesResult.Err)
                {
                    _errCount++;
                    _lastAckAt = record.AckedAt ?? DateTime.Now;
                }

                for (int i = 0; i < RecentReads.Count; i++)
                {
                    if (RecentReads[i].RecordId == record.Id)
                    {
                        RecentReads[i].UpdateResult(record);
                        break;
                    }
                }

                RaiseAll(nameof(SuccessRateText), nameof(SuccessRateValueText),
                         nameof(SuccessUnitText), nameof(SuccessSubText),
                         nameof(IsSuccessUnknown), nameof(HasMesFailures));
            });
        }

        /// <summary>
        /// 语言切换后立即重算所有工位状态文字（不等下一秒 Tick）。
        /// <para>
        /// 【为什么需要】工位状态（在读/空闲/断线/未接入）是<b>缓存的字段值</b>，
        /// 语言切换后不会自动变。不主动刷一次，切完语言会看到"一半译文、一半旧中文"。
        /// </para>
        /// </summary>
        public void RefreshAllStateText()
        {
            Tick();
        }

        private void Tick()
        {
            DateTime now = DateTime.Now;

            RollOverIfNeeded(now);

            while (_recentReadTimes.Count > 0 && (now - _recentReadTimes.Peek()).TotalSeconds > 60)
                _recentReadTimes.Dequeue();

            for (int i = 0; i < Stations.Count; i++)
                Stations[i].RefreshState(now);

            RaiseAll(nameof(RecentMinuteText), nameof(StationFootText),
                     nameof(SuccessSubText), nameof(OnlineSubText), nameof(ReaderOnlineText));
        }

        /// <summary>
        /// 跨天归零。
        /// <para>
        /// 【为什么必须有】早期"今日读取"实际上是"本次运行累计"：连续跑过夜后，
        /// 第二天早上仍显示昨天的数字，操作员会拿它当班产对账，口径就错了。
        /// 这里在每秒 Tick 里做一次日期比较（开销可忽略），过零点就把今日计数、
        /// 今日明细、各工位今日计数一并清零；「最近 1 分钟」队列不清（它是滚动窗口，
        /// 跨天那一分钟的读取仍应算数，交给它自己滚动出队）。
        /// </para>
        /// <para>
        /// 程序重启后总览的「今日读取」仍从 0 开始（总览只统计本次运行产生的记录）；
        /// 完整读取记录已按天落盘到 data\read-records.db，历史与跨天记录去「数据查询」页查。
        /// 弹窗底栏已明确写出这一点，避免现场误以为丢数据。
        /// </para>
        /// </summary>
        private void RollOverIfNeeded(DateTime now)
        {
            if (now.Date == _countDate) return;

            _countDate = now.Date;
            _todayStartAt = now.Date;
            _todayReadCount = 0;
            _todayRecords.Clear();
            _todayTruncated = false;

            for (int i = 0; i < Stations.Count; i++)
                Stations[i].ResetTodayCount();

            RaiseAll(nameof(TodayReadText), nameof(CollectingHintText));
        }

        /// <summary>
        /// 打开读取明细弹窗。
        /// <paramref name="stationId"/> 为 null = 今天全部工位；否则只取该工位。
        /// 传进来的行是**快照**（弹窗打开那一刻的结果状态），不跟随后续回包刷新。
        /// </summary>
        private void OpenReadDetail(string stationId, string stationName)
        {
            List<ReadDetailRowViewModel> rows = new List<ReadDetailRowViewModel>();
            for (int i = _todayRecords.Count - 1; i >= 0; i--)
            {
                ReadRecord record = _todayRecords[i];
                if (record == null) continue;

                // 总览一行 = 一个站（基础号 4101），点开要含该站进站 4101 与出站 4101_1 的全部记录。
                if (stationId != null
                    && !string.Equals(StationIdFormat.BaseOf(record.StationId),
                                      StationIdFormat.BaseOf(stationId), StringComparison.Ordinal))
                    continue;

                rows.Add(new ReadDetailRowViewModel(record));
            }

            // 表格最后一行不画下边框（设计稿 .fl:last-child），否则底部显得厚重
            if (rows.Count > 0) rows[rows.Count - 1].IsLast = true;

            string scope;
            if (stationId == null)
            {
                scope = Loc.T("全部工位");
            }
            else
            {
                scope = string.IsNullOrWhiteSpace(stationName)
                    ? stationId
                    : stationId + " " + stationName;
            }

            ReadDetailDialogViewModel vm = new ReadDetailDialogViewModel(
                _countDate, scope, stationId == null, rows, _todayReadCount, _todayTruncated);
            DialogService.ShowReadDetail(vm);
        }

        private void RefreshLastFlag()
        {
            for (int i = 0; i < RecentReads.Count; i++)
                RecentReads[i].IsLast = i == RecentReads.Count - 1;
        }

        private void RefreshDeviceStats()
        {
            int online = 0;
            int total = 0;

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null || !cfg.Enabled) continue;

                    total++;
                    var client = _host.FindReaderClient(cfg.Id);
                    if (client != null && client.IsConnected) online++;
                }
            }

            _totalDevices = total;
            _onlineDevices = online;

            for (int i = 0; i < Readers.Count; i++)
                Readers[i].RefreshConnection();

            for (int i = 0; i < Stations.Count; i++)
                Stations[i].RefreshState(DateTime.Now);

            RaiseAll(nameof(OnlineDeviceText), nameof(OnlineValueText), nameof(OnlineTotalText),
                     nameof(OnlineSubText),
                     nameof(IsAllOnline), nameof(HasPartialOffline), nameof(IsAllOffline),
                     nameof(ReaderOnlineTone),
                     nameof(ShowOfflineBanner), nameof(OfflineBannerTitle),
                     nameof(IsEmpty), nameof(ReaderOnlineText),
                     nameof(ReaderGridColumns), nameof(VisibleReaderCount),
                     nameof(HiddenReaderCount), nameof(HasHiddenReaders),
                     nameof(HiddenReadersText),
                     nameof(SuccessSubText), nameof(StationFootText));
        }

        // ================= 构建 =================

        /// <summary>
        /// 工位显示名/天线数变化后重建工位轨道（映射页内联编辑时调用）。
        /// <para>
        /// 只重建集合、不动设备连接：每行的实时状态由下一轮 RefreshState 恢复。
        /// </para>
        /// </summary>
        public void ReloadStations()
        {
            BuildStations();
        }

        private void BuildStations()
        {
            Stations.Clear();
            if (_host.Settings == null || _host.Settings.Stations == null) return;

            List<Station> list = new List<Station>(_host.Settings.Stations);
            list.Sort((a, b) =>
            {
                if (a == null) return 1;
                if (b == null) return -1;
                return a.SortOrder.CompareTo(b.SortOrder);
            });

            for (int i = 0; i < list.Count; i++)
            {
                Station st = list[i];
                if (st == null || !st.Enabled) continue;

                int antennas = CountAntennas(st.StationId);
                Stations.Add(new StationRowViewModel(st, antennas, _host, Stations.Count,
                    row => OpenReadDetail(row.StationId, row.StationName)));
            }

            Raise(nameof(StationCountText));
        }

        private int CountAntennas(string stationId)
        {
            int count = 0;
            if (_host.Settings == null || _host.Settings.Reader == null) return 0;

            for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
            {
                ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                if (cfg == null || cfg.Antennas == null) continue;

                for (int a = 0; a < cfg.Antennas.Count; a++)
                {
                    AntennaMapping m = cfg.Antennas[a];
                    if (m == null || !m.Enabled || !m.IsMapped) continue;

                    // 出站读点 4101_1 也计入 4101 站，否则站行读点数少一半、离线判断漏口。
                    if (string.Equals(StationIdFormat.BaseOf(m.StationId), stationId, StringComparison.Ordinal))
                        count++;
                }
            }
            return count;
        }

        private void BuildReaders()
        {
            Readers.Clear();
            VisibleReaders.Clear();
            if (_host.Settings == null || _host.Settings.Reader == null) return;

            // 两遍扫描：启用设备优先占可见名额。
            // 【为什么】停用设备不参与采集、不计入在线数，让它占着折叠名额的话，
            // 会出现"在用的设备没显示出来，提示却说还有 N 台"的怪现象。
            // 同一组内保持配置顺序（按现场接线从前往后是业务语义）。
            for (int pass = 0; pass < 2; pass++)
            {
                bool wantEnabled = pass == 0;

                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null) continue;
                    if (cfg.Enabled != wantEnabled) continue;

                    DeviceTileViewModel tile = new DeviceTileViewModel(cfg, _host);
                    Readers.Add(tile);

                    // 只把前 N 台放进可见集合，超出的折叠成提示行
                    if (VisibleReaders.Count < MaxVisibleReaders)
                        VisibleReaders.Add(tile);
                }
            }

            RaiseAll(nameof(ReaderGridColumns), nameof(VisibleReaderCount),
                     nameof(HiddenReaderCount), nameof(HasHiddenReaders),
                     nameof(HiddenReadersText));
        }

        private StationRowViewModel FindStation(string stationId)
        {
            string baseId = StationIdFormat.BaseOf(stationId);
            if (baseId.Length == 0) return null;

            for (int i = 0; i < Stations.Count; i++)
            {
                if (string.Equals(Stations[i].StationId, baseId, StringComparison.Ordinal))
                    return Stations[i];
            }
            return null;
        }
    }

    /// <summary>
    /// 工位表一行：编号/名称、读取点数、今日读取、最近一次读取、状态。
    /// </summary>
    public class StationRowViewModel : ViewModelBase
    {
        private readonly Station _station;
        private readonly AppHost _host;
        /// <summary>
        /// 「在读」保持时长（秒）：最近一次读取距今小于该值=在读，其余=空闲。
        /// <para>
        /// 【唯一阈值来源】Tick 刷新与 RegisterRead 立即刷新都必须走这里，不在调用方另写数字；
        /// 改这个值要同步总览图例、7 个语言包与设计稿（见 Docs/00_项目总纲.md §5.1）。
        /// </para>
        /// </summary>
        private const int HoldActiveSeconds = 30;

        private readonly int _antennaCount;

        private long _todayCount;
        private DateTime? _lastReadAt;
        private string _lastCarrierId;
        private string _statusKind = "Idle";
        private string _statusText = Loc.T("空闲");

        public StationRowViewModel(Station station, int antennaCount, AppHost host, int index,
                                   Action<StationRowViewModel> openReads)
        {
            _station = station;
            _antennaCount = antennaCount;
            _host = host;
            IsOdd = index % 2 == 1;

            OpenReadsCommand = new RelayCommand(() =>
            {
                if (openReads != null) openReads(this);
            });
        }

        /// <summary>点「今日读取」数字 → 只看这个工位的明细（由总览 VM 统一弹窗）。</summary>
        public System.Windows.Input.ICommand OpenReadsCommand { get; private set; }

        /// <summary>
        /// 无障碍名必须带工位号：24 行按钮同名会让 UIA 无法唯一定位
        /// （本项目"表格每行按钮都叫详情"踩过这个坑）。
        /// </summary>
        public string OpenReadsAutomationName
        {
            get { return Loc.F("查看工位 {0} 的今日读取明细", _station.StationId); }
        }

        /// <summary>斑马纹：奇数行淡底（设计稿 .tbl tbody tr:nth-child(even)）。</summary>
        public bool IsOdd { get; private set; }

        public string StationId { get { return _station.StationId; } }

        public string StationName
        {
            get { return string.IsNullOrWhiteSpace(_station.DisplayName) ? "—" : _station.DisplayName; }
        }

        public string AntennaCountText { get { return Loc.F("{0} 个读取点", _antennaCount); } }

        /// <summary>是否有启用的读点（未接线的工位不能按"断线"标红）。</summary>
        public bool HasAntennas { get { return _antennaCount > 0; } }

        public string TodayCountText { get { return _todayCount.ToString("N0"); } }

        public string LastTimeText
        {
            get
            {
                if (!_lastReadAt.HasValue) return "—";
                DateTime t = _lastReadAt.Value;
                // 跨天（昨天及更早）补上日期：只显示 HH:mm:ss 会让人误以为是今天读到的时间。
                // 当天仍只显示时分秒，保持列紧凑。
                return t.Date == DateTime.Today
                    ? t.ToString("HH:mm:ss")
                    : t.ToString("MM-dd HH:mm:ss");
            }
        }

        public string LastCarrierText
        {
            get { return string.IsNullOrWhiteSpace(_lastCarrierId) ? "—" : "X" + _lastCarrierId; }
        }

        /// <summary>Ok / Idle / Ng（决定胶囊底色与左侧色条）。</summary>
        public string StatusKind
        {
            get { return _statusKind; }
            private set
            {
                if (Set(ref _statusKind, value))
                    RaiseAll(nameof(StatusTag), nameof(RowKind), nameof(HasDot));
            }
        }

        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>StatusChip 的 Tag（Ok/Ng/Plain）。</summary>
        public string StatusTag
        {
            get
            {
                if (_statusKind == "Ok") return "Ok";
                if (_statusKind == "Ng") return "Ng";
                return "Plain";
            }
        }

        /// <summary>行左侧 3px 色条："" / Ng（设计稿 tr.ng）。</summary>
        public string RowKind
        {
            get { return _statusKind == "Ng" ? "Ng" : ""; }
        }

        public bool HasDot
        {
            get { return _statusKind != "Idle"; }
        }

        /// <summary>收到一条本工位的读取记录。</summary>
        public void RegisterRead(ReadRecord record)
        {
            _todayCount++;
            _lastReadAt = record.ReadAt;
            _lastCarrierId = record.CarrierId;

            RaiseAll(nameof(TodayCountText), nameof(LastTimeText), nameof(LastCarrierText));
            RefreshState(DateTime.Now);
        }

        /// <summary>
        /// 跨天清零"今日读取"。
        /// <para>
        /// 只清计数，不动 <see cref="_lastReadAt"/> / <see cref="_lastCarrierId"/>：
        /// 「最近一次读取」是绝对时间语义，过零点后仍保留最后读到的时刻供排障，
        /// 清掉反而会显示成"从未读过"，丢掉现场排查线索。
        /// </para>
        /// </summary>
        public void ResetTodayCount()
        {
            // 跨天后「最近一次读取」可能要从 HH:mm:ss 变成 MM-dd HH:mm:ss，
            // 不管昨天有没有计数都要重新通知一次。
            Raise(nameof(LastTimeText));
            if (_todayCount == 0) return;
            _todayCount = 0;
            Raise(nameof(TodayCountText));
        }

        /// <summary>
        /// 刷新状态（断线优先，其次按最近读取时间分档）。
        /// <para>
        /// 【为什么只分「在读 / 空闲」两档】2026-12-23 现场反馈：原「30 分钟=超时」和「≥5 分钟=停滞」
        /// 档位只会出现在长时间没再读到的站（跨天保留最近读取时间时尤其容易看到），客户容易当成
        /// 故障或 bug。现只保留一档阈值：30 秒内读到=在读，≥30 秒（含本次运行从未读到）=空闲；
        /// 真正的异常由断线独立表达，最近读取时刻仍显示在「最近一次读取」列供排障。
        /// </para>
        /// </summary>
        public void RefreshState(DateTime now)
        {
            string kind;
            string text;

            if (!HasAntennas)
            {
                // 第 6 站起尚未接线（0 个启用读点）不是故障：显示"未接入"灰色。
                // 按"断线"标红会让现场以为设备坏了去排查，白白浪费工时。
                kind = "Idle";
                text = Loc.T("未接入");
            }
            else if (IsStationOffline())
            {
                kind = "Ng";
                text = Loc.T("断线");
            }
            else if (!_lastReadAt.HasValue
                     || (now - _lastReadAt.Value).TotalSeconds >= HoldActiveSeconds)
            {
                kind = "Idle";
                text = Loc.T("空闲");
            }
            else
            {
                kind = "Ok";
                text = Loc.T("在读");
            }

            if (StatusText != text) StatusText = text;
            StatusKind = kind;
        }

        private bool IsStationOffline()
        {
            if (_host.Settings == null || _host.Settings.Reader == null) return true;

            bool anyEnabled = false;
            bool anyConnected = false;

            for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
            {
                ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                if (cfg == null || !cfg.Enabled || cfg.Antennas == null) continue;

                for (int a = 0; a < cfg.Antennas.Count; a++)
                {
                    AntennaMapping m = cfg.Antennas[a];
                    // 口径与 CountAntennas 一致：只认启用且已映射的读点。
                    // 停用读点即使挂在在线设备上，也不能把本站算成"有连接"
                    // （否则启用读点所在设备离线时会被另一台的停用口掩盖，漏报断线）。
                    if (m == null || !m.Enabled || !m.IsMapped) continue;
                    if (!string.Equals(StationIdFormat.BaseOf(m.StationId), _station.StationId, StringComparison.Ordinal))
                        continue;

                    anyEnabled = true;

                    var client = _host.FindReaderClient(cfg.Id);
                    if (client != null && client.IsConnected) anyConnected = true;
                }
            }

            if (!anyEnabled) return true;
            return !anyConnected;
        }
    }

    /// <summary>读写器方块（设计稿 .devbox）：名称、IP、启用天线数、连接状态。</summary>
    public class DeviceTileViewModel : ViewModelBase
    {
        private readonly ReaderConfig _config;
        private readonly AppHost _host;
        private bool _isConnected;

        public DeviceTileViewModel(ReaderConfig config, AppHost host)
        {
            _config = config;
            _host = host;
            RefreshConnection();
        }

        public string Name
        {
            get { return string.IsNullOrWhiteSpace(_config.Name) ? _config.Id : _config.Name; }
        }

        public string IpText { get { return _config.Ip; } }

        public bool Enabled { get { return _config.Enabled; } }

        /// <summary>
        /// 是否已停用（配置里明确关掉）。
        /// <para>
        /// 【为什么单独一个状态】停用不是"故障"。停用的设备不参与采集，
        /// 显示红色"断线"会让操作员以为设备坏了去排查，白白浪费工时。
        /// 所以停用 = 灰、断开 = 红，两种情况一眼分得开。
        /// </para>
        /// </summary>
        public bool IsDisabled { get { return !_config.Enabled; } }

        public bool IsConnected
        {
            get { return _isConnected; }
            private set { Set(ref _isConnected, value); }
        }

        /// <summary>该设备物理天线口数（1~32，配置缺省回落 8，不要写死 8）。</summary>
        private int AntennaTotal { get { return _config.EffectiveAntennaCount; } }

        /// <summary>启用的天线口数（只数物理口范围内的映射行，多余映射行不算）。</summary>
        private int AntennaEnabledCount
        {
            get
            {
                if (_config.Antennas == null) return 0;

                int total = AntennaTotal;
                int enabled = 0;
                for (int i = 0; i < _config.Antennas.Count; i++)
                {
                    AntennaMapping m = _config.Antennas[i];
                    if (m != null && m.Index < total && m.Enabled) enabled++;
                }
                return enabled;
            }
        }

        /// <summary>
        /// 天线口启用数（"6/8"）。
        /// <para>
        /// 【为什么不和状态共用一个字段】天线口数是**配置事实**，不是连接状态：
        /// 旧实现断线时这里只写"断线"、在线时才显示"6/8"，现场断线排查时
        /// 看不到"这台设备到底配了几个口"。现在数字常显，状态单独一行（<see cref="StatusText"/>）。
        /// </para>
        /// </summary>
        public string AntennaText
        {
            get { return AntennaEnabledCount + "/" + AntennaTotal; }
        }

        /// <summary>连接状态文字（在线时为空串，不占位；停用优先于断线）。</summary>
        public string StatusText
        {
            get
            {
                if (!_config.Enabled) return Loc.T("停用");
                if (!_isConnected) return Loc.T("断线");
                return "";
            }
        }

        /// <summary>天线口数的完整说明（悬停提示 / 无障碍名用）。</summary>
        public string AntennaToolTip
        {
            get
            {
                if (!_config.Enabled) return Loc.T("停用");
                return Loc.F("{0} / {1} 个天线口启用", AntennaEnabledCount, AntennaTotal);
            }
        }

        /// <summary>
        /// 无障碍名：必须带设备名。
        /// 同一页 6 台设备的数字都是"6/8"，不带设备名的话自动化工具无法唯一定位。
        /// </summary>
        public string AntennaAutomationName
        {
            get { return Name + " · " + AntennaToolTip; }
        }

        public string StatusTag
        {
            get { return _isConnected ? "Ok" : "Ng"; }
        }

        public void RefreshConnection()
        {
            var client = _host.FindReaderClient(_config.Id);
            bool connected = _config.Enabled && client != null && client.IsConnected;
            if (connected != _isConnected)
            {
                IsConnected = connected;
                RaiseAll(nameof(AntennaText), nameof(StatusTag),
                         nameof(StatusText), nameof(AntennaToolTip), nameof(AntennaAutomationName));
            }
        }
    }

    /// <summary>
    /// 最近读取流水的一行（一次「载体 → 工位」的通过事件）。
    /// </summary>
    public class FlowRowViewModel : ViewModelBase
    {
        private string _resultText = "…";
        private bool _isLast;

        public FlowRowViewModel(ReadRecord record)
        {
            RecordId = record.Id;
            TimeText = record.ReadAt.ToString("HH:mm:ss");
            CarrierId = record.CarrierId;
            CarrierText = "X" + record.CarrierId;
            StationId = record.StationId;
            StationName = record.StationName;
            UpdateResult(record);
        }

        public long RecordId { get; private set; }

        public string TimeText { get; private set; }

        public string CarrierId { get; private set; }

        public string CarrierText { get; private set; }

        public string StationId { get; private set; }

        public string StationName { get; private set; }

        public string StationText
        {
            get
            {
                return string.IsNullOrWhiteSpace(StationName)
                    ? StationId
                    : StationId + " " + StationName;
            }
        }

        /// <summary>结果文本（REC / ERR / … 待定）。</summary>
        public string ResultText
        {
            get { return _resultText; }
            private set
            {
                if (Set(ref _resultText, value))
                    Raise(nameof(ResultTag));
            }
        }

        /// <summary>结果胶囊语义档（Ok / Ng / Plain）。</summary>
        public string ResultTag
        {
            get
            {
                if (string.Equals(_resultText, "REC", StringComparison.OrdinalIgnoreCase)) return "Ok";
                if (string.Equals(_resultText, "ERR", StringComparison.OrdinalIgnoreCase)) return "Ng";
                if (string.Equals(_resultText, "失败", StringComparison.Ordinal)) return "Ng";
                return "Plain";
            }
        }

        /// <summary>是否 ERR（整行淡红）。</summary>
        public bool IsError
        {
            get { return string.Equals(_resultText, "ERR", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>是否为列表最后一行（设计稿 .fl:last-child 没有下边框）。</summary>
        public bool IsLast
        {
            get { return _isLast; }
            set { Set(ref _isLast, value); }
        }

        /// <summary>更新判定结果。</summary>
        public void UpdateResult(ReadRecord record)
        {
            if (record.MesResult == MesResult.Rec)
            {
                ResultText = "REC";
            }
            else if (record.MesResult == MesResult.Err)
            {
                ResultText = "ERR";
            }
            else if (record.Status == ReadStatus.Failed)
            {
                ResultText = Loc.T("失败");
            }
            else if (record.Status == ReadStatus.Sent || record.Status == ReadStatus.Pending)
            {
                ResultText = record.ResendCount > 0 ? Loc.T("重发中") : Loc.T("待确认");
            }

            Raise(nameof(IsError));
        }
    }
}
