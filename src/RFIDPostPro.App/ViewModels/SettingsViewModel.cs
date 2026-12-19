using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using Kaleidoscope.Security;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Business;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 系统设置页 VM（设计稿 page=settings）。
    ///
    /// <para>
    /// 【布局依据】Docs/07：主题/品牌/MES/日志四张卡 + 底部危险操作整行。
    /// 每张卡只放 3~4 项，多了就折叠——设置页最容易变成"一堆输入框"。
    /// </para>
    ///
    /// <para>
    /// 【改完点保存才生效】除了主题（即时生效，Docs/02 FR-05.7），
    /// 其他配置改完需要点"保存"——因为改设备 IP 会触发重连，
    /// 边打字边重连是灾难。保存时统一热更（AppHost.ApplySettings）。
    /// </para>
    /// </summary>
    public class SettingsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        private string _mesIp;
        private string _mesPortText;
        private string _mesSendTimeoutText;
        private string _retainDays;
        private string _minLevel;
        private string _dataDirectory;
        private bool _logCommFrames;
        private bool _hasUnsavedChanges;

        private string _licenseStateText;
        private string _licenseMetaText;
        private string _licenseBadgeText;
        private string _licenseBadgeKind;
        private string _licenseDeviceCode;

        public ObservableCollection<string> LevelOptions { get; private set; }

        /// <summary>可选语言清单（设置页「界面与语言」下拉的数据源）。</summary>
        public System.Collections.Generic.IReadOnlyList<LanguageOption> LanguageOptions
        {
            get { return LanguageCatalog.All; }
        }

        /// <summary>
        /// 当前语言（双向绑定下拉）。
        /// <para>
        /// 【为什么 setter 直接切语言】语言是"即时生效"的（与深浅主题同口径），
        /// 点选立刻换全界面文案，不需要点保存；这里同时把值写回配置对象，
        /// 退出时随 SaveConfigOnly 落盘。切换失败（语言包缺失）时保持原值不动。
        /// </para>
        /// </summary>
        public LanguageOption SelectedLanguage
        {
            get
            {
                string code = _host.Settings != null && _host.Settings.Ui != null
                    ? _host.Settings.Ui.Language
                    : null;
                return LanguageCatalog.Find(code)
                    ?? LanguageCatalog.Find(LocCore.DefaultLanguage);
            }
            set
            {
                if (value == null) return;

                string current = _host.Settings != null && _host.Settings.Ui != null
                    ? _host.Settings.Ui.Language
                    : null;
                if (string.Equals(current, value.Code, StringComparison.OrdinalIgnoreCase)) return;

                if (!Loc.SetLanguage(value.Code))
                {
                    DialogService.ShowMessage(
                        Loc.T("语言切换失败"),
                        Loc.F("语言包「{0}」不可用，已保持当前语言。", value.NativeName),
                        System.Windows.MessageBoxImage.Warning);
                    return;
                }

                // 写回配置（退出时随 SaveConfigOnly 落盘；语言不在"保存"按钮管辖范围内）
                if (_host.Settings != null && _host.Settings.Ui != null)
                    _host.Settings.Ui.Language = value.Code;

                // 维吾尔文要整界面镜像：把已打开窗口的方向一起翻过来
                UiDirection.ApplyToOpenWindows();

                Raise(nameof(SelectedLanguage));
                _main.OnLanguageChanged();
            }
        }

        /// <summary>
        /// 当前是否深色主题（设置页开关，与顶栏日夜开关共用同一份状态）。
        /// <para>getter 直接读 ThemeService，不缓存第二份——避免两处状态不同步。</para>
        /// </summary>
        public bool IsDarkTheme
        {
            get { return ThemeService.IsDark; }
            set
            {
                if (value == ThemeService.IsDark) return;
                _main.IsDarkTheme = value;   // 由主 VM 统一换肤 + 落盘
                Raise(nameof(IsDarkTheme));
            }
        }

        public ICommand SaveCommand { get; private set; }
        public ICommand OpenDataFolderCommand { get; private set; }
        public ICommand ClearPendingCommand { get; private set; }
        public ICommand ClearDedupCommand { get; private set; }
        public ICommand ResetAllCommand { get; private set; }
        public ICommand TestMesCommand { get; private set; }
        public ICommand OpenActivateCommand { get; private set; }

        public SettingsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            LevelOptions = new ObservableCollection<string> { "Debug", "Info", "Warn", "Error" };

            SaveCommand = new RelayCommand(() => SaveAll());
            OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
            ClearPendingCommand = new RelayCommand(ClearPending);
            ClearDedupCommand = new RelayCommand(ClearDedup);
            ResetAllCommand = new RelayCommand(ResetAll);
            TestMesCommand = new RelayCommand(TestMes);
            OpenActivateCommand = new RelayCommand(OpenActivate);

            RefreshFromHost();
        }

        // ---------- MES ----------

        public string MesIp
        {
            get { return _mesIp; }
            set { if (Set(ref _mesIp, value)) MarkDirty(); }
        }

        public string MesPortText
        {
            get { return _mesPortText; }
            set { if (Set(ref _mesPortText, value)) MarkDirty(); }
        }

        public string MesSendTimeoutText
        {
            get { return _mesSendTimeoutText; }
            set { if (Set(ref _mesSendTimeoutText, value)) MarkDirty(); }
        }

        /// <summary>
        /// MES 传输方式的只读回显（改传输方式、报文模板、应答判定去「通用配置」页）。
        /// <para>
        /// 【为什么这里只读】这个弹窗是给现场操作员改"地址"用的，改完点保存就重连；
        /// 协议细节（传输方式、模板、关键字、回显核对）属于工程配置，放在 dev 专属页里，
        /// 避免操作员顺手改错一个模板导致整条线上报全废。
        /// </para>
        /// </summary>
        public string MesTransportText
        {
            get
            {
                if (_host.Settings == null || _host.Settings.Mes == null) return "";
                MesSettings mes = _host.Settings.Mes;

                string where;
                switch (mes.TransportValue)
                {
                    case MesTransport.TcpClient: where = (mes.Ip ?? "") + " : " + mes.Port; break;
                    case MesTransport.TcpServer: where = Loc.F("监听 : {0}", mes.Port); break;
                    case MesTransport.Serial: where = (mes.SerialPort ?? "") + " @ " + mes.BaudRate; break;
                    case MesTransport.Http: where = mes.Url ?? ""; break;
                    default: where = Loc.T("不连接任何服务器"); break;
                }

                return SettingLabels.Label(mes.TransportValue) + " · " + where;
            }
        }

        /// <summary>上报闸门状态（"已打开 / 已关闭（只采集不上报）"）。</summary>
        public string MesGateText
        {
            get
            {
                if (_host.Settings == null || _host.Settings.Mes == null) return "";
                return _host.ReportingEnabled
                    ? Loc.T("上报闸门：已打开，新记录会发给 MES")
                    : Loc.T("上报闸门：已关闭，新记录只采集不上报");
            }
        }

        /// <summary>闸门状态语义色：打开=Ok、关闭=Warn。</summary>
        public string MesGateTone
        {
            get { return _host.ReportingEnabled ? "Ok" : "Warn"; }
        }

        /// <summary>MES 连接状态文字。</summary>
        public string MesStatusText
        {
            get
            {
                if (_host.MesClient == null) return Loc.T("未初始化");
                return _host.MesClient.IsConnected ? Loc.T("已连接") : Loc.T("未连接");
            }
        }

        /// <summary>MES 状态副文案（待重发队列长度）。</summary>
        public string MesMetaText
        {
            get
            {
                int pending = _host.Pending == null ? 0 : _host.Pending.Count;
                return Loc.F("待重发 {0} 条", pending);
            }
        }

        public Brush MesStatusBrush
        {
            get
            {
                bool ok = _host.MesClient != null && _host.MesClient.IsConnected;
                return ThemeService.GetBrush(ok ? "OkBrush" : "NgBrush");
            }
        }

        /// <summary>MES 状态胶囊语义色（ChipPresenter.Tone）：未初始化=Plain、已连接=Ok、未连接=Ng。</summary>
        public string MesStatusTone
        {
            get
            {
                if (_host.MesClient == null) return "Plain";
                return _host.MesClient.IsConnected ? "Ok" : "Ng";
            }
        }

        // ---------- 软件授权 ----------

        /// <summary>授权状态主文案（"试用授权 · 剩余 27 天"）。</summary>
        public string LicenseStateText
        {
            get { return _licenseStateText; }
            private set { Set(ref _licenseStateText, value); }
        }

        /// <summary>授权状态副文案（到期后果 / 激活效果）。</summary>
        public string LicenseMetaText
        {
            get { return _licenseMetaText; }
            private set { Set(ref _licenseMetaText, value); }
        }

        /// <summary>授权徽章文字（试用中 / 已激活 / 未激活 / 已过期 / 指纹异常）。</summary>
        public string LicenseBadgeText
        {
            get { return _licenseBadgeText; }
            private set { Set(ref _licenseBadgeText, value); }
        }

        /// <summary>授权徽章语义：ok / warn / ng / idle（XAML DataTrigger 换色）。</summary>
        public string LicenseBadgeKind
        {
            get { return _licenseBadgeKind; }
            private set
            {
                if (Set(ref _licenseBadgeKind, value))
                    Raise(nameof(LicenseBadgeTone));
            }
        }

        /// <summary>授权状态胶囊语义色（ChipPresenter.Tone）：ok=Ok、warn=Warn、ng=Ng、其余=Plain。</summary>
        public string LicenseBadgeTone
        {
            get
            {
                switch (_licenseBadgeKind)
                {
                    case "ok": return "Ok";
                    case "warn": return "Warn";
                    case "ng": return "Ng";
                    default: return "Plain";
                }
            }
        }

        /// <summary>本机设备码（RFID-XXXXXXXX-XXXXXXXX-XXXX），卡片上直接可抄。</summary>
        public string LicenseDeviceCode
        {
            get { return _licenseDeviceCode; }
            private set { Set(ref _licenseDeviceCode, value); }
        }

        /// <summary>
        /// 刷新授权卡：状态 + 设备码。
        /// <para>
        /// 【为什么每次都要 LicenseGate.Refresh()】状态是"读文件 + 验签 + 比对指纹"算出来的，
        /// 激活弹窗写盘后只有重算才会变；缓存不做，激活/过期切换都能即时反映。
        /// </para>
        /// </summary>
        public void RefreshLicense()
        {
            LicenseGate.Refresh();

            switch (LicenseGate.CurrentState)
            {
                case LicenseState.Permanent:
                    LicenseStateText = Loc.T("永久授权 · 已激活");
                    LicenseMetaText = Loc.T("本机已永久授权，重装软件不用重新激活；换机需重新提供设备码。");
                    LicenseBadgeText = Loc.T("已激活");
                    LicenseBadgeKind = "ok";
                    break;

                case LicenseState.Trial:
                    int days = Math.Max(0, (LicenseGate.TrialExpiry.Date - DateTime.Now.Date).Days);
                    LicenseStateText = Loc.F("试用授权 · 剩余 {0} 天", days);
                    LicenseMetaText = Loc.T("到期后停止采集，已存数据不丢；激活后立即生效，不用重启。");
                    LicenseBadgeText = Loc.T("试用中");
                    LicenseBadgeKind = "warn";
                    break;

                case LicenseState.Expired:
                    LicenseStateText = Loc.T("试用已到期 · 采集已停止");
                    LicenseMetaText = Loc.T("输入新的激活码后立即恢复采集，历史数据不受影响。");
                    LicenseBadgeText = Loc.T("已过期");
                    LicenseBadgeKind = "ng";
                    break;

                case LicenseState.FingerprintError:
                    LicenseStateText = Loc.T("设备指纹不符 · 需要重新激活");
                    LicenseMetaText = Loc.T("换主板 / 换系统盘会触发；用本机新设备码重新签发激活码即可。");
                    LicenseBadgeText = Loc.T("指纹异常");
                    LicenseBadgeKind = "ng";
                    break;

                default:
                    LicenseStateText = Loc.T("未激活");
                    LicenseMetaText = Loc.T("输入厂商签发的激活码后即可开始采集。");
                    LicenseBadgeText = Loc.T("未激活");
                    LicenseBadgeKind = "idle";
                    break;
            }

            string fp8, error;
            if (LicenseGate.TryGetFingerprint(out fp8, out error))
            {
                LicenseDeviceCode = LicenseCodec.BuildDeviceCode(
                    LicenseGate.HostProductId, fp8, LicenseGate.NewChallenge());
            }
            else
            {
                // 空设备码发给厂商等于白跑一趟，直接把原因写在卡片上
                LicenseDeviceCode = Loc.F("无法获取本机设备指纹：{0}", error);
            }
        }

        private void OpenActivate()
        {
            // 激活成功后统一走 MainViewModel.OnActivated（刷新授权卡片 + 顶栏胶囊 + 门禁拦停时恢复采集）
            DialogService.ShowActivate(_main.OnActivated);
        }

        // ---------- 日志与数据 ----------

        public string RetainDays
        {
            get { return _retainDays; }
            set { if (Set(ref _retainDays, value)) MarkDirty(); }
        }

        public string MinLevel
        {
            get { return _minLevel; }
            set { if (Set(ref _minLevel, value)) MarkDirty(); }
        }

        public bool LogCommFrames
        {
            get { return _logCommFrames; }
            set { if (Set(ref _logCommFrames, value)) MarkDirty(); }
        }

        public string DataDirectory
        {
            get { return _dataDirectory; }
            private set { Set(ref _dataDirectory, value); }
        }

        public string ConfigPathText
        {
            get { return _host.ConfigPath; }
        }

        public bool HasUnsavedChanges
        {
            get { return _hasUnsavedChanges; }
            private set { Set(ref _hasUnsavedChanges, value); }
        }

        /// <summary>从宿主配置回填（构造时 / 外部改动后）。</summary>
        public void RefreshFromHost()
        {
            if (_host.Settings == null) return;

            var mes = _host.Settings.Mes;
            _mesIp = mes.Ip;
            _mesPortText = mes.Port.ToString();
            _mesSendTimeoutText = mes.SendTimeoutMs.ToString();

            var log = _host.Settings.Logging;
            _retainDays = log.RetainDays.ToString();
            _minLevel = log.MinLevel;
            _logCommFrames = log.LogCommFrames;

            DataDirectory = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            _hasUnsavedChanges = false;

            RaiseAll(nameof(MesIp), nameof(MesPortText), nameof(MesSendTimeoutText),
                nameof(MesTransportText), nameof(MesGateText), nameof(MesGateTone),
                nameof(RetainDays), nameof(MinLevel), nameof(LogCommFrames),
                nameof(HasUnsavedChanges), nameof(MesStatusText), nameof(MesStatusBrush),
                nameof(MesMetaText), nameof(ConfigPathText));

            RefreshLicense();
        }

        private void MarkDirty()
        {
            HasUnsavedChanges = true;
        }

        /// <summary>
        /// 把三个设置弹窗（外观 / MES / 日志与数据）的当前值统一写回配置。
        /// <para>
        /// 返回 false 表示校验失败（已弹过提示），弹窗保持打开让用户改；
        /// 返回 true 时调用方关闭弹窗。三个弹窗共用一份数据源，
        /// 保存时一次性写回，避免"只保存了最后打开的那一页"的坑。
        /// </para>
        /// </summary>
        public bool SaveAll()
        {
            if (_host.Settings == null) return false;

            // 主题由顶栏开关即时落盘，这里只确保当前主题被记住。
            // 品牌（公司名/产线名/Logo）不在弹窗里编辑，交付时直接改 appsettings.json。
            _host.Settings.Ui.Theme = ThemeService.IsDark ? "dark" : "light";

            // MES：IP 与端口分开校验（设计稿拆成两个输入框）。
            // 只有 TCP 客户端 / TCP 服务端模式才需要 IP 与端口；串口、HTTP、不上报模式跳过。
            MesTransport transport = _host.Settings.Mes.TransportValue;

            if (transport == MesTransport.TcpClient || transport == MesTransport.TcpServer)
            {
                string ip = (_mesIp ?? "").Trim();

                if (transport == MesTransport.TcpClient && ip.Length == 0)
                {
                    DialogService.ShowMessage(Loc.T("保存失败"), Loc.T("MES 服务器 IP 不能为空。"));
                    return false;
                }

                int port;
                if (!int.TryParse((_mesPortText ?? "").Trim(), out port) || port <= 0 || port > 65535)
                {
                    DialogService.ShowMessage(Loc.T("保存失败"), Loc.T("MES 端口必须是 1~65535 的数字。"));
                    return false;
                }

                _host.Settings.Mes.Ip = ip;
                _host.Settings.Mes.Port = port;
            }

            int sendTimeout;
            if (!int.TryParse((_mesSendTimeoutText ?? "").Trim(), out sendTimeout) || sendTimeout < 100 || sendTimeout > 60000)
            {
                DialogService.ShowMessage(Loc.T("保存失败"), Loc.T("上报超时必须是 100~60000 毫秒。"));
                return false;
            }

            _host.Settings.Mes.SendTimeoutMs = sendTimeout;

            int retain;
            if (int.TryParse(_retainDays, out retain) && retain >= 1 && retain <= 3650)
                _host.Settings.Logging.RetainDays = retain;
            else
            {
                DialogService.ShowMessage(Loc.T("保存失败"), Loc.T("日志保留天数必须是 1~3650 的数字。"));
                return false;
            }

            _host.Settings.Logging.MinLevel = _minLevel;
            _host.Settings.Logging.LogCommFrames = _logCommFrames;

            // 保存 + 热更
            _host.SaveAndApply();

            _hasUnsavedChanges = false;
            Raise(nameof(HasUnsavedChanges));

            // 顶栏品牌与产线名即时刷新（设计稿：切换即时生效，不用重启）
            _main.RefreshBranding();

            _main.Logs.AppendNotice(Loc.T("系统设置已保存"));
            return true;
        }

        private void OpenDataFolder()
        {
            string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                DialogService.ShowMessage(Loc.T("打开目录失败"), ex.Message);
            }
        }

        private void ClearPending()
        {
            int n = _host.Pending == null ? 0 : _host.Pending.Count;

            bool? ok = DialogService.ShowConfirmClear(Loc.T("确认清空待发队列"),
                Loc.F("确定清空待发队列？\n\n当前队列有 {0} 条尚未上报成功的记录，清空后这些数据将永久丢失，且不可恢复。", n));
            if (ok != true) return;

            _host.ClearPendingQueue();
            _main.Logs.AppendNotice(Loc.F("待发队列已清空（丢弃 {0} 条）", n));
            DialogService.ShowMessage(Loc.T("已清空"), Loc.F("待发队列已清空，丢弃 {0} 条记录。", n));
        }

        private void ClearDedup()
        {
            bool? ok = DialogService.ShowConfirmClear(Loc.T("确认清空去重表"),
                Loc.T("确定清空去重表？\n\n清空后，当前正在工位上的载体可能会被重复上报一次。"));
            if (ok != true) return;

            _host.ClearDedup();
            _main.Logs.AppendNotice(Loc.T("去重表已清空"));
        }

        private void ResetAll()
        {
            bool? ok = DialogService.ShowConfirmClear(Loc.T("确认重置全部配置"),
                Loc.T("确定把全部配置重置为出厂默认值？\n\n· 设备列表、工位映射、MES 地址都会恢复默认\n· 原配置文件会备份为 appsettings.bad-时间戳.json\n· 此操作不可撤销"));
            if (ok != true) return;

            _host.ApplySettings(Infrastructure.Storage.DefaultSettingsFactory.Create(), true);
            RefreshFromHost();
            _main.Devices.Reload();
            _main.Stations.Reload();

            _main.Logs.AppendNotice(Loc.T("全部配置已重置为默认值"));
            DialogService.ShowMessage(Loc.T("已重置"), Loc.T("配置已重置为默认值，设备正在按默认配置重连。"));
        }

        private void TestMes()
        {
            // 测试连接：后台线程连一次（不阻塞 UI）
            System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = false;
                string err = null;

                try
                {
                    if (_host.MesClient != null)
                    {
                        ok = _host.MesClient.EnsureConnected();
                        if (!ok) err = _host.MesClient.LastError;
                    }
                }
                catch (Exception ex) { err = ex.Message; }

                UiInvoke(() =>
                {
                    RaiseAll(nameof(MesStatusText), nameof(MesStatusBrush));

                    if (ok)
                        DialogService.ShowMessage(Loc.T("测试连接"), Loc.T("MES 服务器连接成功。"));
                    else
                        DialogService.ShowMessage(Loc.T("测试连接失败"),
                            Loc.F("无法连接 MES 服务器。\n\n原因：{0}\n\n请检查：\n· 服务器 IP 与端口是否正确\n· 本机与服务器是否在同一网段/可路由\n· 服务器程序是否已启动", err ?? Loc.T("未知")));
                });
            });
        }
    }
}


