using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using Kaleidoscope.Security;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Business;
using RFIDPostPro.Infrastructure.Storage;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 主窗 VM：页面导航 + 顶栏状态 + 页脚指标 + 全局事件汇聚。
    ///
    /// <para>
    /// 【职责边界】<br/>
    /// 本类<b>不做业务</b>，只做三件事：<br/>
    /// ① 页面切换（8 个页面的可见性由它控制）；<br/>
    /// ② 顶栏/页脚的状态汇总（采集中/异常设备/队列/运行时长）；<br/>
    /// ③ 把 AppHost 的后台事件转发给各子页 VM（各子页自己订自己的数据）。
    /// </para>
    ///
    /// <para>
    /// 【页面只实例化当前页】<br/>
    /// MainWindow 用 ContentControl + DataTemplate 切换，旧页会释放；
    /// 日志已不是独立页面——首屏右下常驻实时日志，历史数据查询只保留
    /// 顶栏"数据查询"一个入口（原"最近读取"卡片的"查询全部"链接已删）。
    /// </para>
    ///
    /// <para>
    /// 【顶栏状态的计算口径】<br/>
    /// "采集中"看 <see cref="AppHost.IsRunning"/>；
    /// "异常设备"= 已配置但当前未连接的设备数（>0 才显示胶囊）。
    /// 注意：未启用的设备不算异常（配置里明确关掉的，不该报错）。
    /// </para>
    /// </summary>
    public class MainViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly DateTime _startedAt = DateTime.Now;

        /// <summary>登录会话固定有效期（10 分钟，与 HJVision AppState.SessionMinutes 同口径；非滑动窗口）。</summary>
        private static readonly TimeSpan LoginSessionTimeout = TimeSpan.FromMinutes(10);

        // ---------- 顶栏状态 ----------
        private string _appTitle = Loc.T("RFID 数据采集");
        private string _lineNameText = "";
        private string _companyName = Loc.T("华际光电");
        private string _collectingText = Loc.T("已停止");
        private string _collectingTone = "Plain";
        private string _collectingToolTip = Loc.T("采集已停止");
        private int _abnormalDeviceCount;
        private string _abnormalDeviceText;
        private string _mesStateText = Loc.T("MES 未连接");
        private string _mesStateTone = "Ng";
        private string _mesStateToolTip = "";
        private UserAccount _currentUser;
        /// <summary>登录会话起点（UTC）。仅登录/切换账号成功时重置，固定 10 分钟过期（非滑动窗口）。</summary>
        private DateTime _loginAtUtc;

        // ---------- 授权门禁（顶栏胶囊 + 巡检 + 激活后恢复采集） ----------
        /// <summary>授权状态定期重算间隔（库口径：巡检每小时 Refresh 一次，禁止每秒调）。</summary>
        private static readonly TimeSpan LicenseRefreshInterval = TimeSpan.FromHours(1);
        /// <summary>采集是否因授权门禁被拦停（区分用户主动暂停：激活成功后只恢复这一种）。</summary>
        private bool _licenseBlocked;
        private bool _hasLicenseNotice;
        private string _licenseNoticeText = "";
        private string _licenseNoticeTone = "Plain";
        private string _licenseNoticeToolTip = "";
        private DateTime _nextLicenseRefreshAt = DateTime.UtcNow.Add(LicenseRefreshInterval);

        // ---------- 页脚 ----------
        private string _footRunText = "";
        private string _footQueueText = Loc.T("队列 0");
        private string _footVersionText = "v1.0.16";

        // ---------- 子页 VM ----------
        public MainOverviewViewModel Overview { get; private set; }
        public DevicesViewModel Devices { get; private set; }
        public StationsViewModel Stations { get; private set; }
        public RecordsViewModel Records { get; private set; }
        public LogsViewModel Logs { get; private set; }
        public DiagnosticsViewModel Diagnostics { get; private set; }
        public AntennaSenseViewModel Sense { get; private set; }
        public ProtocolViewModel Protocol { get; private set; }
        public SettingsViewModel Settings { get; private set; }

        // ---------- 命令 ----------
        public ICommand ToggleThemeCommand { get; private set; }
        public ICommand ToggleCollectingCommand { get; private set; }
        public ICommand GoMainCommand { get; private set; }
        public ICommand GoDevicesCommand { get; private set; }
        public ICommand GoStationsCommand { get; private set; }
        public ICommand GoRecordsCommand { get; private set; }
        public ICommand GoDiagnosticsCommand { get; private set; }
        public ICommand GoSenseCommand { get; private set; }
        public ICommand GoProtocolCommand { get; private set; }
        public ICommand OpenActivateCommand { get; private set; }
        public ICommand OpenMesCommand { get; private set; }
        public ICommand OpenLogsDataCommand { get; private set; }
        public ICommand OpenAppearanceCommand { get; private set; }
        public ICommand OpenAboutCommand { get; private set; }
        public ICommand ExportProjectCommand { get; private set; }
        public ICommand ImportProjectCommand { get; private set; }
        public ICommand LoginCommand { get; private set; }
        public ICommand ChangePasswordCommand { get; private set; }
        public ICommand OpenUserManagerCommand { get; private set; }
        public ICommand LogoutCommand { get; private set; }

        public MainViewModel(AppHost host)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            _host = host;

            // 子页 VM（顺序无所谓，但 Overview 依赖 Devices 的在线状态，所以先建 Devices）
            Devices = new DevicesViewModel(host, this);
            Overview = new MainOverviewViewModel(host, this);
            Stations = new StationsViewModel(host, this);
            Records = new RecordsViewModel(host, this);
            Logs = new LogsViewModel(host, this);
            Diagnostics = new DiagnosticsViewModel(host, this);
            Sense = new AntennaSenseViewModel(host, this);
            Protocol = new ProtocolViewModel(host, this);
            Settings = new SettingsViewModel(host, this);

            ToggleThemeCommand = new RelayCommand(ToggleTheme);
            ToggleCollectingCommand = new RelayCommand(ToggleCollecting);
            GoMainCommand = new RelayCommand(() => SelectedPage = AppPage.Main);
            GoDevicesCommand = new RelayCommand(() => SelectedPage = AppPage.Devices);
            GoStationsCommand = new RelayCommand(() => SelectedPage = AppPage.Stations);
            GoRecordsCommand = new RelayCommand(() => SelectedPage = AppPage.Records);
            GoDiagnosticsCommand = new RelayCommand(() => SelectedPage = AppPage.Diagnostics);
            GoSenseCommand = new RelayCommand(() => SelectedPage = AppPage.Sense);
            GoProtocolCommand = new RelayCommand(() => SelectedPage = AppPage.Protocol);
            OpenActivateCommand = new RelayCommand(() =>
            {
                // 激活成功统一回调 OnActivated（刷新授权展示 + 被门禁拦停的采集立即恢复）
                DialogService.ShowActivate(OnActivated);
            });
            OpenMesCommand = new RelayCommand(() =>
            {
                Settings.RefreshFromHost();
                DialogService.ShowMes(Settings);
            });
            OpenLogsDataCommand = new RelayCommand(() =>
            {
                Settings.RefreshFromHost();
                DialogService.ShowLogsData(Settings);
            });
            OpenAppearanceCommand = new RelayCommand(() =>
            {
                DialogService.ShowAppearance(Settings);
            });
            OpenAboutCommand = new RelayCommand(() => DialogService.ShowAbout(this));
            ExportProjectCommand = new RelayCommand(ExportProject);
            ImportProjectCommand = new RelayCommand(ImportProject);
            LoginCommand = new RelayCommand(Login);
            ChangePasswordCommand = new RelayCommand(OpenChangePassword);
            OpenUserManagerCommand = new RelayCommand(OpenUserManager);
            LogoutCommand = new RelayCommand(Logout);

            // 标题取配置里的公司名/产线名（按客户交付只改配置）
            if (host.Settings != null && host.Settings.Ui != null)
            {
                string line = host.Settings.Ui.LineName;
                CompanyName = host.Settings.Ui.CompanyName;
                LineNameText = line;
                AppTitle = Loc.T("RFID 数据采集");
            }

            // 订阅全局事件（后台线程 → 封送 UI）
            host.ReaderStateChanged += (s, e) => UiInvoke(RefreshTopBar);
            host.MesStateChanged += (s, e) => UiInvoke(RefreshTopBar);
            host.RecordProduced += (s, r) => UiInvoke(RefreshFoot);
            host.RecordUpdated += (s, r) => UiInvoke(RefreshFoot);

            // 授权门禁事件：Start 被拒 → 标记拦截态并刷新顶栏胶囊；
            // 运行状态变化 → 顶栏重算（成功启动即清掉拦截标记）
            host.RunningChanged += (s, e) => UiInvoke(() =>
            {
                if (_host.IsRunning) _licenseBlocked = false;
                RefreshTopBar();
            });
            host.LicenseBlocked += (s, e) => UiInvoke(() =>
            {
                _licenseBlocked = true;
                RefreshTopBar();
            });

            // 运行时长定时刷新（1 秒一次，够用且不浪费）；
            // 同一拍顺带做授权门禁巡检（每秒只读缓存态，Refresh 低频调）
            System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.Tick += (s, e) => OnSecondTick();
            timer.Start();

            RefreshThemeText();
            ThemeService.Changed += (s, e) => UiInvoke(() =>
            {
                RefreshThemeText();
                RefreshTopBar();
            });
            RefreshTopBar();
            RefreshFoot();
        }

        // ================= 页面导航 =================

        /// <summary>页面枚举（内部用，界面通过 IsXxxSelected 绑定）。</summary>
        private enum AppPage
        {
            Main, Devices, Stations, Records, Diagnostics, Sense, Protocol
        }

        private AppPage _selectedPage = AppPage.Main;

        /// <summary>切换页面（所有 IsXxxSelected 都从它派生）。</summary>
        private AppPage SelectedPage
        {
            get { return _selectedPage; }
            set
            {
                if (_selectedPage == value) return;

                // 页面权限：调试助手开放给 dev 与 admin（现场负责人也要排障）；
                // 工位映射 / 通用配置属于"建线改配置"，仍只给 dev。
                // 菜单项已按权限隐藏，这里再堵住 Ctrl+数字 等任何直接跳转，
                // 避免"藏了入口但还能进"的假权限。
                if (value == AppPage.Diagnostics)
                {
                    if (!CanUseDiagnostics) return;
                }
                else if ((value == AppPage.Stations || value == AppPage.Protocol) && !IsDeveloper)
                {
                    return;
                }

                // 离开页面先退订/停表（天线感应灯墙的后台订阅只在本页打开时存在）
                if (_selectedPage == AppPage.Sense) Sense.OnNavigatedFrom();

                _selectedPage = value;

                // 进调试助手时刷新设备清单：
                // 现场流程常常是"先改 IP，再来检测"，不刷新会拿着旧地址测。
                if (value == AppPage.Diagnostics) Diagnostics.Refresh();
                if (value == AppPage.Sense) Sense.OnNavigatedTo();

                // 属性一起通知：RadioButton 的 IsChecked 是双向绑定，
                // 不通知的话点另一个按钮时上一个按钮不会自动取消选中
                RaiseAll(
                    nameof(IsMainPageSelected), nameof(IsDevicesPageSelected),
                    nameof(IsStationsPageSelected), nameof(IsRecordsPageSelected),
                    nameof(IsDiagnosticsPageSelected), nameof(IsSensePageSelected),
                    nameof(IsProtocolPageSelected),
                    nameof(IsNoNavPageSelected), nameof(CurrentPageContent));
            }
        }

        /// <summary>
        /// 当前页面内容（MainWindow 的 ContentControl 绑定它，靠 DataTemplate 选视图）。
        /// <para>
        /// 【为什么不是八个 View 常驻】早期版本在 MainWindow.xaml 里并排写了 8 个 View
        /// 用 Visibility 切换——8 个页面全部挂在视觉树上，即使不可见也参与布局与
        /// 无障碍树构建。目检时发现同一个"+ 添加"按钮在无障碍树里出现 8 次，
        /// 自动化工具无法唯一定位；而且不可见页面的事件订阅、动画都在空转。
        /// 现在改成 ContentControl + DataTemplate：只实例化当前页，切页时旧页释放。
        /// </para>
        /// </summary>
        public object CurrentPageContent
        {
            get
            {
                switch (_selectedPage)
                {
                    case AppPage.Devices: return Devices;
                    case AppPage.Stations: return Stations;
                    case AppPage.Records: return Records;
                    case AppPage.Diagnostics: return Diagnostics;
                    case AppPage.Sense: return Sense;
                    case AppPage.Protocol: return Protocol;
                    default: return Overview;
                }
            }
        }

        public bool IsMainPageSelected
        {
            get { return _selectedPage == AppPage.Main; }
            set { if (value) SelectedPage = AppPage.Main; }
        }

        public bool IsDevicesPageSelected
        {
            get { return _selectedPage == AppPage.Devices; }
            set { if (value) SelectedPage = AppPage.Devices; }
        }

        public bool IsStationsPageSelected
        {
            get { return _selectedPage == AppPage.Stations; }
            set { if (value) SelectedPage = AppPage.Stations; }
        }

        public bool IsRecordsPageSelected
        {
            get { return _selectedPage == AppPage.Records; }
            set { if (value) SelectedPage = AppPage.Records; }
        }

        public bool IsDiagnosticsPageSelected
        {
            get { return _selectedPage == AppPage.Diagnostics; }
            set { if (value) SelectedPage = AppPage.Diagnostics; }
        }

        /// <summary>
        /// 天线感应灯墙页面（只读观测页，所有角色含未登录都可用；从齿轮菜单进入）。
        /// 现场测试用：不改配置、不另开连接，只把生产轮询的感应/轮询结果画成灯墙。
        /// </summary>
        public bool IsSensePageSelected
        {
            get { return _selectedPage == AppPage.Sense; }
            set { if (value) SelectedPage = AppPage.Sense; }
        }

        /// <summary>通用配置页（仅 dev；从齿轮菜单进入，不在顶栏导航里占位）。</summary>
        public bool IsProtocolPageSelected
        {
            get { return _selectedPage == AppPage.Protocol; }
            set { if (value) SelectedPage = AppPage.Protocol; }
        }

        /// <summary>
        /// 当前页面没有对应的顶栏 tab（工位映射 / 通用配置 / 调试助手）。
        /// <para>
        /// 顶栏的分组里放了一个 Collapsed 的占位 RadioButton 绑它：当进入这些页面时，
        /// 由分组逻辑主动取消旧 tab 的选中，胶囊不会停在旧页面上。
        /// </para>
        /// </summary>
        public bool IsNoNavPageSelected
        {
            get
            {
                return _selectedPage == AppPage.Stations
                    || _selectedPage == AppPage.Protocol
                    || _selectedPage == AppPage.Diagnostics
                    || _selectedPage == AppPage.Sense;
            }
            set { }
        }

        // ================= 顶栏 =================

        /// <summary>
        /// 当前登录账号（未登录为 null）。
        /// <para>
        /// 【为什么不做强制登录】这是产线工控机，采集/上报必须在无人值守时也能跑；
        /// 强制登录会在开机自启时把采集卡在登录框后面。登录只用于账号管理类操作，
        /// 不影响采集主流程。
        /// </para>
        /// </summary>
        public UserAccount CurrentUser { get { return _currentUser; } }

        /// <summary>是否已登录（顶栏人物按钮高亮、账号名显示用）。</summary>
        public bool IsLoggedIn { get { return _currentUser != null; } }

        /// <summary>当前账号是否最高权限（账号中心的"用户管理"入口按它显隐）。</summary>
        public bool IsDeveloper
        {
            get { return _currentUser != null && _currentUser.Role == UserRole.Developer; }
        }

        /// <summary>
        /// 是否可用调试助手（通信体检 / 报文抓包 / MES 手动上报）。
        /// <para>
        /// 口径由 <see cref="UserRolePolicy.CanUseDiagnostics"/> 单点定义：dev 与 admin 都可用——
        /// 现场负责人也要能自己排查「MES 通不通」和「读写器连不连上」，
        /// 每次都等厂商到场不现实。工位映射 / 通用配置 / 项目档案仍只给 dev（建线改配置）。
        /// </para>
        /// </summary>
        public bool CanUseDiagnostics
        {
            get { return UserRolePolicy.CanUseDiagnostics(_currentUser == null ? UserRole.User : _currentUser.Role); }
        }

        /// <summary>顶栏显示的账号名（未登录空串，控件自行折叠）。</summary>
        public string AccountNameText
        {
            get { return _currentUser == null ? "" : (_currentUser.Name ?? "").Trim(); }
        }

        /// <summary>顶栏角色文字（如"最高权限"）。</summary>
        public string AccountRoleText
        {
            get { return _currentUser == null ? "" : Infrastructure.Security.UserAccountStore.RoleText(_currentUser.Role); }
        }

        /// <summary>
        /// 顶栏角色语义色（ChipPresenter.Tone / 图标与账号名的着色依据）。
        /// <para>
        /// 【为什么用 Tone 字符串而不是 Brush】VM 取 <c>ThemeService.GetBrush</c> 拿到的是
        /// 一次性画刷快照，换深浅色不会跟着变（本项目血泪坑）。这里只给语义，
        /// 颜色由 XAML 用 DynamicResource 解析，换肤自动跟随。
        /// </para>
        /// <para>
        /// 分级口径（与账号中心/用户管理的角色胶囊一致）：
        /// 普通账号=Plain（中性灰，最低调）；管理员=Info（蓝，管理身份）；
        /// 最高权限=Warn（橙，高危权限，和"设备断线"的红/绿状态色不混）。
        /// </para>
        /// </summary>
        public string AccountRoleTone
        {
            get
            {
                if (_currentUser == null) return "Plain";
                switch (_currentUser.Role)
                {
                    case UserRole.Developer: return "Warn";
                    case UserRole.Admin: return "Info";
                    default: return "Plain";
                }
            }
        }

        /// <summary>人物按钮的悬停提示：未登录引导登录，已登录显示身份。</summary>
        public string AccountToolTip
        {
            get
            {
                if (_currentUser == null) return Loc.T("登录（账号管理）");
                return Loc.F("账号：{0}（{1}）", AccountNameText, AccountRoleText);
            }
        }

        /// <summary>
        /// 登录 / 切换账号：打开登录框，成功后才替换当前账号。
        /// <para>
        /// 【为什么切换账号不先登出】登录框可以取消；先登出会让"点错了"直接丢登录态。
        /// 这里等新账号验证通过才切换，取消时原账号保持不变。
        /// </para>
        /// </summary>
        private void Login()
        {
            if (_host.Accounts == null)
            {
                DialogService.ShowMessage(Loc.T("账号"), Loc.T("账号仓储未初始化，请重启程序。"));
                return;
            }

            UserAccount user;
            bool? ok = DialogService.ShowLogin(_host.Accounts, _host.LoginHistory, out user);
            if (ok != true || user == null) return;

            string previous = AccountNameText;

            SetCurrentUser(user);

            if (string.IsNullOrEmpty(previous))
                Logs?.AppendNotice(Loc.F("已登录：{0}（{1}）", AccountNameText, AccountRoleText));
            else
                Logs?.AppendNotice(Loc.F("已切换账号：{0} → {1}（{2}）", previous, AccountNameText, AccountRoleText));
        }

        /// <summary>修改当前账号密码（顶栏账号菜单 → 修改密码）。</summary>
        private void OpenChangePassword()
        {
            if (_host.Accounts == null || _currentUser == null) return;
            DialogService.ShowChangePassword(_host.Accounts, _currentUser, _host.LoginHistory);
        }

        /// <summary>用户管理（仅 dev；顶栏账号菜单里的入口）。</summary>
        private void OpenUserManager()
        {
            if (_host.Accounts == null || !IsDeveloper) return;
            DialogService.ShowUserManager(_host.Accounts, _host.LoginHistory);
        }

        /// <summary>退出登录：清登录态并写一条日志（顶栏账号菜单 → 退出登录）。</summary>
        private void Logout()
        {
            if (_currentUser == null) return;

            string name = AccountNameText;
            SetCurrentUser(null);
            Logs?.AppendNotice(Loc.F("已退出登录：{0}", name));
        }

        /// <summary>更新当前登录账号并通知所有相关属性。</summary>
        private void SetCurrentUser(UserAccount user)
        {
            _currentUser = user;
            // 登录/切换账号成功重置会话起点（固定 10 分钟过期）；退出登录清空
            _loginAtUtc = user == null ? default(DateTime) : DateTime.UtcNow;

            // 退出登录 / 切到低权限账号时，若正停在无权限页面，退回总览：
            // 否则页面还开着、权限却没了，等于绕过入口控制。
            // 调试助手按 CanUseDiagnostics 判（dev + admin），工位映射/通用配置仍只认 dev。
            if (_selectedPage == AppPage.Diagnostics && !CanUseDiagnostics)
                SelectedPage = AppPage.Main;
            else if ((_selectedPage == AppPage.Stations || _selectedPage == AppPage.Protocol) && !IsDeveloper)
                SelectedPage = AppPage.Main;

            RaiseAll(nameof(CurrentUser), nameof(IsLoggedIn), nameof(IsDeveloper),
                     nameof(CanUseDiagnostics),
                     nameof(AccountNameText), nameof(AccountRoleText), nameof(AccountRoleTone),
                     nameof(AccountToolTip));
        }

        public string AppTitle
        {
            get { return _appTitle; }
            private set { Set(ref _appTitle, value); }
        }

        /// <summary>顶栏标题右侧的产线名（如 "2# 总装线"）。</summary>
        public string LineNameText
        {
            get { return _lineNameText; }
            private set { Set(ref _lineNameText, value); }
        }

        /// <summary>公司名（关于弹窗）。</summary>
        public string CompanyName
        {
            get { return _companyName; }
            private set { Set(ref _companyName, value); }
        }

        /// <summary>版本号（页脚 / 关于弹窗共用，读程序集版本）。</summary>
        public string VersionText
        {
            get
            {
                try
                {
                    return "v" + System.Reflection.Assembly.GetExecutingAssembly()
                        .GetName().Version.ToString(3);
                }
                catch
                {
                    // 兜底值必须与 csproj <Version> 一致，否则程序集读取异常的路径上会显示旧号
                    return "v1.0.16";
                }
            }
        }

        /// <summary>设备规模摘要（关于弹窗）。</summary>
        public string DeviceSummaryText
        {
            get
            {
                int devices = 0, antennas = 0;
                if (_host.Settings != null && _host.Settings.Reader != null)
                {
                    for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                    {
                        ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                        if (cfg == null || !cfg.Enabled) continue;
                        devices++;
                        antennas += cfg.Antennas == null ? 0 : cfg.Antennas.Count;
                    }
                }
                return Loc.F("{0} 台读写器 · {1} 个天线口", devices, antennas);
            }
        }

        /// <summary>工位摘要（关于弹窗）。</summary>
        public string StationSummaryText
        {
            get
            {
                int count = 0;
                string first = null, last = null;
                if (_host.Settings != null && _host.Settings.Stations != null)
                {
                    for (int i = 0; i < _host.Settings.Stations.Count; i++)
                    {
                        Station st = _host.Settings.Stations[i];
                        if (st == null || !st.Enabled) continue;
                        if (first == null) first = st.StationId;
                        last = st.StationId;
                        count++;
                    }
                }
                if (count == 0) return Loc.T("未配置");
                return Loc.F("{0} 个（{1}~{2}）", count, first, last);
            }
        }

        public string CollectingToolTip
        {
            get { return _collectingToolTip; }
            private set { Set(ref _collectingToolTip, value); }
        }

        public string CollectingText
        {
            get { return _collectingText; }
            private set { Set(ref _collectingText, value); }
        }

        /// <summary>采集胶囊语义色（ChipPresenter.Tone）：运行中=Ok、已暂停=Plain。</summary>
        public string CollectingTone
        {
            get { return _collectingTone; }
            private set { Set(ref _collectingTone, value); }
        }

        /// <summary>是否有异常设备（有才显示顶栏提示胶囊）。</summary>
        public bool HasAbnormalDevice
        {
            get { return _abnormalDeviceCount > 0; }
        }

        public string AbnormalDeviceText
        {
            get { return _abnormalDeviceText; }
            private set { Set(ref _abnormalDeviceText, value); }
        }

        /// <summary>顶栏 MES 状态胶囊文字：MES 已连接 / MES 未连接 / MES 不上报。</summary>
        public string MesStateText
        {
            get { return _mesStateText; }
            private set { Set(ref _mesStateText, value); }
        }

        /// <summary>顶栏 MES 胶囊语义色（ChipPresenter.Tone）：已连接=Ok（绿）、未连接=Ng（红）、不上报=Plain（灰）。</summary>
        public string MesStateTone
        {
            get { return _mesStateTone; }
            private set { Set(ref _mesStateTone, value); }
        }

        /// <summary>顶栏 MES 胶囊悬停提示（地址 + 当前状态）。</summary>
        public string MesStateToolTip
        {
            get { return _mesStateToolTip; }
            private set { Set(ref _mesStateToolTip, value); }
        }

        /// <summary>
        /// 是否显示顶栏授权提示胶囊。
        /// <para>永久授权隐藏；试用 / 未激活 / 已过期 / 指纹异常显示（点击打开激活窗口）。</para>
        /// </summary>
        public bool HasLicenseNotice
        {
            get { return _hasLicenseNotice; }
        }

        /// <summary>顶栏授权提示胶囊文字（如"试用中 · 剩余 12 天"/"未激活"）。</summary>
        public string LicenseNoticeText
        {
            get { return _licenseNoticeText; }
        }

        /// <summary>顶栏授权提示胶囊语义色（ChipPresenter.Tone）：试用=Warn、未激活/过期/指纹异常=Ng。</summary>
        public string LicenseNoticeTone
        {
            get { return _licenseNoticeTone; }
        }

        /// <summary>顶栏授权提示胶囊悬停提示（状态 + 点击动作）。</summary>
        public string LicenseNoticeToolTip
        {
            get { return _licenseNoticeToolTip; }
        }

        /// <summary>
        /// 当前是否深色主题。驱动顶栏日夜开关（KxThemeSwitchButton 双向绑定）。
        /// <para>
        /// 【为什么 setter 要切主题】控件在动画中途翻转 IsDarkTheme，TwoWay 绑定把新值
        /// 写回这里；这里必须真的换字典，否则按钮动画走完、界面还是旧主题。
        /// getter 直接读 ThemeService，不缓存第二份状态——避免两处状态不同步。
        /// </para>
        /// </summary>
        public bool IsDarkTheme
        {
            get { return ThemeService.IsDark; }
            set
            {
                if (value == ThemeService.IsDark) return;
                ApplyTheme(value);
            }
        }

        public string ThemeToolTip { get; private set; }

        // ================= 页脚 =================

        public string FootRunText
        {
            get { return _footRunText; }
            private set { Set(ref _footRunText, value); }
        }

        public string FootQueueText
        {
            get { return _footQueueText; }
            private set { Set(ref _footQueueText, value); }
        }

        public string FootVersionText
        {
            get { return _footVersionText; }
            private set { Set(ref _footVersionText, value); }
        }

        // ================= 生命周期 =================

        /// <summary>启动采集（App 在窗口显示后调，已在 UI 线程）。</summary>
        public void StartCollecting()
        {
            // 启动前在 UI 线程做一次完整授权重算（Refresh 会采指纹/读写授权文件，禁止每秒调）
            RefreshLicenseNow();
            _host.Start();      // 授权未通过时 Start 内部拒绝并触发 LicenseBlocked
            RefreshTopBar();
            RefreshFoot();
        }

        /// <summary>
        /// 激活成功统一回调（激活弹窗提交成功后同步调用，已在 UI 线程）。
        /// <para>
        /// 刷新设置页授权卡片与顶栏胶囊；仅在"已授权且此前被授权门禁拦停"时恢复采集，
        /// 用户主动暂停的采集不擅自拉起（激活后仍保持暂停，由用户自己点开始）。
        /// </para>
        /// </summary>
        public void OnActivated()
        {
            try { Settings.RefreshLicense(); } catch { }   // 同步设置页授权卡片（内部含 Refresh）
            RefreshTopBar();
            RefreshFoot();

            if (_licenseBlocked && LicenseGate.CheckFeature(1))
            {
                _licenseBlocked = false;
                _host.Start();   // 成功启动会触发 RunningChanged → 再次刷新顶栏
                Logs?.AppendNotice(Loc.T("授权校验通过，已恢复采集"));
                RefreshTopBar();
                RefreshFoot();
            }
        }

        /// <summary>退出时保存（配置 + 队列快照）。</summary>
        public void SaveOnExit()
        {
            try
            {
                _host.Stop();
                _host.SaveConfigOnly();
            }
            catch { }
        }

        // ================= 内部刷新 =================

        private void RefreshTopBar()
        {
            RefreshLicenseNotice();

            bool running = _host.IsRunning;
            CollectingText = running ? Loc.T("采集中") : Loc.T("已停止");
            CollectingToolTip = running ? Loc.T("点击暂停采集") : Loc.T("点击开始采集");

            CollectingTone = running ? "Ok" : "Plain";

            // 统计异常设备：已启用但未连接
            int abnormal = 0;
            string firstName = null;
            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null || !cfg.Enabled) continue;

                    var client = _host.FindReaderClient(cfg.Id);
                    bool connected = client != null && client.IsConnected;
                    if (!connected)
                    {
                        abnormal++;
                        if (firstName == null) firstName = cfg.Name;
                    }
                }
            }

            _abnormalDeviceCount = abnormal;
            AbnormalDeviceText = abnormal == 1
                ? Loc.F("{0} 断线", firstName)
                : (abnormal > 1 ? Loc.F("{0} 台设备断线", abnormal) : "");

            RaiseAll(nameof(HasAbnormalDevice), nameof(AbnormalDeviceText));

            RefreshMesState();
        }

        /// <summary>
        /// 刷新顶栏 MES 状态胶囊（MesStateChanged / 配置热更 / 启动时调用）。
        /// <para>
        /// 判定顺序：传输方式=不上报 → 闸门关闭 → 已连接（绿）→ 未连接（红）。
        /// 闸门关闭时即使 TCP 连着也只显示"不上报"，避免现场误以为数据正在发往 MES。
        /// </para>
        /// <para>
        /// 配置热更（设置弹窗保存、通用配置保存、项目档案导入）会重建 MesClient，
        /// 这些路径由调用方主动调本方法，不等下一次 MesStateChanged。
        /// </para>
        /// </summary>
        public void RefreshMesState()
        {
            MesSettings mes = _host.Settings == null ? null : _host.Settings.Mes;

            string text;
            string tone;
            string tip;

            if (mes == null || mes.TransportValue == MesTransport.None)
            {
                text = Loc.T("MES 不上报");
                tone = "Plain";
                tip = Loc.T("MES 传输方式为「不上报」");
            }
            else if (!_host.ReportingEnabled)
            {
                text = Loc.T("MES 不上报");
                tone = "Plain";
                tip = Loc.T("MES 上报闸门已关闭（只采集不上报），到「通用配置 → MES 对接」打开");
            }
            else if (_host.MesClient != null && _host.MesClient.IsConnected)
            {
                text = Loc.T("MES 已连接");
                tone = "Ok";
                tip = Loc.F("MES {0} · 已连接（点击查看 MES 设置）", DescribeMesTarget(mes));
            }
            else
            {
                text = Loc.T("MES 未连接");
                tone = "Ng";
                tip = Loc.F("MES {0} · 未连接，后台自动重连中（点击查看 MES 设置）", DescribeMesTarget(mes));
            }

            MesStateText = text;
            MesStateTone = tone;
            MesStateToolTip = tip;
        }

        /// <summary>MES 目标地址一句话描述（悬停提示用）。</summary>
        private static string DescribeMesTarget(MesSettings mes)
        {
            if (mes == null) return "";
            switch (mes.TransportValue)
            {
                case MesTransport.TcpClient: return mes.Ip + " : " + mes.Port;
                case MesTransport.TcpServer: return Loc.F("监听端口 {0}", mes.Port);
                case MesTransport.Serial: return mes.SerialPort + " @ " + mes.BaudRate;
                case MesTransport.Http: return mes.Url;
                default: return mes.TransportValue.ToString();
            }
        }

        private void RefreshFoot()
        {
            TimeSpan span = DateTime.Now - _startedAt;
            FootRunText = Loc.F("运行中 · {0}h {1:D2}m", (int)span.TotalHours, span.Minutes);

            int queue = _host.Pending == null ? 0 : _host.Pending.Count;
            long dropped = _host.Pending == null ? 0 : _host.Pending.DroppedCount;
            FootQueueText = dropped > 0
                ? Loc.F("队列 {0}（丢 {1}）", queue, dropped)
                : Loc.F("队列 {0}", queue);

            try
            {
                FootVersionText = VersionText;
            }
            catch
            {
                FootVersionText = "v1.0.16";
            }
        }

        /// <summary>
        /// 每秒定时拍：刷新页脚 + 轻量授权门禁巡检。
        /// <para>
        /// 【为什么不能每秒调 LicenseGate.Refresh】Refresh 会采集 WMI 指纹并读写授权文件，
        /// 只在 UI 线程且低频调（库口径：启动 / 每小时巡检 / 激活成功后）。
        /// 每秒这里只调 CheckFeature(2)（native 轻量判定，零 WMI/文件扫描），到点才 Refresh 一次。
        /// </para>
        /// </summary>
        private void OnSecondTick()
        {
            RefreshFoot();

            // 登录会话固定 10 分钟过期检查：必须放在授权巡检的 return 之前，避免被早退跳过
            CheckLoginSessionExpiry();

            // 运行中授权失效（状态翻转 / 试用跨过到期日）→ 立即停止采集。
            // 轻量检查只读缓存态（零 IO）；试用跨日瞬间刷一次 Refresh 把状态落成 Expired，
            // 避免必须等满一小时的巡检周期才停采。
            bool trialPastExpiry = IsTrialPastExpiry();
            if (_host.IsRunning && (!LicenseGate.CheckFeature(2) || trialPastExpiry))
            {
                if (trialPastExpiry) LicenseGate.Refresh();
                StopCollectingByLicense();
                return;
            }

            if (DateTime.UtcNow < _nextLicenseRefreshAt) return;

            LicenseGate.Refresh();
            _nextLicenseRefreshAt = DateTime.UtcNow.Add(LicenseRefreshInterval);

            if (_host.IsRunning && !LicenseGate.CheckFeature(2))
                StopCollectingByLicense();
            else
                RefreshTopBar();   // 重算授权胶囊（试用剩余天数跨天、状态变化）
        }

        /// <summary>
        /// 登录会话固定 10 分钟过期检查（每秒一拍）：过期即回收登录态、退无权限页面并写运行日志。
        /// <para>
        /// 与 HJVision <c>AppState.SessionMinutes = 10</c> 同口径：固定窗口
        /// （<c>UtcNow - LoginAtUtc &lt; 10min</c>，不随操作滑动顺延），计时起点只在登录/切换账号成功时刷新。
        /// 日志走 Logger 一条路（落盘 + 推实时日志），不另 AppendNotice 以免重复一行。
        /// </para>
        /// </summary>
        private void CheckLoginSessionExpiry()
        {
            if (_currentUser == null) return;
            if (DateTime.UtcNow - _loginAtUtc < LoginSessionTimeout) return;

            string name = AccountNameText;
            SetCurrentUser(null);

            string message = Loc.F("登录会话已超时（10 分钟），已自动退出登录：{0}", name);
            try { _host.Logger?.Write(message); } catch { }
        }

        /// <summary>试用缓存态是否已跨过到期日（true 表示按口径已失效，只差 Refresh 落状态）。</summary>
        private static bool IsTrialPastExpiry()
        {
            return LicenseGate.CurrentState == LicenseState.Trial
                && DateTime.Now.Date > LicenseGate.TrialExpiry.Date;
        }

        /// <summary>在 UI 线程立即重算一次授权状态并重置巡检节拍。</summary>
        private void RefreshLicenseNow()
        {
            LicenseGate.Refresh();
            _nextLicenseRefreshAt = DateTime.UtcNow.Add(LicenseRefreshInterval);
        }

        /// <summary>运行中授权失效时停采：记拦截标记、写日志/通知并刷新顶栏。</summary>
        private void StopCollectingByLicense()
        {
            _licenseBlocked = true;
            _host.Stop();

            string message = Loc.F("授权校验未通过（{0}），已停止采集", DescribeLicenseStateLabel());
            try { _host.Logger?.Write(message); } catch { }
            Logs?.AppendNotice(message);

            RefreshTopBar();
            RefreshFoot();
        }

        /// <summary>
        /// 重算顶栏授权提示胶囊（永久授权隐藏；试用/未激活/过期/指纹异常显示）。
        /// 仅状态或文案变化时发通知，避免定时巡检每秒触发无谓绑定刷新。
        /// </summary>
        private void RefreshLicenseNotice()
        {
            bool visible;
            string text;
            string tone;

            switch (LicenseGate.CurrentState)
            {
                case LicenseState.Permanent:
                    visible = false;
                    text = "";
                    tone = "Plain";
                    break;

                case LicenseState.Trial:
                    visible = true;
                    {
                        int days = Math.Max(0, (LicenseGate.TrialExpiry.Date - DateTime.Now.Date).Days);
                        text = Loc.F("试用中 · 剩余 {0} 天", days);
                    }
                    tone = "Warn";
                    break;

                case LicenseState.Expired:
                    visible = true;
                    text = Loc.T("已过期");
                    tone = "Ng";
                    break;

                case LicenseState.FingerprintError:
                    visible = true;
                    text = Loc.T("指纹异常");
                    tone = "Ng";
                    break;

                default:
                    visible = true;
                    text = Loc.T("未激活");
                    tone = "Ng";
                    break;
            }

            string tip = visible ? Loc.F("授权状态：{0}，点击打开激活窗口", text) : "";

            if (_hasLicenseNotice == visible && _licenseNoticeText == text
                && _licenseNoticeTone == tone && _licenseNoticeToolTip == tip)
                return;

            _hasLicenseNotice = visible;
            _licenseNoticeText = text;
            _licenseNoticeTone = tone;
            _licenseNoticeToolTip = tip;
            RaiseAll(nameof(HasLicenseNotice), nameof(LicenseNoticeText),
                     nameof(LicenseNoticeTone), nameof(LicenseNoticeToolTip));
        }

        /// <summary>授权状态短标签（日志/通知本地化用；不要直接上屏库内硬编码中文原因）。</summary>
        private static string DescribeLicenseStateLabel()
        {
            switch (LicenseGate.CurrentState)
            {
                case LicenseState.Permanent: return Loc.T("已激活");
                case LicenseState.Trial: return Loc.T("试用中");
                case LicenseState.Expired: return Loc.T("已过期");
                case LicenseState.FingerprintError: return Loc.T("指纹异常");
                default: return Loc.T("未激活");
            }
        }

        /// <summary>
        /// 顶栏采集按钮：点一下暂停 / 再点开始（设计稿 data-run-toggle 的行为）。
        /// <para>暂停后设备仍保持连接，只是停止轮询与上报；再点立即恢复。</para>
        /// </summary>
        private void ToggleCollecting()
        {
            try
            {
                if (_host.IsRunning)
                {
                    // 用户主动暂停：清掉"被授权拦截"标记，避免激活成功后擅自恢复采集
                    _licenseBlocked = false;
                    _host.Stop();
                    Logs?.AppendNotice(Loc.T("已暂停采集"));
                }
                else
                {
                    // 恢复采集前在 UI 线程重算授权（Refresh 禁止每秒调，只在用户动作节点调）
                    RefreshLicenseNow();
                    if (!LicenseGate.CheckFeature(1))
                    {
                        _licenseBlocked = true;
                        string message = Loc.F("授权校验未通过（{0}），无法启动采集", DescribeLicenseStateLabel());
                        try { _host.Logger?.Write(message); } catch { }
                        Logs?.AppendNotice(message);
                    }
                    else
                    {
                        _host.Start();   // Start 内还会再查一次 CheckFeature(1) 兜底
                        Logs?.AppendNotice(Loc.T("已恢复采集"));
                    }
                }
            }
            catch (Exception ex)
            {
                DialogService.ShowMessage(Loc.T("采集开关"), Loc.F("切换采集状态失败：{0}", ex.Message));
            }

            RefreshTopBar();
            RefreshFoot();
        }

        private void RefreshThemeText()
        {
            ThemeToolTip = ThemeService.IsDark ? Loc.T("切换到浅色主题 (Ctrl+D)") : Loc.T("切换到深色主题 (Ctrl+D)");
            RaiseAll(nameof(IsDarkTheme), nameof(ThemeToolTip));
            RefreshTopBar();     // 主题变了，语义色画刷要重取
        }

        private void ToggleTheme()
        {
            ApplyTheme(!ThemeService.IsDark);
        }

        /// <summary>
        /// 设置保存后刷新顶栏品牌信息（公司名 / 产线名 / 关于弹窗摘要）。
        /// </summary>
        public void RefreshBranding()
        {
            if (_host.Settings != null && _host.Settings.Ui != null)
            {
                CompanyName = string.IsNullOrWhiteSpace(_host.Settings.Ui.CompanyName)
                    ? Loc.T("华际光电")
                    : _host.Settings.Ui.CompanyName;
                LineNameText = _host.Settings.Ui.LineName ?? "";
            }

            // 品牌标题是硬编码键"RFID 数据采集"，切语言/改品牌后必须跟着变（否则英文下永远是中文）
            AppTitle = Loc.T("RFID 数据采集");

            RaiseAll(nameof(AppTitle), nameof(CompanyName), nameof(LineNameText),
                     nameof(DeviceSummaryText), nameof(StationSummaryText));

            // 品牌刷新与设置保存同一条路径：顺手把顶栏 MES 状态按热更后的配置重算
            RefreshMesState();
        }

        /// <summary>
        /// 导出项目配置：把当前整套配置打包成 <c>.rfidproj</c> 档案，换客户/换线时整份搬走。
        /// <para>只导出、不改运行状态，所以不打断采集。</para>
        /// </summary>
        private void ExportProject()
        {
            if (!IsDeveloper)
            {
                DialogService.ShowMessage(Loc.T("需要开发者权限"), Loc.T("导出/导入项目配置属于建线操作，请用开发者账号登录。"),
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            string line = _host.Settings != null && _host.Settings.Ui != null
                ? (_host.Settings.Ui.LineName ?? "").Trim()
                : "";
            if (line.Length == 0) line = Loc.T("项目");

            string defaultName = SanitizeFileName(line) + "-" + Loc.T("项目配置") + ProjectArchive.FileExtension;

            string path = DialogService.ShowSaveFile(
                Loc.T("导出项目配置"),
                Loc.T("RFID 项目档案") + " (*" + ProjectArchive.FileExtension + ")|*" + ProjectArchive.FileExtension
                    + "|" + Loc.T("JSON 文件") + " (*.json)|*.json",
                defaultName);
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                string version = typeof(MainViewModel).Assembly.GetName().Version == null
                    ? ""
                    : typeof(MainViewModel).Assembly.GetName().Version.ToString(3);

                ProjectArchive.Save(_host.Settings, path, version);

                Logs.AppendNotice(Loc.F("项目配置已导出：{0}", path));
                DialogService.ShowMessage(Loc.T("导出成功"),
                    Loc.F("已导出到：{0}", path) + "\n\n" + ProjectArchive.Describe(_host.Settings));
            }
            catch (Exception ex)
            {
                Logs.AppendNotice(Loc.F("项目配置导出失败：{0}", ex.Message));
                DialogService.ShowMessage(Loc.T("导出失败"), ex.Message, System.Windows.MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 导入项目配置：整份替换当前配置并热更生效。
        /// <para>
        /// 【为什么先 TryLoad 再确认】档案可能来自别的线、别的版本，甚至根本不是本软件的
        /// 文件。解析、规范化、校验全部通过之后才问用户"要不要替换"，坏档案一步都进不来。
        /// </para>
        /// </summary>
        private void ImportProject()
        {
            if (!IsDeveloper)
            {
                DialogService.ShowMessage(Loc.T("需要开发者权限"), Loc.T("导出/导入项目配置属于建线操作，请用开发者账号登录。"),
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            if (Stations != null && Stations.HasUnsavedChanges)
            {
                DialogService.ShowMessage(Loc.T("请先保存工位映射"),
                    Loc.T("映射页还有未保存的修改。导入会整份替换配置，先保存或还原后再导入。"),
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            string path = DialogService.ShowOpenFile(
                Loc.T("导入项目配置"),
                Loc.T("RFID 项目档案") + " (*" + ProjectArchive.FileExtension + ")|*" + ProjectArchive.FileExtension
                    + "|" + Loc.T("所有文件") + " (*.*)|*.*");
            if (string.IsNullOrEmpty(path)) return;

            AppSettings imported;
            string summary;
            string error;

            if (!ProjectArchive.TryLoad(path, out imported, out summary, out error))
            {
                DialogService.ShowMessage(Loc.T("导入失败"), error, System.Windows.MessageBoxImage.Error);
                return;
            }

            string message = Loc.F(
                "将用这份档案替换当前全部配置（设备 / 工位映射 / 协议 / MES / 业务规则 / 界面信息）：\n\n{0}\n\n导入后设备与 MES 会按新配置重新连接。继续吗？",
                summary);

            if (DialogService.ShowConfirmClear(Loc.T("导入项目配置"), message) != true) return;

            // 热更：校验 → 停采集 → 重建组件 → 恢复运行状态；失败时旧配置继续跑
            string applyError = _host.TryApplySettings(imported, true);

            if (applyError != null)
            {
                Logs.AppendNotice(Loc.F("项目配置导入未生效：{0}", applyError));
                DialogService.ShowMessage(Loc.T("导入未生效"), applyError, System.Windows.MessageBoxImage.Error);
                return;
            }

            // 整份换过配置对象，各页手里的旧引用全部作废，必须按新配置重建
            try { Devices.Reload(); } catch { }
            try { Stations.Reload(); } catch { }
            try { Overview.ReloadStations(); } catch { }
            try { Settings.RefreshFromHost(); } catch { }
            try { Protocol.Refresh(); } catch { }

            RefreshBranding();

            // 主题跟随档案（只有明确 light 才浅色，与 ThemeService/出厂口径一致）
            bool dark = _host.Settings.Ui == null
                || !string.Equals(_host.Settings.Ui.Theme, "light", StringComparison.OrdinalIgnoreCase);
            if (dark != ThemeService.IsDark) ApplyTheme(dark);

            Logs.AppendNotice(Loc.F("项目配置已导入：{0}", path));
            DialogService.ShowMessage(Loc.T("导入成功"),
                Loc.T("已按档案替换配置并重新连接设备。") + "\n\n" + ProjectArchive.Describe(_host.Settings));
        }

        /// <summary>把产线名等用户文本变成合法文件名（去掉 \ / : * ? " &lt; &gt; | 等）。</summary>
        private static string SanitizeFileName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Loc.T("项目");

            char[] invalid = Path.GetInvalidFileNameChars();
            System.Text.StringBuilder sb = new System.Text.StringBuilder(text.Length);

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool bad = false;

                for (int j = 0; j < invalid.Length; j++)
                {
                    if (invalid[j] == c) { bad = true; break; }
                }

                sb.Append(bad ? '_' : c);
            }

            string result = sb.ToString().Trim();
            return result.Length == 0 ? Loc.T("项目") : result;
        }

        /// <summary>
        /// 应用主题并落盘（顶栏开关与 Ctrl+D 快捷键共用）。
        /// <para>主题状态唯一来源是 ThemeService；这里只负责换字典 + 写配置 + 刷新文案。</para>
        /// </summary>
        private void ApplyTheme(bool dark)
        {
            // 换字典必须留在 UI 线程（实测 5~7ms，WPF 的 DynamicResource 全树重解析）。
            ThemeService.Apply(dark);

            // 写回配置并落盘：JSON 序列化 + 临时文件替换 + 日志 flush 是同步磁盘 IO，
            // 首次实测可达 ~50ms。它和换肤在同一拍，直接叠加成"切主题卡一下"，
            // 所以放到后台——配置对象是共享引用的，后台拿到的一定是最新值。
            if (_host.Settings != null && _host.Settings.Ui != null)
            {
                _host.Settings.Ui.Theme = dark ? "dark" : "light";
                System.Threading.Tasks.Task.Run(() => _host.SaveConfigOnly());
            }

            // 顶栏文案由 ThemeService.Changed 的订阅统一刷新（Apply 内部同步触发），
            // 这里不要再调一次 RefreshThemeText()，避免同一拍重复刷新顶栏。
            // 也不要顺手 Settings.RefreshFromHost()——主题不在设置弹窗里编辑，
            // 那个调用会连带刷新 MES/日志/许可证（含读文件/验签），与换肤无关却占换肤帧。
        }

        /// <summary>
        /// 语言切换后的界面刷新（设置页切换语言时调）。
        /// <para>
        /// 【为什么还要手动调一次】<see cref="ViewModelBase"/> 已经订阅了
        /// <c>LocCore.LanguageChanged</c> 并会对所有公开属性发变更通知，
        /// 但顶栏/页脚里有几处文案是<b>方法里现算</b>的（不是属性 getter），
        /// 以及"异常设备数"这类缓存字段，必须重新走一遍计算流程。
        /// 这里做的是"重算 + 通知"，不重复翻译（翻译由 Loc 统一负责）。
        /// </para>
        /// </summary>
        public void OnLanguageChanged()
        {
            RefreshTopBar();
            RefreshFoot();
            RefreshBranding();
            RefreshThemeText();

            // 工位状态是缓存字段，必须主动重算一次（否则要等下一秒 Tick 才变）
            try { Overview.RefreshAllStateText(); } catch { }

            // 下拉选项（设备 / 方向 / 工位 / 结果等）是 LocalizedOption，
            // Display 是计算属性，必须逐个发通知才会换语言
            try { Logs.RefreshLanguage(); } catch { }
            try { Diagnostics.RefreshLanguage(); } catch { }
            try { Sense.RefreshLanguage(); } catch { }
            try { Records.RefreshLanguage(); } catch { }
        }

        /// <summary>触发属性变更通知。</summary>
        private void RefreshThemeTextForLanguage()
        {
            ThemeToolTip = ThemeService.IsDark
                ? Loc.T("切换到浅色主题 (Ctrl+D)")
                : Loc.T("切换到深色主题 (Ctrl+D)");
            Raise(nameof(ThemeToolTip));
        }

    }
}
