using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Storage;
using RFIDPostPro.Business;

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

        /// <summary>8 个天线的启用状态。</summary>
        public ObservableCollection<AntennaToggleViewModel> Antennas { get; private set; }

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

            Antennas = new ObservableCollection<AntennaToggleViewModel>();
            for (int i = 0; i < 8; i++)
            {
                bool on = (config.AntennaMask & (1 << i)) != 0;
                Antennas.Add(new AntennaToggleViewModel(i, on));
            }

            TestConnectionCommand = new RelayCommand(TestConnection);
            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
        }

        public ReaderConfig Config { get; private set; }

        public string TitleText { get { return _isNew ? "添加读写器" : "编辑读写器"; } }

        public string SubtitleText { get { return _isNew ? "保存后自动尝试连接" : Config.AddressText; } }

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
            cfg.Ip = (_ip ?? "").Trim();

            int port;
            cfg.Port = int.TryParse(_portText, out port) && port > 0 && port <= 65535 ? port : 4001;

            byte mask = 0;
            for (int i = 0; i < Antennas.Count; i++)
            {
                if (Antennas[i].IsOn) mask |= (byte)(1 << i);
            }
            cfg.AntennaMask = mask;

            // 补齐天线映射（新增设备时全部未映射，等工程师去工位映射页配）
            if (cfg.Antennas == null) cfg.Antennas = new System.Collections.Generic.List<AntennaMapping>();
            for (int i = 0; i < 8; i++)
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

            // 先做本地格式校验（不用连就能挡住的错，别浪费 3 秒超时）
            string ip = (_ip ?? "").Trim();
            System.Net.IPAddress addr;
            if (!System.Net.IPAddress.TryParse(ip, out addr))
            {
                TestResult = "IP 地址格式不正确";
                TestResultBrush = ThemeService.GetBrush("NgBrush");
                return;
            }

            int port;
            if (!int.TryParse(_portText, out port) || port <= 0 || port > 65535)
            {
                TestResult = "端口必须是 1~65535";
                TestResultBrush = ThemeService.GetBrush("NgBrush");
                return;
            }

            IsTesting = true;
            TestResult = "正在测试连接…";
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
                        TestResult = "连接成功（" + ip + ":" + port + "）";
                        TestResultBrush = ThemeService.GetBrush("OkBrush");
                    }
                    else
                    {
                        TestResult = "连接失败：" + (err ?? "未知原因");
                        TestResultBrush = ThemeService.GetBrush("NgBrush");
                    }
                });
            });
        }

        private void Save()
        {
            if (string.IsNullOrWhiteSpace(_name))
            {
                DialogService.ShowMessage("无法保存", "请填写设备名称。");
                return;
            }

            System.Net.IPAddress addr;
            if (!System.Net.IPAddress.TryParse((_ip ?? "").Trim(), out addr))
            {
                DialogService.ShowMessage("无法保存", "IP 地址格式不正确，例如 10.63.11.254。");
                return;
            }

            int port;
            if (!int.TryParse(_portText, out port) || port <= 0 || port > 65535)
            {
                DialogService.ShowMessage("无法保存", "端口必须是 1~65535 的数字，例如 4001。");
                return;
            }

            bool anyOn = false;
            for (int i = 0; i < Antennas.Count; i++)
            {
                if (Antennas[i].IsOn) { anyOn = true; break; }
            }
            if (!anyOn)
            {
                DialogService.ShowMessage("无法保存", "至少要启用一个天线口，否则这台设备读不到任何标签。");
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
    public class DeviceDetailViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly ReaderConfig _config;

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

            for (int i = 0; i < 8; i++)
            {
                AntennaMapping m = config.FindAntenna(i);
                if (m == null)
                {
                    m = new AntennaMapping(config.Id, i, "", false);
                    if (config.Antennas == null) config.Antennas = new System.Collections.Generic.List<AntennaMapping>();
                    config.Antennas.Add(m);
                }
                Antennas.Add(new AntennaRowViewModel(m, host));
            }

            SaveCommand = new RelayCommand(() => { DialogResult = true; RaiseClose(); });
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
            ReconnectCommand = new RelayCommand(() => host.Reconnect(config.Id));
        }

        public string TitleText { get { return _config.Name; } }

        public string SubtitleText { get { return _config.AddressText; } }

        public string StatusText
        {
            get
            {
                var client = _host.FindReaderClient(_config.Id);
                if (client == null) return "未初始化";
                return client.IsConnected ? "已连接" : "断线重连中";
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
    }

    /// <summary>设备详情里的一行天线。</summary>
    public class AntennaRowViewModel : ViewModelBase
    {
        private readonly AntennaMapping _mapping;
        private bool _enabled;

        public AntennaRowViewModel(AntennaMapping mapping, AppHost host)
        {
            _mapping = mapping;
            _enabled = mapping.Enabled;

            if (mapping.IsMapped)
            {
                for (int i = 0; i < host.Settings.Stations.Count; i++)
                {
                    Station s = host.Settings.Stations[i];
                    if (s != null && string.Equals(s.StationId, mapping.StationId, StringComparison.Ordinal))
                    {
                        StationName = s.DisplayName;
                        break;
                    }
                }
            }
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
                if (!_mapping.IsMapped) return "未映射";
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
    /// 添加工位映射弹窗 VM（设计稿 dlg-add-station，480×300）。
    /// </summary>
    public class MappingEditorViewModel : ViewModelBase
    {
        private readonly AppHost _host;

        private string _selectedReaderId;
        private int _selectedAntennaIndex;
        private string _stationId;
        private string _stationName;

        public ObservableCollection<string> ReaderOptions { get; private set; }
        public ObservableCollection<string> AntennaOptions { get; private set; }

        public ICommand SaveCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        public bool? DialogResult { get; set; }
        public event EventHandler CloseRequested;

        public MappingEditorViewModel(AppHost host)
        {
            _host = host;

            ReaderOptions = new ObservableCollection<string>();
            AntennaOptions = new ObservableCollection<string>();

            if (host.Settings != null && host.Settings.Reader != null)
            {
                for (int i = 0; i < host.Settings.Reader.Devices.Count; i++)
                {
                    var cfg = host.Settings.Reader.Devices[i];
                    if (cfg != null) ReaderOptions.Add(cfg.Id + " · " + cfg.Name);
                }
            }

            for (int i = 0; i < 8; i++) AntennaOptions.Add(i.ToString());

            if (ReaderOptions.Count > 0) _selectedReaderId = ReaderOptions[0];

            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
        }

        public string SelectedReaderId
        {
            get { return _selectedReaderId; }
            set { Set(ref _selectedReaderId, value); }
        }

        public int SelectedAntennaIndex
        {
            get { return _selectedAntennaIndex; }
            set { Set(ref _selectedAntennaIndex, value); }
        }

        public string StationId
        {
            get { return _stationId; }
            set { Set(ref _stationId, value); }
        }

        public string StationName
        {
            get { return _stationName; }
            set { Set(ref _stationName, value); }
        }

        private void Save()
        {
            if (string.IsNullOrWhiteSpace(_selectedReaderId))
            {
                DialogService.ShowMessage("无法保存", "请选择读写器。");
                return;
            }

            string sid = (_stationId ?? "").Trim();
            if (sid.Length != 4)
            {
                DialogService.ShowMessage("无法保存", "工位号必须是 4 位数字，例如 0012。\n（报文里工位固定 4 位，不能写 12）");
                return;
            }

            int dummy;
            if (!int.TryParse(sid, out dummy))
            {
                DialogService.ShowMessage("无法保存", "工位号必须是 4 位数字。");
                return;
            }

            // 解析选中的设备 Id（"R1 · 设备一" → "R1"）
            string readerId = _selectedReaderId;
            int sep = readerId.IndexOf(" · ", StringComparison.Ordinal);
            if (sep > 0) readerId = readerId.Substring(0, sep).Trim();

            ReaderConfig cfg = null;
            for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
            {
                if (string.Equals(_host.Settings.Reader.Devices[i].Id, readerId, StringComparison.Ordinal))
                {
                    cfg = _host.Settings.Reader.Devices[i];
                    break;
                }
            }

            if (cfg == null)
            {
                DialogService.ShowMessage("无法保存", "找不到选中的读写器。");
                return;
            }

            AntennaMapping m = cfg.FindAntenna(_selectedAntennaIndex);
            if (m == null)
            {
                m = new AntennaMapping(cfg.Id, _selectedAntennaIndex, sid, true);
                if (cfg.Antennas == null) cfg.Antennas = new System.Collections.Generic.List<AntennaMapping>();
                cfg.Antennas.Add(m);
            }
            else
            {
                m.StationId = sid;
                m.Enabled = true;
            }

            // 如果填了工位名，同时补进工位表（避免界面显示只有编号）
            if (!string.IsNullOrWhiteSpace(_stationName))
            {
                Station st = null;
                for (int i = 0; i < _host.Settings.Stations.Count; i++)
                {
                    if (string.Equals(_host.Settings.Stations[i].StationId, sid, StringComparison.Ordinal))
                    {
                        st = _host.Settings.Stations[i];
                        break;
                    }
                }

                if (st == null)
                {
                    st = new Station(sid, _stationName.Trim(), _host.Settings.Stations.Count);
                    _host.Settings.Stations.Add(st);
                }
                else
                {
                    st.DisplayName = _stationName.Trim();
                }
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
}
