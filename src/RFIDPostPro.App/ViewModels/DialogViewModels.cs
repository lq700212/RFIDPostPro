using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Storage;
using RFIDPostPro.Business;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 添加/编辑读写器弹窗 VM（设计稿 dlg-add-device，520×380）。
    ///
    /// <para>
    /// 【天线选择用"点选 8 个方块"而不是掩码输入框】<br/>
    /// 旧版配置里是 <c>通道启用 = 255</c>，让工程师算二进制掩码是反人类的。
    /// 设计稿改成 8 个可点方块（CSS .antgrid .ant），一眼看出开了哪几个口。
    /// 内部仍然转成掩码存配置（与旧版 ini 兼容，便于迁移）。
    /// </para>
    /// </summary>
    public class DeviceEditorViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly bool _isNew;

        private string _name;
        private string _location;
        private string _ip;
        private string _portText;
        private string _testResult;
        private Brush _testResultBrush;
        private bool _isTesting;

        private SettingOption _transportOption;
        private string _serialPort;
        private string _baudRateText;
        private string _addressText;
        private string _antennaCountText;

        /// <summary>当前口数下每个天线的启用状态（按 <see cref="ReaderConfig.EffectiveAntennaCount"/> 生成）。</summary>
        public ObservableCollection<AntennaToggleViewModel> Antennas { get; private set; }

        /// <summary>改口数时暂存各口勾选状态，缩回再放大不丢用户的选择。</summary>
        private readonly Dictionary<int, bool> _toggleStates = new Dictionary<int, bool>();

        /// <summary>连接方式下拉（TCP 客户端 / TCP 服务端 / 串口）。</summary>
        public ObservableCollection<SettingOption> TransportOptions { get; private set; }

        public ICommand TestConnectionCommand { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        /// <summary>弹窗结果（true = 保存）。</summary>
        public bool? DialogResult { get; set; }

        /// <summary>请求关闭窗口（View 订阅它）。</summary>
        public event EventHandler CloseRequested;

        public DeviceEditorViewModel(ReaderConfig config, bool isNew, AppHost host)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            _host = host;
            _isNew = isNew;
            Config = config;

            _name = config.Name;
            _location = config.Location;
            _ip = config.Ip;
            _portText = config.Port.ToString();

            TransportOptions = new ObservableCollection<SettingOption>(SettingLabels.Options<ReaderTransport>());
            for (int i = 0; i < TransportOptions.Count; i++)
            {
                if (string.Equals(TransportOptions[i].Value, config.TransportValue.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    _transportOption = TransportOptions[i];
                    break;
                }
            }
            if (_transportOption == null && TransportOptions.Count > 0) _transportOption = TransportOptions[0];

            _serialPort = string.IsNullOrWhiteSpace(config.SerialPort) ? "COM1" : config.SerialPort;
            _baudRateText = config.BaudRate.ToString();

            // -1 = 用全局地址，界面上留空表示"跟全局一样"
            _addressText = config.Address >= 0 && config.Address <= 254
                ? config.Address.ToString()
                : "";

            Antennas = new ObservableCollection<AntennaToggleViewModel>();
            _antennaCountText = config.EffectiveAntennaCount.ToString();

            // 只把"当前口数范围内"的启用状态读进暂存表。
            // 不要填满 32 位：掩码高位天然是 0，填满会让"扩口数时新增口默认启用"失效（新口显示成灰的点不动）。
            for (int i = 0; i < config.EffectiveAntennaCount; i++)
                _toggleStates[i] = (config.AntennaMask & (1u << i)) != 0;
            RebuildAntennas(config.EffectiveAntennaCount);

            TestConnectionCommand = new RelayCommand(TestConnection);
            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
        }

        public ReaderConfig Config { get; private set; }

        public string TitleText { get { return _isNew ? Loc.T("添加读写器") : Loc.T("编辑读写器"); } }

        public string SubtitleText { get { return _isNew ? Loc.T("保存后自动尝试连接") : Config.AddressText; } }

        public string Name
        {
            get { return _name; }
            set { Set(ref _name, value); }
        }

        public string Location
        {
            get { return _location; }
            set { Set(ref _location, value); }
        }

        public string Ip
        {
            get { return _ip; }
            set { Set(ref _ip, value); }
        }

        public string PortText
        {
            get { return _portText; }
            set { Set(ref _portText, value); }
        }

        /// <summary>连接方式（下拉）。切到串口时 IP/端口隐藏、串口与波特率出现。</summary>
        public SettingOption TransportOption
        {
            get { return _transportOption; }
            set
            {
                if (!Set(ref _transportOption, value)) return;
                RaiseAll(nameof(TransportValue), nameof(IsTcpTransport), nameof(IsTcpClient),
                    nameof(IsSerialTransport), nameof(IpLabel), nameof(TestHint));
            }
        }

        /// <summary>生效的连接方式。</summary>
        public ReaderTransport TransportValue
        {
            get
            {
                return _transportOption == null
                    ? ReaderTransport.TcpClient
                    : SettingEnums.Parse(_transportOption.Value, ReaderTransport.TcpClient);
            }
        }

        public bool IsTcpTransport { get { return TransportValue != ReaderTransport.Serial; } }

        public bool IsTcpClient { get { return TransportValue == ReaderTransport.TcpClient; } }

        public bool IsSerialTransport { get { return TransportValue == ReaderTransport.Serial; } }

        /// <summary>IP 输入框的标签随连接方式变：客户端填读写器 IP，服务端填"只接受这个来源 IP"。</summary>
        public string IpLabel
        {
            get { return IsTcpClient ? Loc.T("IP : 端口") : Loc.T("来源 : 端口"); }
        }

        public string TestHint
        {
            get
            {
                if (IsSerialTransport) return Loc.T("串口连接不做在线测试，保存后自动尝试打开串口");
                if (IsTcpClient) return Loc.T("保存前先测试连接");
                return Loc.T("服务端模式：保存后等待读写器主动接入");
            }
        }

        public string SerialPort
        {
            get { return _serialPort; }
            set { Set(ref _serialPort, value); }
        }

        public string BaudRateText
        {
            get { return _baudRateText; }
            set { Set(ref _baudRateText, value); }
        }

        /// <summary>设备地址（0~254）；留空 = 用全局地址。</summary>
        public string AddressText
        {
            get { return _addressText; }
            set { Set(ref _addressText, value); }
        }

        /// <summary>物理天线口数（1~32）。改动时即时重建下方勾选方块。</summary>
        public string AntennaCountText
        {
            get { return _antennaCountText; }
            set
            {
                if (!Set(ref _antennaCountText, value)) return;

                int count;
                if (int.TryParse((value ?? "").Trim(), out count) && count >= 1 && count <= 32)
                    RebuildAntennas(count);
            }
        }

        /// <summary>按口数重建天线方块：已勾选状态从暂存表恢复，新增口默认启用（与出厂全开一致）。</summary>
        private void RebuildAntennas(int count)
        {
            for (int i = 0; i < Antennas.Count; i++)
                _toggleStates[i] = Antennas[i].IsOn;

            Antennas.Clear();

            for (int i = 0; i < count; i++)
            {
                bool on;
                if (!_toggleStates.TryGetValue(i, out on)) on = true;
                Antennas.Add(new AntennaToggleViewModel(i, on));
            }
        }

        public string TestResult
        {
            get { return _testResult; }
            private set { if (Set(ref _testResult, value)) Raise(nameof(HasTestResult)); }
        }

        public bool HasTestResult
        {
            get { return !string.IsNullOrEmpty(_testResult); }
        }

        public Brush TestResultBrush
        {
            get { return _testResultBrush; }
            private set { Set(ref _testResultBrush, value); }
        }

        public bool IsTesting
        {
            get { return _isTesting; }
            private set { Set(ref _isTesting, value); }
        }

        /// <summary>把界面值写回配置对象。</summary>
        public void ApplyTo(ReaderConfig cfg)
        {
            if (cfg == null) return;

            cfg.Name = string.IsNullOrWhiteSpace(_name) ? cfg.Id : _name.Trim();
            cfg.Location = _location == null ? "" : _location.Trim();
            cfg.Transport = TransportValue.ToString();
            cfg.Ip = (_ip ?? "").Trim();

            int port;
            cfg.Port = int.TryParse(_portText, out port) && port > 0 && port <= 65535 ? port : 4001;

            cfg.SerialPort = string.IsNullOrWhiteSpace(_serialPort) ? "COM1" : _serialPort.Trim();

            int baud;
            cfg.BaudRate = int.TryParse(_baudRateText, out baud) && baud >= 300 && baud <= 4000000 ? baud : 115200;

            int address;
            cfg.Address = int.TryParse((_addressText ?? "").Trim(), out address) && address >= 0 && address <= 254
                ? address
                : -1;

            int antennaCount;
            if (!int.TryParse((_antennaCountText ?? "").Trim(), out antennaCount)
                || antennaCount < 1 || antennaCount > 32)
            {
                DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("天线口数必须是 1~32 的整数，按设备实际物理口数填。"));
                return;
            }
            cfg.AntennaCount = antennaCount;

            uint mask = 0;
            for (int i = 0; i < Antennas.Count; i++)
            {
                if (Antennas[i].IsOn) mask |= (1u << i);
            }
            cfg.AntennaMask = mask;

            // 补齐天线映射（新增设备时全部未映射，等工程师去工位映射页配）
            cfg.EnsureAntennaChannels();
            for (int i = 0; i < Antennas.Count; i++)
            {
                AntennaMapping m = cfg.FindAntenna(i);
                if (m == null)
                {
                    m = new AntennaMapping(cfg.Id, i, "", false);
                    cfg.Antennas.Add(m);
                }
                m.Enabled = Antennas[i].IsOn;
            }
        }

        private void TestConnection()
        {
            if (IsTesting) return;

            if (IsSerialTransport)
            {
                TestResult = Loc.T("串口模式不做在线测试：保存后会自动打开串口，连接状态在设备列表里看。");
                TestResultBrush = ThemeService.GetBrush("MutedBrush");
                return;
            }

            if (!IsTcpClient)
            {
                TestResult = Loc.T("服务端模式不做在线测试：保存后本机监听端口，等读写器接入后状态会变成「已连接」。");
                TestResultBrush = ThemeService.GetBrush("MutedBrush");
                return;
            }

            // 先做本地格式校验（不用连就能挡住的错，别浪费 3 秒超时）
            string ip = (_ip ?? "").Trim();
            System.Net.IPAddress addr;
            if (!System.Net.IPAddress.TryParse(ip, out addr))
            {
                TestResult = Loc.T("IP 地址格式不正确");
                TestResultBrush = ThemeService.GetBrush("NgBrush");
                return;
            }

            int port;
            if (!int.TryParse(_portText, out port) || port <= 0 || port > 65535)
            {
                TestResult = Loc.T("端口必须是 1~65535");
                TestResultBrush = ThemeService.GetBrush("NgBrush");
                return;
            }

            IsTesting = true;
            TestResult = Loc.T("正在测试连接…");
            TestResultBrush = ThemeService.GetBrush("MutedBrush");

            // 后台线程测（绝不在 UI 线程连 TCP）
            System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = false;
                string err = null;

                try
                {
                    using (System.Net.Sockets.TcpClient tcp = new System.Net.Sockets.TcpClient())
                    {
                        ok = Infrastructure.Tcp.TimeoutConnector.TryConnect(tcp, ip, port, 3000, out err);
                    }
                }
                catch (Exception ex) { err = ex.Message; }

                UiInvoke(() =>
                {
                    IsTesting = false;
                    if (ok)
                    {
                        TestResult = Loc.F("连接成功（{0}:{1}）", ip, port);
                        TestResultBrush = ThemeService.GetBrush("OkBrush");
                    }
                    else
                    {
                        TestResult = Loc.F("连接失败：{0}", err ?? Loc.T("未知原因"));
                        TestResultBrush = ThemeService.GetBrush("NgBrush");
                    }
                });
            });
        }

        private void Save()
        {
            if (string.IsNullOrWhiteSpace(_name))
            {
                DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("请填写设备名称。"));
                return;
            }

            if (IsTcpTransport)
            {
                int port;
                if (!int.TryParse(_portText, out port) || port <= 0 || port > 65535)
                {
                    DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("端口必须是 1~65535 的数字，例如 4001。"));
                    return;
                }

                if (IsTcpClient)
                {
                    System.Net.IPAddress addr;
                    if (!System.Net.IPAddress.TryParse((_ip ?? "").Trim(), out addr))
                    {
                        DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("IP 地址格式不正确，例如 192.168.0.171。"));
                        return;
                    }
                }
                else
                {
                    // 服务端模式的"来源 IP"可以留空（不限制），填了就必须是合法地址
                    string ip = (_ip ?? "").Trim();
                    if (ip.Length > 0)
                    {
                        System.Net.IPAddress addr;
                        if (!System.Net.IPAddress.TryParse(ip, out addr))
                        {
                            DialogService.ShowMessage(Loc.T("无法保存"),
                                Loc.T("来源 IP 格式不正确。留空表示接受任何来源，填写后只接受这个 IP 的接入。"));
                            return;
                        }
                    }
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_serialPort))
                {
                    DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("请填写串口名，例如 COM3。"));
                    return;
                }

                int baud;
                if (!int.TryParse(_baudRateText, out baud) || baud < 300)
                {
                    DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("波特率必须是 300 以上的整数，例如 115200。"));
                    return;
                }
            }

            string addressText = (_addressText ?? "").Trim();
            if (addressText.Length > 0)
            {
                int address;
                if (!int.TryParse(addressText, out address) || address < 0 || address > 254)
                {
                    DialogService.ShowMessage(Loc.T("无法保存"),
                        Loc.T("设备地址必须是 0~254 的整数。留空表示与全局地址一致（多台挂同一条 485 总线时每台必须不同）。"));
                    return;
                }
            }

            bool anyOn = false;
            for (int i = 0; i < Antennas.Count; i++)
            {
                if (Antennas[i].IsOn) { anyOn = true; break; }
            }
            if (!anyOn)
            {
                DialogService.ShowMessage(Loc.T("无法保存"), Loc.T("至少要启用一个天线口，否则这台设备读不到任何标签。"));
                return;
            }

            DialogResult = true;
            RaiseClose();
        }

        private void RaiseClose()
        {
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }
    }

    /// <summary>一个天线口的开关状态（弹窗里的可点方块）。</summary>
    public class AntennaToggleViewModel : ViewModelBase
    {
        private bool _isOn;

        public AntennaToggleViewModel(int index, bool isOn)
        {
            Index = index;
            _isOn = isOn;
        }

        public int Index { get; private set; }

        public string IndexText { get { return Index.ToString(); } }

        public bool IsOn
        {
            get { return _isOn; }
            set
            {
                if (!Set(ref _isOn, value)) return;
                RaiseAll(nameof(Background), nameof(Foreground), nameof(BorderBrush));
            }
        }

        /// <summary>开 = 主色淡底；关 = 虚线描边透明底（CSS .ant.ok / .ant.off）。</summary>
        public Brush Background
        {
            get { return IsOn ? ThemeService.GetBrush("PrimaryDimBrush") : null; }
        }

        public Brush Foreground
        {
            get { return IsOn ? ThemeService.GetBrush("PrimaryBrush") : ThemeService.GetBrush("MutedBrush"); }
        }

        public Brush BorderBrush
        {
            get { return IsOn ? ThemeService.GetBrush("PrimaryBrush") : ThemeService.GetBrush("BorderBrush"); }
        }
    }

    /// <summary>
    /// 设备详情弹窗 VM（设计稿 dlg-device-detail，520×400）。
    /// 点天线可启用/停用，底部取消/保存。
    /// </summary>
    public class DeviceDetailViewModel : ViewModelBase, IDisposable
    {
        private readonly AppHost _host;
        private readonly ReaderConfig _config;
        private bool _disposed;

        public ObservableCollection<AntennaRowViewModel> Antennas { get; private set; }

        public ICommand SaveCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }
        public ICommand ReconnectCommand { get; private set; }

        public bool? DialogResult { get; set; }
        public event EventHandler CloseRequested;

        public DeviceDetailViewModel(ReaderConfig config, AppHost host)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            _config = config;
            _host = host;

            Antennas = new ObservableCollection<AntennaRowViewModel>();

            config.EnsureAntennaChannels();
            for (int i = 0; i < config.EffectiveAntennaCount; i++)
            {
                AntennaMapping m = config.FindAntenna(i);
                if (m == null)
                {
                    m = new AntennaMapping(config.Id, i, "", false);
                    if (config.Antennas == null) config.Antennas = new System.Collections.Generic.List<AntennaMapping>();
                    config.Antennas.Add(m);
                }
                Antennas.Add(new AntennaRowViewModel(m));
            }

            SaveCommand = new RelayCommand(() => { DialogResult = true; RaiseClose(); });
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
            ReconnectCommand = new RelayCommand(() => host.Reconnect(config.Id));

            // 弹窗开着时设备可能连上/断开（尤其断线现场点「立即重连」），
            // 状态胶囊与错误文案要跟着刷新，否则点完毫无反馈。
            if (host != null) host.ReaderStateChanged += OnReaderStateChanged;
        }

        public string TitleText { get { return _config.Name; } }

        public string SubtitleText { get { return _config.AddressText; } }

        public string StatusText
        {
            get
            {
                var client = _host.FindReaderClient(_config.Id);
                if (client == null) return Loc.T("未初始化");
                return client.IsConnected ? Loc.T("已连接") : Loc.T("断线重连中");
            }
        }

        public Brush StatusBrush
        {
            get
            {
                var client = _host.FindReaderClient(_config.Id);
                bool ok = client != null && client.IsConnected;
                return ThemeService.GetBrush(ok ? "OkBrush" : "NgBrush");
            }
        }

        /// <summary>状态胶囊语义色（ChipPresenter.Tone）：未初始化=Plain、已连接=Ok、断线=Ng。</summary>
        public string StatusTone
        {
            get
            {
                var client = _host.FindReaderClient(_config.Id);
                if (client == null) return "Plain";
                return client.IsConnected ? "Ok" : "Ng";
            }
        }

        /// <summary>最近一次错误（连接失败原因）。</summary>
        public string LastErrorText
        {
            get
            {
                var client = _host.FindReaderClient(_config.Id);
                return client == null ? "" : client.LastError;
            }
        }

        private void RaiseClose()
        {
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }

        /// <summary>
        /// 设备连接状态变化（后台线程触发）：只认本设备，封送回 UI 线程刷新。
        /// </summary>
        private void OnReaderStateChanged(object sender, ConnectionStateEventArgs e)
        {
            if (e == null || !string.Equals(e.ReaderId, _config.Id, StringComparison.Ordinal)) return;

            UiInvoke(() =>
            {
                if (_disposed) return;
                RaiseAll(nameof(StatusText), nameof(StatusBrush),
                         nameof(StatusTone), nameof(LastErrorText));
            });
        }

        /// <summary>
        /// 取消事件订阅（弹窗关闭后由 DialogService 调用，防止 VM 被宿主事件长期持有）。
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_host != null) _host.ReaderStateChanged -= OnReaderStateChanged;
        }
    }

    /// <summary>设备详情里的一行天线。</summary>
    public class AntennaRowViewModel : ViewModelBase
    {
        private readonly AntennaMapping _mapping;
        private bool _enabled;

        public AntennaRowViewModel(AntennaMapping mapping)
        {
            _mapping = mapping;
            _enabled = mapping.Enabled;

            // 工位名称逐口存（1_1号站 / 1_2号站），直接取映射，不再回查工位表
            // ——同一工位号下两个读点名字不同，查工位表只能拿到站级的"1号站"。
            StationName = mapping.StationName ?? "";
        }

        public int Index { get { return _mapping.Index; } }

        public string IndexText { get { return _mapping.Index.ToString(); } }

        public string StationName { get; private set; }

        public bool IsMapped { get { return _mapping.IsMapped; } }

        /// <summary>工位显示（未映射标黄提示）。</summary>
        public string StationText
        {
            get
            {
                if (!_mapping.IsMapped) return Loc.T("未映射");
                return string.IsNullOrWhiteSpace(StationName)
                    ? _mapping.StationId
                    : _mapping.StationId + " " + StationName;
            }
        }

        public Brush StationBrush
        {
            get
            {
                return _mapping.IsMapped
                    ? ThemeService.GetBrush("FgBrush")
                    : ThemeService.GetBrush("WarnBrush");
            }
        }

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (!Set(ref _enabled, value)) return;
                _mapping.Enabled = value;
            }
        }
    }

    /// <summary>
    /// 批量建线的参数（弹窗确认后交给映射页执行）。
    /// 只描述"怎么排"，不碰配置对象——真正的写入在 <c>StationsViewModel</c> 里，
    /// 保证批量生成与手工编辑走同一套保存路径。
    /// </summary>
    public class BatchBuildOptions
    {
        public int DeviceCount;
        public int AntennasPerDevice;
        public int PointsPerStation;
        public long StartStationNumber;
        public int StationIdWidth;
        public int StationStep;
        public string StationNameTemplate;
        public string PointNameTemplate;

        /// <summary>第几个读点负责上报（1 基）。缓存位只读不报，由它过账。</summary>
        public int ReportPointIndex;

        /// <summary>是否清空现有工位表与映射（否则只覆盖前 N 台设备的口）。</summary>
        public bool ReplaceExisting;
    }

    /// <summary>
    /// 批量建线弹窗 VM（换项目/换线时一次性生成工位与映射）。
    ///
    /// <para>
    /// 【为什么要有它】48 个天线口逐个填工位号要开几十次输入、核对半天；
    /// 换一个客户就是重来一遍。按"设备数 × 每台口数 ÷ 每站读点数"生成，
    /// 常见结构（每站缓存 + 人工两个读点）一次成型，再手工微调例外口。
    /// </para>
    ///
    /// <para>
    /// 【只支持数字工位号】批量递增只对纯数字成立；工位号带字母（如 ST01）
    /// 的现场请手工配，或先按数字生成再逐个改。
    /// </para>
    /// </summary>
    public class BatchBuildViewModel : ViewModelBase
    {
        private readonly AppHost _host;

        private string _deviceCountText;
        private string _antennasPerDeviceText;
        private string _pointsPerStationText;
        private string _startStationIdText;
        private string _stationStepText;
        private string _stationNameTemplate;
        private string _pointNameTemplate;
        private string _reportPointText;
        private bool _replaceExisting;
        private string _previewText;
        private string _errorText;

        public ICommand GenerateCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        public bool? DialogResult { get; set; }
        public event EventHandler CloseRequested;

        /// <summary>校验通过后的参数（点「生成」时填充）。</summary>
        public BatchBuildOptions Options { get; private set; }

        public BatchBuildViewModel(AppHost host)
        {
            _host = host;

            int devices = 1;
            int perDevice = 8;

            if (host != null && host.Settings != null && host.Settings.Reader != null
                && host.Settings.Reader.Devices != null && host.Settings.Reader.Devices.Count > 0)
            {
                devices = host.Settings.Reader.Devices.Count;
                perDevice = host.Settings.Reader.Devices[0].EffectiveAntennaCount;
            }

            _deviceCountText = devices.ToString();
            _antennasPerDeviceText = perDevice.ToString();
            _pointsPerStationText = "2";
            // 默认取当前站级工位表的第一个站号：41 线是 4101，换 42/43 线读到 4201/4301，
            // 不在界面里写死当前产线前缀（出厂兜底 4101）。
            _startStationIdText = FirstStationId(host);
            _stationStepText = "1";
            _stationNameTemplate = "{n}号站";
            _pointNameTemplate = "读点{p}";
            _reportPointText = "2";
            _replaceExisting = true;

            GenerateCommand = new RelayCommand(Generate);
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });

            RefreshPreview();
        }

        public string DeviceCountText
        {
            get { return _deviceCountText; }
            set { if (Set(ref _deviceCountText, value)) RefreshPreview(); }
        }

        public string AntennasPerDeviceText
        {
            get { return _antennasPerDeviceText; }
            set { if (Set(ref _antennasPerDeviceText, value)) RefreshPreview(); }
        }

        public string PointsPerStationText
        {
            get { return _pointsPerStationText; }
            set { if (Set(ref _pointsPerStationText, value)) RefreshPreview(); }
        }

        public string StartStationIdText
        {
            get { return _startStationIdText; }
            set { if (Set(ref _startStationIdText, value)) RefreshPreview(); }
        }

        public string StationStepText
        {
            get { return _stationStepText; }
            set { if (Set(ref _stationStepText, value)) RefreshPreview(); }
        }

        public string StationNameTemplate
        {
            get { return _stationNameTemplate; }
            set { if (Set(ref _stationNameTemplate, value)) RefreshPreview(); }
        }

        public string PointNameTemplate
        {
            get { return _pointNameTemplate; }
            set { if (Set(ref _pointNameTemplate, value)) RefreshPreview(); }
        }

        public string ReportPointText
        {
            get { return _reportPointText; }
            set { if (Set(ref _reportPointText, value)) RefreshPreview(); }
        }

        public bool ReplaceExisting
        {
            get { return _replaceExisting; }
            set { Set(ref _replaceExisting, value); }
        }

        /// <summary>预览：会生成多少工位、多少读点、工位号范围。</summary>
        public string PreviewText
        {
            get { return _previewText; }
            private set { Set(ref _previewText, value); }
        }

        public string ErrorText
        {
            get { return _errorText; }
            private set
            {
                if (Set(ref _errorText, value)) Raise(nameof(HasError));
            }
        }

        public bool HasError
        {
            get { return !string.IsNullOrEmpty(_errorText); }
        }

        private void RefreshPreview()
        {
            int devices, perDevice, points, step, reportPoint;
            long start;

            if (!TryParseAll(out devices, out perDevice, out points, out step, out start, out reportPoint,
                    out _previewText))
            {
                ErrorText = _previewText;
                PreviewText = "";
                return;
            }

            ErrorText = null;

            int total = devices * perDevice;
            int stations = total / points;
            int used = stations * points;
            int left = total - used;
            long last = start + (long)(stations - 1) * step;

            int idWidth = (StartStationIdText ?? "").Trim().Length;

            // 整句模板：语序因语言而异，不能拆段拼接
            string text = Loc.F("共 {0} 个天线口 → {1} 个工位 × {2} 个读点",
                total, stations, points);
            if (left > 0) text += Loc.F("；余下 {0} 个口不映射（界面标黄，可稍后手工补）", left);
            text += Loc.F("\n工位号：{0} ~ {1}（每站第 1 个读点 = 站号，第 2 个读点起加 _1/_2…），每个工位第 {2} 个读点负责上报（其余只读不报）",
                PadId(start, idWidth), PadId(last, idWidth), reportPoint);

            PreviewText = text;
        }

        /// <summary>当前配置里排序最前的启用站号（换 42/43 线后默认起始号自动跟随）。</summary>
        private static string FirstStationId(AppHost host)
        {
            if (host != null && host.Settings != null && host.Settings.Stations != null)
            {
                Station best = null;
                for (int i = 0; i < host.Settings.Stations.Count; i++)
                {
                    Station st = host.Settings.Stations[i];
                    if (st == null || !st.Enabled || string.IsNullOrWhiteSpace(st.StationId)) continue;
                    if (best == null || st.SortOrder < best.SortOrder) best = st;
                }
                if (best != null) return best.StationId.Trim();
            }
            return "4101";
        }

        private bool TryParseAll(out int devices, out int perDevice, out int points, out int step,
            out long start, out int reportPoint, out string error)
        {
            devices = perDevice = points = step = reportPoint = 0;
            start = 0;
            error = null;

            string startText = (_startStationIdText ?? "").Trim();

            if (!int.TryParse((_deviceCountText ?? "").Trim(), out devices) || devices < 1 || devices > 64)
            {
                error = Loc.T("设备数必须是 1~64 的整数");
                return false;
            }

            if (!int.TryParse((_antennasPerDeviceText ?? "").Trim(), out perDevice) || perDevice < 1 || perDevice > 32)
            {
                error = Loc.T("每台天线口数必须是 1~32 的整数（4 口 / 8 口 / 16 口 / 32 口）");
                return false;
            }

            if (!int.TryParse((_pointsPerStationText ?? "").Trim(), out points) || points < 1 || points > 8)
            {
                error = Loc.T("每站读点数必须是 1~8 的整数");
                return false;
            }

            if (!int.TryParse((_stationStepText ?? "").Trim(), out step) || step < 1 || step > 1000)
            {
                error = Loc.T("工位号步长必须是 1~1000 的整数");
                return false;
            }

            if (!int.TryParse((_reportPointText ?? "").Trim(), out reportPoint) || reportPoint < 1 || reportPoint > points)
            {
                error = Loc.F("上报读点必须是第 1~{0} 个读点", points);
                return false;
            }

            if (startText.Length == 0 || startText.Length > 8)
            {
                error = Loc.T("起始工位号必须是 1~8 位数字，例如 4101");
                return false;
            }

            for (int i = 0; i < startText.Length; i++)
            {
                if (startText[i] < '0' || startText[i] > '9')
                {
                    error = Loc.T("批量生成只支持纯数字工位号；带字母的工位号请手工配置");
                    return false;
                }
            }

            start = long.Parse(startText);
            return true;
        }

        private static string PadId(long value, int width)
        {
            if (width < 1) width = 4;
            string s = value.ToString();
            return s.Length >= width ? s : new string('0', width - s.Length) + s;
        }

        private void Generate()
        {
            int devices, perDevice, points, step, reportPoint;
            long start;
            string error;

            if (!TryParseAll(out devices, out perDevice, out points, out step, out start, out reportPoint, out error))
            {
                ErrorText = error;
                return;
            }

            Options = new BatchBuildOptions
            {
                DeviceCount = devices,
                AntennasPerDevice = perDevice,
                PointsPerStation = points,
                StartStationNumber = start,
                StationIdWidth = (StartStationIdText ?? "").Trim().Length,
                StationStep = step,
                StationNameTemplate = _stationNameTemplate ?? "",
                PointNameTemplate = _pointNameTemplate ?? "",
                ReportPointIndex = reportPoint,
                ReplaceExisting = _replaceExisting
            };

            DialogResult = true;
            RaiseClose();
        }

        private void RaiseClose()
        {
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }
    }
}
