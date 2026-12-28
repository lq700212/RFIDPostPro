using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Threading;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 天线感应灯墙（现场测试页）。
    ///
    /// <para>
    /// 【为什么做这一页】现场读写器没有指示灯，读码读不到时无法判断"天线到底有没有感应到标签"。
    /// 本页把生产轮询里真实发生的两件事直接画出来：
    /// ① <see cref="AppHost.TagObserved"/> —— 某个天线口读到了标签（灯亮，保持几秒）；
    /// ② <see cref="AppHost.AntennaPolled"/> —— 某个天线口本轮轮询是否成功（空读=灰、失败=红）。
    /// </para>
    ///
    /// <para>
    /// 【为什么不从抓包报文里解析】抓包（<c>AppHost.Trace</c>）只有打开抓包开关才有订阅者，
    /// 而且每 200ms 一轮 × 6 台 × 8 口峰值约 240 帧/秒，开着抓包本身就有额外开销。
    /// 灯墙直接订阅轮询层已有的语义事件（不依赖抓包开关、没有订阅者时零开销），
    /// 同时也能覆盖"读到标签但被业务管道过滤/去重丢弃"的情况——
    /// 因为 <c>TagObserved</c> 在进入 <see cref="TagPipeline"/> 之前就发出，
    /// 灯亮只代表物理层感应到了标签。
    /// </para>
    ///
    /// <para>
    /// 【线程与节流】事件在轮询后台线程触发，这里只入 <see cref="ConcurrentQueue{T}"/>（无锁）；
    /// UI 定时器每 200ms 批量取出并刷新 48 个灯格，绝不在后台线程碰 ObservableCollection。
    /// 离开页面即退订 + 停表，不占后台资源；灯格状态保留到下次进入（过期灯自动熄灭）。
    /// </para>
    ///
    /// <para>
    /// 【权限】只读观测页，不写配置、不另开连接、不影响采集，所有角色（含未登录）都可用。
    /// </para>
    /// </summary>
    public class AntennaSenseViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        private const int MaxRecentRows = 100;
        private const int MaxAllRecentRows = 200;
        private const int MergeWindowMs = 1200;     // 同一设备/天线/标签在这段时间内连续读到合并成一条
        private const int TickMs = 200;             // 灯格刷新粒度（灯灭的视觉延迟 ≤ 200ms）
        private const int MaxDrainPerTick = 2000;   // 单次最多消费的事件数（防峰值饿死 UI）
        private const int OnlineRefreshMs = 700;    // 设备在线状态刷新间隔

        private readonly ConcurrentQueue<TagObservedEventArgs> _tagQueue =
            new ConcurrentQueue<TagObservedEventArgs>();
        private readonly ConcurrentQueue<AntennaPolledEventArgs> _pollQueue =
            new ConcurrentQueue<AntennaPolledEventArgs>();

        private readonly DispatcherTimer _timer;
        private readonly List<ReaderSenseGroupViewModel> _allGroups = new List<ReaderSenseGroupViewModel>();
        private readonly List<SenseHitRowViewModel> _allRecentHits = new List<SenseHitRowViewModel>();
        private readonly Dictionary<string, SenseHitRowViewModel> _recentByKey =
            new Dictionary<string, SenseHitRowViewModel>(StringComparer.Ordinal);

        private bool _active;
        private bool _subscribed;
        private bool _built;
        private int _configRevisionAtBuild;
        private bool _forceOnline = true;
        private bool _collectingCached;
        private DateTime _lastOnlineRefresh = DateTime.MinValue;

        private AppSettings _settingsRef;
        private CarrierParser _carrierParser;

        private LocalizedOption _selectedDeviceFilter;
        private LocalizedOption _selectedHoldOption;

        public ObservableCollection<ReaderSenseGroupViewModel> Groups { get; private set; }
        public ObservableCollection<SenseHitRowViewModel> RecentHits { get; private set; }
        public ObservableCollection<LocalizedOption> DeviceOptions { get; private set; }
        public ObservableCollection<LocalizedOption> HoldOptions { get; private set; }

        public RelayCommand ClearCommand { get; private set; }
        public RelayCommand StartCollectingCommand { get; private set; }

        public AntennaSenseViewModel(AppHost host, MainViewModel main)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            _host = host;
            _main = main;
            _collectingCached = host.IsRunning;

            Groups = new ObservableCollection<ReaderSenseGroupViewModel>();
            RecentHits = new ObservableCollection<SenseHitRowViewModel>();
            DeviceOptions = new ObservableCollection<LocalizedOption>();
            HoldOptions = new ObservableCollection<LocalizedOption>
            {
                new LocalizedOption("1", "1 秒"),
                new LocalizedOption("2", "2 秒"),
                new LocalizedOption("3", "3 秒"),
                new LocalizedOption("5", "5 秒"),
                new LocalizedOption("10", "10 秒")
            };
            _selectedHoldOption = HoldOptions[2];   // 默认保持 3 秒：现场拿标签晃一下足够看见，也不会一直亮着

            ClearCommand = new RelayCommand(Clear);
            StartCollectingCommand = new RelayCommand(StartCollecting);

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(TickMs);
            _timer.Tick += (s, e) => OnTick();
        }

        // ==================== 导航生命周期 ====================

        /// <summary>进入本页：按当前配置建设备灯墙、订阅轮询事件、启动 UI 定时器。</summary>
        public void OnNavigatedTo()
        {
            if (NeedsRebuild()) RebuildGroups(true);

            Subscribe();
            _active = true;
            _forceOnline = true;
            _lastOnlineRefresh = DateTime.MinValue;

            RefreshNow();
            if (!_timer.IsEnabled) _timer.Start();
        }

        /// <summary>离开本页：退订事件并停表（灯格数据保留，回来后仍能看到上次状态）。</summary>
        public void OnNavigatedFrom()
        {
            _active = false;
            _timer.Stop();
            Unsubscribe();

            // 丢掉退订前残留的队列项，避免下次进来先闪一下旧事件
            while (_tagQueue.TryDequeue(out _)) { }
            while (_pollQueue.TryDequeue(out _)) { }
        }

        private void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;
            _host.TagObserved += OnHostTagObserved;
            _host.AntennaPolled += OnHostAntennaPolled;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            _host.TagObserved -= OnHostTagObserved;
            _host.AntennaPolled -= OnHostAntennaPolled;
        }

        // ==================== 绑定属性 ====================

        /// <summary>设备筛选（"全部设备" / 某台设备）。</summary>
        public LocalizedOption SelectedDeviceFilter
        {
            get { return _selectedDeviceFilter; }
            set
            {
                if (value == null) return;
                if (!Set(ref _selectedDeviceFilter, value)) return;
                ApplyFilter();
            }
        }

        /// <summary>感应灯保持时长。</summary>
        public LocalizedOption SelectedHoldOption
        {
            get { return _selectedHoldOption; }
            set
            {
                if (value == null || !Set(ref _selectedHoldOption, value)) return;
                RefreshNow();
            }
        }

        /// <summary>当前保持时长（毫秒）。</summary>
        public int HoldMs
        {
            get
            {
                int seconds;
                if (_selectedHoldOption != null
                    && int.TryParse(_selectedHoldOption.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds)
                    && seconds > 0)
                {
                    return seconds * 1000;
                }
                return 3000;
            }
        }

        /// <summary>设备卡排列列数：只看一台设备时占满整宽（灯格更大），多台时两列。</summary>
        public int GroupColumns
        {
            get { return Groups.Count == 1 ? 1 : 2; }
        }

        public bool HasGroups { get { return Groups.Count > 0; } }
        public bool HasNoGroups { get { return Groups.Count == 0; } }

        public bool HasRecentHits { get { return RecentHits.Count > 0; } }
        public bool IsRecentEmpty { get { return RecentHits.Count == 0; } }

        /// <summary>采集是否在运行（灯墙只在采集运行时才有轮询数据）。</summary>
        public bool IsCollecting { get { return _host.IsRunning; } }

        /// <summary>采集停止时显示提示横幅。</summary>
        public bool ShowCollectingWarning { get { return !_host.IsRunning; } }

        public string LitSummaryText
        {
            get { return Loc.F("亮灯 {0} / 启用 {1} 口", _litCount, _enabledLampCount); }
        }

        /// <summary>其中「其他（非载体）」亮灯口数（橙色提示；为 0 时不显示）。</summary>
        public string NonCarrierSummaryText
        {
            get { return Loc.F("其他（非载体）{0} 口", _nonCarrierLitCount); }
        }

        public bool HasNonCarrierLit { get { return _nonCarrierLitCount > 0; } }

        public string OnlineSummaryText
        {
            get { return Loc.F("在线设备 {0} / {1} 台", _onlineDeviceCount, _enabledDeviceTotal); }
        }

        public string HitSummaryText
        {
            get
            {
                long hits = 0;
                for (int i = 0; i < Groups.Count; i++)
                {
                    for (int k = 0; k < Groups[i].Lamps.Count; k++)
                        hits += Groups[i].Lamps[k].HitCount;
                }
                return Loc.F("累计感应 {0} 次", hits);
            }
        }

        private int _litCount;
        private int _nonCarrierLitCount;
        private int _enabledLampCount;
        private int _onlineDeviceCount;
        private int _enabledDeviceTotal;

        // ==================== 语言切换 ====================

        /// <summary>语言切换时刷新下拉项（LocalizedOption.Display 是计算属性，需逐个通知）。</summary>
        public void RefreshLanguage()
        {
            LocalizedOptions.RefreshAll(DeviceOptions);
            LocalizedOptions.RefreshAll(HoldOptions);
            for (int i = 0; i < _allGroups.Count; i++) _allGroups[i].RefreshLanguage();
            for (int i = 0; i < _allRecentHits.Count; i++) _allRecentHits[i].RefreshLanguage();
            RaiseAll(nameof(SelectedDeviceFilter), nameof(SelectedHoldOption),
                     nameof(LitSummaryText), nameof(NonCarrierSummaryText), nameof(HasNonCarrierLit),
                     nameof(OnlineSummaryText), nameof(HitSummaryText));
            if (_active) RefreshNow();
        }

        // ==================== 命令 ====================

        private void StartCollecting()
        {
            if (_host.IsRunning) return;
            if (_main == null || _main.ToggleCollectingCommand == null) return;
            if (_main.ToggleCollectingCommand.CanExecute(null))
                _main.ToggleCollectingCommand.Execute(null);
            RefreshNow();
        }

        /// <summary>清空本次感应记录与灯格（开始新一轮现场测试）。</summary>
        private void Clear()
        {
            while (_tagQueue.TryDequeue(out _)) { }
            while (_pollQueue.TryDequeue(out _)) { }

            _recentByKey.Clear();
            _allRecentHits.Clear();
            RecentHits.Clear();

            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                for (int k = 0; k < g.Lamps.Count; k++)
                    g.Lamps[k].Reset();
            }

            RaiseAll(nameof(IsRecentEmpty), nameof(HasRecentHits));
            RefreshNow();
        }

        // ==================== 事件入口（后台线程） ====================

        private void OnHostTagObserved(object sender, TagObservedEventArgs e)
        {
            if (e != null) _tagQueue.Enqueue(e);
        }

        private void OnHostAntennaPolled(object sender, AntennaPolledEventArgs e)
        {
            if (e != null) _pollQueue.Enqueue(e);
        }

        // ==================== UI 定时器刷新 ====================

        private void OnTick()
        {
            if (!_active) return;

            // 热更配置（导入项目档案 / 重置配置换新对象）或原地保存配置（映射 / 设备 / 通用配置
            // 保存只改字段、引用不变，靠修订号发现）后重建灯墙并尽量保留已读状态
            if (NeedsRebuild()) RebuildGroups(true);

            RefreshNow();
        }

        /// <summary>
        /// 是否需要按当前配置重建灯墙：整份配置对象被替换，或原地保存过配置（修订号递增）。
        /// 只比对象引用会漏掉映射表保存这类原地修改，灯格会一直停在旧工位号/读点名/启用状态。
        /// </summary>
        private bool NeedsRebuild()
        {
            if (!_built) return true;
            AppSettings current = _host.Settings;
            if (current == null) return false;
            return !ReferenceEquals(current, _settingsRef)
                || _configRevisionAtBuild != _host.ConfigRevision;
        }

        private void RefreshNow()
        {
            DateTime now = DateTime.Now;

            bool running = _host.IsRunning;
            if (running != _collectingCached)
            {
                _collectingCached = running;
                RaiseAll(nameof(IsCollecting), nameof(ShowCollectingWarning));
            }

            if (_forceOnline || (now - _lastOnlineRefresh).TotalMilliseconds >= OnlineRefreshMs)
            {
                RefreshOnlineFlags();
                _lastOnlineRefresh = now;
                _forceOnline = false;
            }

            DrainQueues(now);
            RefreshLamps(now, running);
            RefreshSummaries();
        }

        private void RefreshOnlineFlags()
        {
            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                IReaderClient client = _host.FindReaderClient(g.ReaderId);
                g.SetOnline(client != null && client.IsConnected);
            }
        }

        private void DrainQueues(DateTime now)
        {
            int n = 0;

            AntennaPolledEventArgs pe;
            while (n < MaxDrainPerTick && _pollQueue.TryDequeue(out pe))
            {
                n++;
                HandlePolled(pe);
            }

            TagObservedEventArgs te;
            while (n < MaxDrainPerTick && _tagQueue.TryDequeue(out te))
            {
                n++;
                HandleObserved(te, now);
            }
        }

        private void HandlePolled(AntennaPolledEventArgs e)
        {
            ReaderSenseGroupViewModel group;
            SenseLampViewModel lamp;
            if (!TryFindLamp(e.ReaderId, e.Antenna, out group, out lamp)) return;

            DateTime t = e.Time == DateTime.MinValue ? DateTime.Now : e.Time;
            lamp.ApplyPoll(t, e.Ok, e.Error);
        }

        private void HandleObserved(TagObservedEventArgs e, DateTime now)
        {
            ReaderSenseGroupViewModel group;
            SenseLampViewModel lamp;
            if (!TryFindLamp(e.ReaderId, e.Antenna, out group, out lamp)) return;

            DateTime t = e.Time == DateTime.MinValue ? now : e.Time;
            string epc = e.Epc ?? "";

            // 载体号解析：成功且非空 = 有效载体（显示 X0028）；解析不了/超限 = 其他（非载体），
            // 仍保留原始 EPC 短写用于提示，绝不吞掉"感应到了"这个事实。
            // 判定与业务管道 TagPipeline 同一入口 CarrierParser.TryParse，避免灯墙与落库口径不一致。
            bool isCarrier = false;
            string carrierText = "";
            if (_carrierParser != null && epc.Length > 0)
            {
                string carrierId;
                string reject;
                if (_carrierParser.TryParse(epc, out carrierId, out reject)
                    && !string.IsNullOrEmpty(carrierId))
                {
                    carrierText = "X" + carrierId;
                    isCarrier = true;
                }
            }
            if (string.IsNullOrEmpty(carrierText)) carrierText = ShortEpc(epc);

            lamp.ApplyObserved(t, epc, carrierText, isCarrier, e.RssiDbm);
            AddOrMergeHit(group, lamp, e, epc, carrierText, isCarrier, t);
        }

        private bool TryFindLamp(string readerId, int antenna,
            out ReaderSenseGroupViewModel group, out SenseLampViewModel lamp)
        {
            group = null;
            lamp = null;
            if (string.IsNullOrEmpty(readerId) || antenna < 0) return false;

            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                if (!string.Equals(g.ReaderId, readerId, StringComparison.Ordinal)) continue;

                for (int k = 0; k < g.Lamps.Count; k++)
                {
                    if (g.Lamps[k].Antenna == antenna)
                    {
                        group = g;
                        lamp = g.Lamps[k];
                        return true;
                    }
                }
                return false;
            }
            return false;
        }

        private void AddOrMergeHit(ReaderSenseGroupViewModel group, SenseLampViewModel lamp,
            TagObservedEventArgs e, string epc, string carrierText, bool isCarrier, DateTime time)
        {
            string key = (e.ReaderId ?? "") + "|" + e.Antenna + "|" + epc;
            SenseHitRowViewModel row;

            // 同一张标签持续放在天线上会每秒触发多次：在合并窗口内只更新同一条并累计次数，
            // 否则最近感应列表会被同一张盘子的重复事件瞬间刷满。
            if (_recentByKey.TryGetValue(key, out row))
            {
                double elapsed = (time - row.LastEventAt).TotalMilliseconds;
                if (elapsed >= 0 && elapsed <= MergeWindowMs)
                {
                    row.Merge(time, e.RssiDbm);
                    return;
                }
            }

            row = new SenseHitRowViewModel(group.ReaderId, group.Name, e.Antenna, lamp.StationId,
                epc, carrierText, isCarrier, e.RssiDbm, time, key);
            _recentByKey[key] = row;
            _allRecentHits.Insert(0, row);

            while (_allRecentHits.Count > MaxAllRecentRows)
            {
                SenseHitRowViewModel old = _allRecentHits[_allRecentHits.Count - 1];
                _allRecentHits.RemoveAt(_allRecentHits.Count - 1);

                SenseHitRowViewModel mapped;
                if (_recentByKey.TryGetValue(old.Key, out mapped) && ReferenceEquals(mapped, old))
                    _recentByKey.Remove(old.Key);
                if (RecentHits.Remove(old))
                    RaiseAll(nameof(IsRecentEmpty), nameof(HasRecentHits));
            }

            if (MatchesFilter(row))
            {
                RecentHits.Insert(0, row);
                while (RecentHits.Count > MaxRecentRows)
                    RecentHits.RemoveAt(RecentHits.Count - 1);
                RaiseAll(nameof(IsRecentEmpty), nameof(HasRecentHits));
            }
        }

        private bool MatchesFilter(SenseHitRowViewModel row)
        {
            if (row == null) return false;
            string key = _selectedDeviceFilter == null ? "" : _selectedDeviceFilter.Key;
            return key.Length == 0 || string.Equals(row.ReaderId, key, StringComparison.Ordinal);
        }

        private static string ShortEpc(string epc)
        {
            if (string.IsNullOrEmpty(epc)) return "";
            if (epc.Length <= 12) return epc;
            return epc.Substring(0, 6) + "…" + epc.Substring(epc.Length - 6);
        }

        private void RefreshLamps(DateTime now, bool collecting)
        {
            int holdMs = HoldMs;
            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                g.Refresh(now, holdMs, collecting);
            }
        }

        private void RefreshSummaries()
        {
            int lit = 0, nonCarrierLit = 0, enabled = 0;
            int onlineDevices = 0, enabledDevices = 0;

            // 统计口径跟随当前筛选（只看"设备一"时，亮灯/启用/在线都只算设备一）
            for (int i = 0; i < Groups.Count; i++)
            {
                ReaderSenseGroupViewModel g = Groups[i];
                if (g.ReaderEnabled)
                {
                    enabledDevices++;
                    if (g.IsOnline) onlineDevices++;
                }
                for (int k = 0; k < g.Lamps.Count; k++)
                {
                    SenseLampViewModel l = g.Lamps[k];
                    if (l.Enabled) enabled++;
                    if (l.IsLit)
                    {
                        lit++;
                        if (!l.LastIsCarrier) nonCarrierLit++;
                    }
                }
            }

            _litCount = lit;
            _nonCarrierLitCount = nonCarrierLit;
            _enabledLampCount = enabled;
            _onlineDeviceCount = onlineDevices;
            _enabledDeviceTotal = enabledDevices;

            RaiseAll(nameof(LitSummaryText), nameof(NonCarrierSummaryText), nameof(HasNonCarrierLit),
                     nameof(OnlineSummaryText), nameof(HitSummaryText));
        }

        // ==================== 配置 → 灯格 ====================

        private void RebuildGroups(bool preserveState)
        {
            _built = true;
            _settingsRef = _host.Settings;
            _configRevisionAtBuild = _host.ConfigRevision;
            _carrierParser = _settingsRef != null && _settingsRef.Business != null
                ? new CarrierParser(_settingsRef.Business)
                : null;

            Dictionary<string, LampSnapshot> snapshots = preserveState ? CaptureSnapshots() : null;
            string prevFilterKey = _selectedDeviceFilter == null ? "" : _selectedDeviceFilter.Key;

            _allGroups.Clear();
            DeviceOptions.Clear();
            DeviceOptions.Add(new LocalizedOption("", "全部设备"));

            List<ReaderConfig> devices = _settingsRef != null && _settingsRef.Reader != null
                ? _settingsRef.Reader.Devices
                : null;

            bool passiveMode = _settingsRef != null && _settingsRef.Reader != null
                && _settingsRef.Reader.InventoryModeValue == InventoryMode.Passive;

            if (devices != null)
            {
                for (int d = 0; d < devices.Count; d++)
                {
                    ReaderConfig cfg = devices[d];
                    if (cfg == null) continue;

                    ReaderSenseGroupViewModel group = new ReaderSenseGroupViewModel(cfg, passiveMode);
                    int antennaCount = cfg.EffectiveAntennaCount;

                    for (int a = 0; a < antennaCount; a++)
                    {
                        AntennaMapping mapping = cfg.FindAntenna(a);
                        bool enabled = cfg.ShouldPollAntenna(a);

                        // 未参与轮询的原因（界面 Burn 在 tooltip / 徽标上，便于现场直接看出是配置问题）
                        string disabledKind = "";
                        if (mapping == null || !mapping.IsMapped) disabledKind = "Unmapped";
                        else if (!mapping.Enabled) disabledKind = "PointDisabled";
                        else if ((cfg.AntennaMask & (1u << a)) == 0) disabledKind = "MaskOff";
                        else if (!enabled) disabledKind = "Other";

                        SenseLampViewModel lamp = new SenseLampViewModel(cfg, a, mapping, enabled, disabledKind, passiveMode);

                        LampSnapshot snap;
                        if (snapshots != null
                            && snapshots.TryGetValue((cfg.Id ?? "") + "|" + a, out snap))
                        {
                            lamp.Restore(snap);
                        }

                        group.Lamps.Add(lamp);
                    }

                    group.RecalculateEnabledCount();
                    _allGroups.Add(group);
                    DeviceOptions.Add(new LocalizedOption(cfg.Id ?? "", cfg.Name ?? cfg.Id ?? ""));
                }
            }

            LocalizedOption pick = DeviceOptions[0];
            for (int i = 0; i < DeviceOptions.Count; i++)
            {
                if (string.Equals(DeviceOptions[i].Key, prevFilterKey, StringComparison.Ordinal))
                {
                    pick = DeviceOptions[i];
                    break;
                }
            }
            _selectedDeviceFilter = pick;
            Raise(nameof(SelectedDeviceFilter));

            ApplyFilter();
            RaiseAll(nameof(HasNoGroups), nameof(HasGroups), nameof(GroupColumns));

            _forceOnline = true;
            _lastOnlineRefresh = DateTime.MinValue;
        }

        private void ApplyFilter()
        {
            string key = _selectedDeviceFilter == null ? "" : _selectedDeviceFilter.Key;

            Groups.Clear();
            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                if (key.Length == 0 || string.Equals(g.ReaderId, key, StringComparison.Ordinal))
                    Groups.Add(g);
            }

            // 最近感应也按筛选重建（历史仍在 _allRecentHits，不丢）
            RecentHits.Clear();
            for (int i = 0; i < _allRecentHits.Count && RecentHits.Count < MaxRecentRows; i++)
            {
                SenseHitRowViewModel row = _allRecentHits[i];
                if (key.Length == 0 || string.Equals(row.ReaderId, key, StringComparison.Ordinal))
                    RecentHits.Add(row);
            }

            RaiseAll(nameof(HasGroups), nameof(HasNoGroups), nameof(GroupColumns),
                     nameof(HasRecentHits), nameof(IsRecentEmpty),
                     nameof(LitSummaryText), nameof(NonCarrierSummaryText), nameof(HasNonCarrierLit),
                     nameof(OnlineSummaryText), nameof(HitSummaryText));
        }

        private Dictionary<string, LampSnapshot> CaptureSnapshots()
        {
            Dictionary<string, LampSnapshot> map = new Dictionary<string, LampSnapshot>(StringComparer.Ordinal);
            for (int i = 0; i < _allGroups.Count; i++)
            {
                ReaderSenseGroupViewModel g = _allGroups[i];
                for (int k = 0; k < g.Lamps.Count; k++)
                {
                    SenseLampViewModel l = g.Lamps[k];
                    map[(g.ReaderId ?? "") + "|" + l.Antenna] = l.Capture();
                }
            }
            return map;
        }
    }

    /// <summary>配置热更重建灯墙时保留的运行态快照（最近读到 / 最近轮询 / 累计次数）。</summary>
    public sealed class LampSnapshot
    {
        public DateTime? LastTagAt;
        public string LastEpc;
        public string LastCarrier;
        public bool LastIsCarrier;
        public int LastRssi;
        public long HitCount;
        public DateTime? LastPollAt;
        public bool LastPollOk;
        public string LastPollError;
    }

    /// <summary>一台读写器的灯墙分组（标题 + 该设备全部天线口）。</summary>
    public sealed class ReaderSenseGroupViewModel : ViewModelBase
    {
        private bool _isOnline;

        public string ReaderId { get; private set; }
        public string Name { get; private set; }
        public string AddressText { get; private set; }
        public string Location { get; private set; }
        public bool ReaderEnabled { get; private set; }
        public ObservableCollection<SenseLampViewModel> Lamps { get; private set; }

        public ReaderSenseGroupViewModel(ReaderConfig cfg, bool passiveMode = false)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));
            ReaderId = cfg.Id ?? "";
            Name = string.IsNullOrWhiteSpace(cfg.Name) ? (cfg.Id ?? "") : cfg.Name;
            AddressText = cfg.AddressText ?? "";
            Location = cfg.Location ?? "";
            ReaderEnabled = cfg.Enabled;
            Lamps = new ObservableCollection<SenseLampViewModel>();
        }

        /// <summary>灯格列数：按本设备口数取最多 8 列（超过 8 口自动折行）。</summary>
        public int LampColumns
        {
            get { return Math.Min(8, Math.Max(1, Lamps.Count)); }
        }

        public bool IsOnline { get { return _isOnline; } }

        public int EnabledLampCount { get; private set; }

        public string EnabledSummaryText
        {
            get { return Loc.F("启用 {0} / {1} 口", EnabledLampCount, Lamps.Count); }
        }

        /// <summary>设备状态胶囊文字：停用 / 离线 / 在线。</summary>
        public string StatusText
        {
            get
            {
                if (!ReaderEnabled) return Loc.T("停用");
                return _isOnline ? Loc.T("在线") : Loc.T("离线");
            }
        }

        /// <summary>设备状态胶囊语气：停用=Plain，在线=Ok，离线=Ng。</summary>
        public string StatusTone
        {
            get
            {
                if (!ReaderEnabled) return "Plain";
                return _isOnline ? "Ok" : "Ng";
            }
        }

        public string HeaderToolTip
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(Name + " · " + AddressText);
                if (!string.IsNullOrWhiteSpace(Location)) sb.AppendLine(Location);
                sb.Append(Loc.F("启用 {0} / {1} 口", EnabledLampCount, Lamps.Count));
                return sb.ToString();
            }
        }

        public void RecalculateEnabledCount()
        {
            int count = 0;
            for (int i = 0; i < Lamps.Count; i++)
                if (Lamps[i].Enabled) count++;
            EnabledLampCount = count;
        }

        public void SetOnline(bool online)
        {
            if (_isOnline == online) return;
            _isOnline = online;
            RaiseAll(nameof(IsOnline), nameof(StatusText), nameof(StatusTone));
        }

        public void Refresh(DateTime now, int holdMs, bool collecting)
        {
            // 在线标记由 RefreshOnlineFlags 统一更新（避免每个灯重复读客户端）
            for (int i = 0; i < Lamps.Count; i++)
                Lamps[i].Refresh(now, holdMs, collecting, _isOnline, ReaderEnabled);
        }

        /// <summary>语言切换：设备名等数据不译，只刷新本地化计算属性（状态/摘要/提示）。</summary>
        public void RefreshLanguage()
        {
            RaiseAll(nameof(StatusText), nameof(StatusTone), nameof(EnabledSummaryText), nameof(HeaderToolTip));
            for (int i = 0; i < Lamps.Count; i++) Lamps[i].RefreshLanguage();
        }
    }

    /// <summary>单个天线口（灯格）。</summary>
    public sealed class SenseLampViewModel : ViewModelBase
    {
        // ---- 配置（会话期不变） ----
        public string ReaderId { get; private set; }
        public string ReaderName { get; private set; }
        public string AddressText { get; private set; }
        public int Antenna { get; private set; }
        public string StationId { get; private set; }
        public string StationName { get; private set; }
        public string PointName { get; private set; }
        public bool Enabled { get; private set; }
        public string DisabledKind { get; private set; }

        /// <summary>被动接收模式：没有轮询命令，未读到标签的启用口按"待感应"显示（不显示"等待轮询"）。</summary>
        private bool _passiveMode;

        // ---- 运行状态 ----
        private DateTime? _lastTagAt;
        private string _lastEpc = "";
        private string _lastCarrier = "";
        private bool _lastIsCarrier;
        private int _lastRssi = TagReply.RssiUnknown;
        private long _hitCount;
        private DateTime? _lastPollAt;
        private bool _lastPollOk = true;
        private string _lastPollError;

        // ---- 界面状态缓存 ----
        private string _state = "Idle";
        private bool _isLit;
        private bool _readerEnabledUi = true;
        private bool _dirty = true;

        public SenseLampViewModel(ReaderConfig cfg, int antenna, AntennaMapping mapping,
            bool enabled, string disabledKind, bool passiveMode = false)
        {
            ReaderId = cfg.Id ?? "";
            ReaderName = string.IsNullOrWhiteSpace(cfg.Name) ? (cfg.Id ?? "") : cfg.Name;
            AddressText = cfg.AddressText ?? "";
            Antenna = antenna;
            Enabled = enabled;
            DisabledKind = disabledKind ?? "";
            _passiveMode = passiveMode;
            StationId = mapping == null ? "" : (mapping.StationId ?? "").Trim();
            StationName = mapping == null ? "" : (mapping.StationName ?? "").Trim();

            // 灯格小字优先显示读点名（进站（缓存）），没有就退工位名称
            string point = mapping == null ? "" : (mapping.PointName ?? "").Trim();
            PointName = point.Length > 0 ? point : StationName;
        }

        // ==================== 灯格显示属性 ====================

        /// <summary>
        /// 状态枚举：Lit（有效载体亮灯）/ NonCarrier（其他非载体亮灯）/ Polled / Fault / Idle / Offline / Disabled
        /// （XAML DataTrigger 比较用，永不用中文）。
        /// </summary>
        public string State { get { return _state; } }

        /// <summary>当前是否在"感应亮灯"保持窗口内。</summary>
        public bool IsLit { get { return _isLit; } }

        /// <summary>最近一次感应到的是否有效载体（由 CarrierParser 判定，与业务管道落库口径一致）。</summary>
        public bool LastIsCarrier { get { return _lastIsCarrier; } }

        public string AntennaLabel { get { return Loc.F("天线 {0}", Antenna); } }

        public string StationIdText
        {
            get { return string.IsNullOrEmpty(StationId) ? "—" : StationId; }
        }

        public string PointText
        {
            get { return string.IsNullOrEmpty(PointName) ? "—" : PointName; }
        }

        /// <summary>状态徽标文字（颜色由 XAML 按 <see cref="State"/> 分支）。</summary>
        public string StateText
        {
            get
            {
                switch (_state)
                {
                    case "Lit": return Loc.T("有效");
                    case "NonCarrier": return Loc.T("非载体");
                    case "Polled": return Loc.T("待感应");
                    case "Fault": return Loc.T("轮询异常");
                    case "Offline": return _readerEnabledUi ? Loc.T("设备离线") : Loc.T("设备停用");
                    case "Disabled": return DisabledShortText();
                    default: return Loc.T("等待轮询");
                }
            }
        }

        private string DisabledShortText()
        {
            switch (DisabledKind)
            {
                case "Unmapped": return Loc.T("未映射");
                case "MaskOff": return Loc.T("未通电");
                case "PointDisabled": return Loc.T("未启用");
                case "Other": return Loc.T("未启用");
                default: return Loc.T("未启用");
            }
        }

        private string DisabledReasonText()
        {
            switch (DisabledKind)
            {
                case "Unmapped": return Loc.T("未映射工位");
                case "MaskOff": return Loc.T("天线口未通电（掩码关闭）");
                case "PointDisabled": return Loc.T("读点未启用");
                default: return Loc.T("未启用");
            }
        }

        /// <summary>
        /// 最近一次感应的标签显示文案：有效载体为「有效 X0028」，其他非载体为「其他（非载体）」；
        /// 从未感应过为空串。原始 EPC 仍保留在 <see cref="TooltipText"/> 与最近感应列表里。
        /// </summary>
        public string CarrierText
        {
            get
            {
                if (!_lastTagAt.HasValue) return "";
                return _lastIsCarrier
                    ? Loc.F("有效 {0}", _lastCarrier ?? "")
                    : Loc.T("其他（非载体）");
            }
        }

        public string RssiText
        {
            get
            {
                if (_lastRssi == TagReply.RssiUnknown) return "";
                return _lastRssi.ToString(CultureInfo.InvariantCulture) + " dBm";
            }
        }

        public string LastSeenText
        {
            get { return _lastTagAt.HasValue ? _lastTagAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : ""; }
        }

        public string HitCountText
        {
            get { return Loc.F("{0} 次", _hitCount); }
        }

        /// <summary>累计感应次数（汇总口径：按当前筛选的灯格累加）。</summary>
        public long HitCount { get { return _hitCount; } }

        /// <summary>
        /// 灯格底部一行：感应到（或曾感应到）显示「有效 X0028」/「其他（非载体）」；
        /// 轮询失败显示失败原因；其它为空。
        /// </summary>
        public string DetailText
        {
            get
            {
                if (_state == "Fault") return _lastPollError ?? "";
                if (_state == "Lit" || _state == "NonCarrier" || _state == "Polled" || _state == "Idle")
                    return CarrierText;
                return "";
            }
        }

        /// <summary>灯格悬停全文（排障证据；多行）。</summary>
        public string TooltipText
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(ReaderName + " · " + AddressText);
                sb.AppendLine(Loc.F("协议天线号：{0}", Antenna));
                if (!string.IsNullOrEmpty(StationId))
                    sb.AppendLine(Loc.F("工位号：{0}", StationId));
                if (!string.IsNullOrEmpty(PointName))
                    sb.AppendLine(Loc.F("读点名：{0}", PointName));
                if (!string.IsNullOrEmpty(StationName) && !string.Equals(StationName, PointName, StringComparison.Ordinal))
                    sb.AppendLine(Loc.F("工位名称：{0}", StationName));

                if (_lastTagAt.HasValue)
                {
                    string rssi = string.IsNullOrEmpty(RssiText) ? "" : " · " + RssiText;
                    sb.AppendLine(Loc.F("最近感应：{0}", LastSeenText + " · " + CarrierText + rssi));
                    sb.AppendLine(Loc.F("原始 EPC：{0}", _lastEpc ?? ""));
                    if (!_lastIsCarrier)
                        sb.AppendLine(Loc.T("其他（非载体）标签不会生成读取记录，也不会向 MES 上报"));
                    sb.AppendLine(Loc.F("累计感应：{0} 次", _hitCount));
                }
                else
                {
                    sb.AppendLine(Loc.T("还没有感应到标签"));
                }

                if (_lastPollAt.HasValue)
                {
                    string t = _lastPollAt.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    sb.AppendLine(_lastPollOk
                        ? Loc.F("最近轮询：{0} 成功", t)
                        : Loc.F("最近轮询：{0} 失败（{1}）", t, _lastPollError ?? ""));
                }
                else
                {
                    sb.AppendLine(Loc.T("最近轮询：无记录"));
                }

                if (!Enabled) sb.AppendLine(Loc.F("未参与轮询：{0}", DisabledReasonText()));

                sb.Append(Loc.T("灯亮只说明天线感应到标签；是否生成记录/上报还看映射、过滤与上报闸门"));
                return sb.ToString();
            }
        }

        // ==================== 数据入口（UI 线程） ====================

        public void ApplyPoll(DateTime time, bool ok, string error)
        {
            _lastPollAt = time;
            _lastPollOk = ok;
            _lastPollError = ok ? null : (error ?? "");
            _dirty = true;
        }

        public void ApplyObserved(DateTime time, string epc, string carrierText, bool isCarrier, int rssiDbm)
        {
            _lastTagAt = time;
            _lastEpc = epc ?? "";
            _lastCarrier = carrierText ?? "";
            _lastIsCarrier = isCarrier;
            _lastRssi = rssiDbm;
            _hitCount++;
            _dirty = true;
        }

        public void Reset()
        {
            _lastTagAt = null;
            _lastEpc = "";
            _lastCarrier = "";
            _lastIsCarrier = false;
            _lastRssi = TagReply.RssiUnknown;
            _hitCount = 0;
            _lastPollAt = null;
            _lastPollOk = true;
            _lastPollError = null;
            _dirty = true;
        }

        public LampSnapshot Capture()
        {
            LampSnapshot s = new LampSnapshot();
            s.LastTagAt = _lastTagAt;
            s.LastEpc = _lastEpc;
            s.LastCarrier = _lastCarrier;
            s.LastIsCarrier = _lastIsCarrier;
            s.LastRssi = _lastRssi;
            s.HitCount = _hitCount;
            s.LastPollAt = _lastPollAt;
            s.LastPollOk = _lastPollOk;
            s.LastPollError = _lastPollError;
            return s;
        }

        public void Restore(LampSnapshot s)
        {
            if (s == null) return;
            _lastTagAt = s.LastTagAt;
            _lastEpc = s.LastEpc ?? "";
            _lastCarrier = s.LastCarrier ?? "";
            _lastIsCarrier = s.LastIsCarrier;
            _lastRssi = s.LastRssi;
            _hitCount = s.HitCount;
            _lastPollAt = s.LastPollAt;
            _lastPollOk = s.LastPollOk;
            _lastPollError = s.LastPollError;
            _dirty = true;
        }

        // ==================== 定时刷新 ====================

        /// <summary>由灯墙 VM 的 UI 定时器调用：重算亮灭 / 状态，只在变化时发通知。</summary>
        public void Refresh(DateTime now, int holdMs, bool collecting, bool readerOnline, bool readerEnabled)
        {
            bool lit = false;
            if (_lastTagAt.HasValue)
            {
                double ms = (now - _lastTagAt.Value).TotalMilliseconds;
                lit = ms <= holdMs && ms >= -5000;
            }

            string state;
            if (lit)
            {
                // 物理感应到了就亮：即使该口未启用/未映射（如固件轮转读到的）也如实亮灯。
                // 有效载体 = 绿色 Lit；其他（非载体）= 橙色 NonCarrier，避免客户把杂标签误判成本线有货。
                state = _lastIsCarrier ? "Lit" : "NonCarrier";
            }
            else if (!Enabled)
            {
                state = "Disabled";
            }
            else if (!readerEnabled || !readerOnline)
            {
                state = "Offline";
            }
            else if (!collecting)
            {
                state = "Idle";
            }
            else if (_lastPollAt.HasValue && !_lastPollOk)
            {
                state = "Fault";
            }
            else if (_lastPollAt.HasValue)
            {
                state = "Polled";
            }
            else
            {
                // 被动接收模式本来就没有轮询命令：启用口只要在采集中就算"待感应"
                state = _passiveMode ? "Polled" : "Idle";
            }

            bool stateChanged = !string.Equals(state, _state, StringComparison.Ordinal)
                || _readerEnabledUi != readerEnabled;
            bool litChanged = lit != _isLit;

            _state = state;
            _isLit = lit;
            _readerEnabledUi = readerEnabled;

            if (stateChanged)
            {
                RaiseAll(nameof(State), nameof(StateText), nameof(DetailText), nameof(TooltipText));
            }
            if (litChanged)
            {
                Raise(nameof(IsLit));
            }
            if (_dirty)
            {
                _dirty = false;
                RaiseAll(nameof(CarrierText), nameof(RssiText), nameof(LastSeenText),
                         nameof(HitCountText), nameof(DetailText), nameof(TooltipText),
                         nameof(StateText));
            }
        }

        /// <summary>语言切换：重算本地化文案属性（状态/详情/悬停/载体显示）。</summary>
        public void RefreshLanguage()
        {
            RaiseAll(nameof(AntennaLabel), nameof(StateText), nameof(DetailText),
                     nameof(TooltipText), nameof(CarrierText), nameof(HitCountText));
        }
    }

    /// <summary>「最近感应」列表的一行（同一标签连续感应合并为一条并累计次数）。</summary>
    public sealed class SenseHitRowViewModel : ViewModelBase
    {
        public string ReaderId { get; private set; }
        public string ReaderName { get; private set; }
        public int Antenna { get; private set; }
        public string StationId { get; private set; }
        public string Key { get; private set; }

        private DateTime _lastEventAt;
        private string _epc;
        private string _carrier;
        private bool _isCarrier;
        private int _rssi;
        private int _count;

        public SenseHitRowViewModel(string readerId, string readerName, int antenna, string stationId,
            string epc, string carrier, bool isCarrier, int rssi, DateTime time, string key)
        {
            ReaderId = readerId ?? "";
            ReaderName = readerName ?? "";
            Antenna = antenna;
            StationId = stationId ?? "";
            _epc = epc ?? "";
            _carrier = carrier ?? "";
            _isCarrier = isCarrier;
            _rssi = rssi;
            _lastEventAt = time;
            _count = 1;
            Key = key ?? "";
        }

        public DateTime LastEventAt { get { return _lastEventAt; } }

        /// <summary>是否为有效载体（false = 其他非载体标签，列表用警告色显示并附说明）。</summary>
        public bool IsCarrier { get { return _isCarrier; } }

        public string TimeText
        {
            get { return _lastEventAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture); }
        }

        public string AntennaText { get { return Loc.F("天线 {0}", Antenna); } }

        public string StationText
        {
            get { return string.IsNullOrEmpty(StationId) ? "—" : StationId; }
        }

        /// <summary>列表显示文案：有效载体「有效 X0028」，其他「其他（非载体）」。</summary>
        public string CarrierText
        {
            get
            {
                return _isCarrier
                    ? Loc.F("有效 {0}", _carrier ?? "")
                    : Loc.T("其他（非载体）");
            }
        }

        public string RssiText
        {
            get
            {
                if (_rssi == TagReply.RssiUnknown) return "";
                return _rssi.ToString(CultureInfo.InvariantCulture) + " dBm";
            }
        }

        public string CountText
        {
            get { return _count > 1 ? "×" + _count.ToString(CultureInfo.InvariantCulture) : ""; }
        }

        public string EpcText
        {
            get { return "EPC " + (_epc ?? ""); }
        }

        public string ToolTipText
        {
            get
            {
                string text = ReaderName + " · " + Loc.F("天线 {0}", Antenna) + " · "
                    + (string.IsNullOrEmpty(StationId) ? "—" : StationId) + "\n"
                    + Loc.F("标签：{0}", CarrierText) + "\n"
                    + Loc.F("原始 EPC：{0}", _epc ?? "") + "\n"
                    + Loc.F("统计次数：{0}", _count);
                if (!_isCarrier)
                    text += "\n" + Loc.T("其他（非载体）标签不会生成读取记录，也不会向 MES 上报");
                return text;
            }
        }

        public void Merge(DateTime time, int rssi)
        {
            _lastEventAt = time;
            _rssi = rssi;
            _count++;
            RaiseAll(nameof(TimeText), nameof(RssiText), nameof(CountText), nameof(ToolTipText));
        }

        /// <summary>语言切换：重算列表里的本地化计算属性。</summary>
        public void RefreshLanguage()
        {
            RaiseAll(nameof(AntennaText), nameof(CarrierText), nameof(ToolTipText));
        }
    }
}
