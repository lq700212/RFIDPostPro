using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net;
using System.Windows.Input;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 设备与通讯页 VM（设计稿 page=devices）。
    ///
    /// <para>
    /// 【内联编辑】名称 / 位置 / IP / 端口直接在表格里改，不再为"改个 IP"开一次弹窗。
    /// 只有"添加设备"仍走弹窗（新设备要初始化天线掩码，且带连接测试）。
    /// </para>
    ///
    /// <para>
    /// 【显式保存】输入框只改草稿，点「保存修改」才写配置并落盘；「还原」丢弃本次修改。
    /// 与工位映射页同一口径：现场工程师改完一组再一起生效，避免半截配置被轮询器读到。
    /// </para>
    ///
    /// <para>
    /// 【上下排序】每行 ↑↓ 调整设备顺序，顺序随保存写入配置。
    /// 工位映射页按设备顺序分组，所以顺序也是业务可见的（按现场接线从前往后）。
    /// </para>
    /// </summary>
    public class DevicesViewModel : ViewModelBase
    {
        private static readonly string DefaultStatusKey =
            RFIDPostPro.Domain.Localization.LocCore.Key("点击名称 / 位置 / 地址直接编辑，改完点「保存修改」生效");

        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<DeviceRowViewModel> Devices { get; private set; }

        private string _headerSubText;
        private DeviceRowViewModel _selectedDevice;
        private string _statusSource = DefaultStatusKey;
        private object[] _statusArgs;
        private string _statusText = "";
        private string _statusTone = "Plain";
        private bool _hasUnsavedChanges;
        private bool _orderDirty;

        // ---- 通讯参数（折叠区，只读展示，改值在设置页） ----
        public string ConnectTimeoutText { get; private set; }
        public string ReadTimeoutText { get; private set; }
        public string PollIntervalText { get; private set; }
        public string ChecksumText { get; private set; }
        public string DedupWindowText { get; private set; }
        public string ResendIntervalText { get; private set; }
        public string ResendTimesText { get; private set; }
        public string MaxPendingText { get; private set; }

        public ICommand AddDeviceCommand { get; private set; }
        public ICommand ReconnectAllCommand { get; private set; }
        public ICommand ShowDetailCommand { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand RevertCommand { get; private set; }
        public ICommand MoveUpCommand { get; private set; }
        public ICommand MoveDownCommand { get; private set; }

        public DevicesViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Devices = new ObservableCollection<DeviceRowViewModel>();

            AddDeviceCommand = new RelayCommand(AddDevice);
            ReconnectAllCommand = new RelayCommand(ReconnectAll);
            ShowDetailCommand = new RelayCommand(p => ShowDetail(p as DeviceRowViewModel));
            SaveCommand = new RelayCommand(Save);
            RevertCommand = new RelayCommand(Revert);
            MoveUpCommand = new RelayCommand(p => Move(p as DeviceRowViewModel, -1));
            MoveDownCommand = new RelayCommand(p => Move(p as DeviceRowViewModel, 1));

            host.ReaderStateChanged += (s, e) => UiInvoke(RefreshConnectionStates);

            // 语言切换：卡头计数、底部状态条与每行状态要按新语言重算
            RFIDPostPro.Domain.Localization.LocCore.LanguageChanged += (s, e) => UiInvoke(() =>
            {
                RefreshCommParams();
                RefreshConnectionStates();
                RefreshStatusText();
            });

            Reload();
            RefreshStatusText();
        }

        /// <summary>是否空态（无设备）。</summary>
        public bool IsEmpty
        {
            get { return Devices.Count == 0; }
        }

        /// <summary>
        /// 有设备（内容区显示条件）。
        /// <para>
        /// 【为什么不写 IsEmpty 取反】`InverseBool` 转换器返回 bool，绑到 Visibility
        /// 类型不匹配、绑定静默失败并回落默认值 Visible，空态时表格和提示会叠在一起。
        /// </para>
        /// </summary>
        public bool HasReaders
        {
            get { return Devices.Count > 0; }
        }

        /// <summary>卡头副标题（"6 台 · 5 在线"）。</summary>
        public string HeaderSubText
        {
            get { return _headerSubText; }
            private set { Set(ref _headerSubText, value); }
        }

        public DeviceRowViewModel SelectedDevice
        {
            get { return _selectedDevice; }
            set { Set(ref _selectedDevice, value); }
        }

        /// <summary>是否有未保存的修改（含排序变化）。</summary>
        public bool HasUnsavedChanges
        {
            get { return _hasUnsavedChanges; }
            private set { Set(ref _hasUnsavedChanges, value); }
        }

        /// <summary>表格底部状态提示（默认说明 / 有未保存修改 / 校验错误 / 已保存）。</summary>
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>状态提示语义色：Plain / Warn / Ok / Ng（XAML 用 DataTrigger 分支）。</summary>
        public string StatusTone
        {
            get { return _statusTone; }
            private set { Set(ref _statusTone, value); }
        }

        /// <summary>从宿主配置重载设备列表（配置变更后调）。</summary>
        public void Reload()
        {
            Devices.Clear();

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null) continue;
                    Devices.Add(new DeviceRowViewModel(cfg, _host, this));
                }
            }

            // 通讯参数回显（只读，改值去「通用配置」页）
            RefreshCommParams();

            RefreshConnectionStates();
            RefreshMoveState();

            _orderDirty = false;
            HasUnsavedChanges = false;

            Raise(nameof(IsEmpty));
            Raise(nameof(HasReaders));
        }

        /// <summary>
        /// 重读底部「通讯参数」卡（只读回显）。
        /// <para>
        /// 【为什么单独一个方法】通用配置页保存后要刷新这里的值，但不能调 <see cref="Reload"/>——
        /// 那会重建设备行、把正在编辑的草稿冲掉。这里只动这几个只读文本。
        /// </para>
        /// </summary>
        public void RefreshCommParams()
        {
            if (_host.Settings == null || _host.Settings.Reader == null) return;

            ReaderSettings reader = _host.Settings.Reader;
            BusinessSettings business = _host.Settings.Business;

            ConnectTimeoutText = reader.ConnectTimeoutMs + " ms";
            ReadTimeoutText = reader.ReadTimeoutMs + " ms";
            PollIntervalText = reader.PollIntervalMs + " ms";
            ChecksumText = Loc.F("{0} · {1}", SettingLabels.Label(reader.Frame.ChecksumAlgorithm),
                reader.Frame.HasHeader
                    ? Loc.F("帧头 {0}", reader.Frame.Header.ToString("X2"))
                    : Loc.T("无帧头"));
            DedupWindowText = business.DedupWindowSeconds + " s";
            ResendIntervalText = business.ResendIntervalSeconds + " s";
            ResendTimesText = business.ResendMaxTimes.ToString();
            MaxPendingText = _host.Settings.Queue.MaxPending.ToString();

            RaiseAll(nameof(ConnectTimeoutText), nameof(ReadTimeoutText),
                nameof(PollIntervalText), nameof(ChecksumText), nameof(DedupWindowText),
                nameof(ResendIntervalText), nameof(ResendTimesText), nameof(MaxPendingText));
        }

        /// <summary>某行输入变化：重算脏标记并更新状态提示。</summary>
        internal void OnRowEdited()
        {
            bool dirty = _orderDirty;
            if (!dirty)
            {
                for (int i = 0; i < Devices.Count; i++)
                {
                    if (Devices[i].IsDirty) { dirty = true; break; }
                }
            }

            if (dirty == _hasUnsavedChanges)
            {
                if (dirty) SetStatus(RFIDPostPro.Domain.Localization.LocCore.Key("有未保存的修改"), "Warn");
                return;
            }

            HasUnsavedChanges = dirty;
            SetStatus(dirty ? RFIDPostPro.Domain.Localization.LocCore.Key("有未保存的修改") : DefaultStatusKey, dirty ? "Warn" : "Plain");
        }

        private void SetStatus(string source, string tone, params object[] args)
        {
            _statusSource = source ?? "";
            _statusArgs = args;
            RefreshStatusText();
            StatusTone = tone;
        }

        private void RefreshStatusText()
        {
            StatusText = (_statusArgs == null || _statusArgs.Length == 0)
                ? Loc.T(_statusSource) : Loc.F(_statusSource, _statusArgs);
        }

        private void RefreshConnectionStates()
        {
            for (int i = 0; i < Devices.Count; i++)
                Devices[i].RefreshConnection();

            int online = 0;
            for (int i = 0; i < Devices.Count; i++)
            {
                if (Devices[i].IsConnected) online++;
            }

            HeaderSubText = Loc.F("{0} 台 · {1} 在线", Devices.Count, online);
        }

        private void RefreshMoveState()
        {
            for (int i = 0; i < Devices.Count; i++)
                Devices[i].SetMoveState(i > 0, i < Devices.Count - 1);
        }

        /// <summary>上移 / 下移一行（只动界面顺序，点保存才写配置）。</summary>
        private void Move(DeviceRowViewModel row, int offset)
        {
            if (row == null) return;

            int index = Devices.IndexOf(row);
            int target = index + offset;
            if (index < 0 || target < 0 || target >= Devices.Count) return;

            Devices.Move(index, target);
            _orderDirty = true;
            RefreshMoveState();
            OnRowEdited();
        }

        /// <summary>
        /// 保存：先整表校验，全部通过才写配置并落盘。
        /// 地址/端口没变时只落盘不重建连接（改个名称不该让 6 台设备全部重连）。
        /// </summary>
        private void Save()
        {
            if (_host.Settings == null || _host.Settings.Reader == null) return;

            // 保存设备后会重建工位映射页（设备名/顺序变了），
            // 工位页若有草稿会被一起丢弃，必须先让用户处理。
            if (_main != null && _main.Stations != null && _main.Stations.HasUnsavedChanges)
            {
                SetStatus("工位映射页有未保存的修改，请先保存或还原后再保存设备配置", "Ng");
                return;
            }

            for (int i = 0; i < Devices.Count; i++)
            {
                string error = Devices[i].Validate();
                if (!string.IsNullOrEmpty(error))
                {
                    SetStatus("第 {0} 行「{1}」：{2}", "Ng", i + 1, Devices[i].DisplayName, error);
                    return;
                }
            }

            bool needReconnect = false;
            for (int i = 0; i < Devices.Count; i++)
            {
                if (Devices[i].ConnectionChanged) { needReconnect = true; break; }
            }

            for (int i = 0; i < Devices.Count; i++)
                Devices[i].ApplyToConfig();

            // 界面顺序即配置顺序（工位映射页按这个顺序分组）
            List<ReaderConfig> ordered = new List<ReaderConfig>(Devices.Count);
            for (int i = 0; i < Devices.Count; i++)
                ordered.Add(Devices[i].Config);

            _host.Settings.Reader.Devices.Clear();
            _host.Settings.Reader.Devices.AddRange(ordered);

            if (needReconnect)
                _host.SaveAndApply();
            else
                _host.SaveConfigOnly();

            Reload();

            if (_main != null && _main.Stations != null)
                _main.Stations.Reload();

            SetStatus("已保存，配置已生效", "Ok");
            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice(Loc.F("设备配置已保存（{0} 台）", Devices.Count));
        }

        /// <summary>还原：丢弃本次所有草稿（含排序），重新按配置生成列表。</summary>
        private void Revert()
        {
            Reload();
            SetStatus(DefaultStatusKey, "Plain");
        }

        private void AddDevice()
        {
            if (_main != null && _main.Stations != null && _main.Stations.HasUnsavedChanges)
            {
                DialogService.ShowMessage(Loc.T("添加设备"), Loc.T("工位映射页有未保存的修改，请先保存或还原后再添加设备。"));
                return;
            }

            if (HasUnsavedChanges &&
                DialogService.ShowConfirmClear(Loc.T("添加设备"), Loc.T("当前有未保存的修改，继续添加会放弃这些修改。是否继续？")) != true)
                return;

            ReaderConfig cfg = Infrastructure.Storage.DefaultSettingsFactory.CreateNewReader(_host.Settings.Reader.Devices);

            DeviceEditorViewModel editor = new DeviceEditorViewModel(cfg, true, _host);
            bool? ok = DialogService.ShowDeviceEditor(editor);
            if (ok != true) return;

            editor.ApplyTo(cfg);
            _host.Settings.Reader.Devices.Add(cfg);
            _host.SaveAndApply();

            Reload();
            _main.Devices.Reload();
            _main.Stations.Reload();
            SetStatus("已添加设备：{0}", "Ok", cfg.Name);
        }

        private void ShowDetail(DeviceRowViewModel row)
        {
            if (row == null) return;

            if (HasUnsavedChanges)
            {
                DialogService.ShowMessage(Loc.T("设备详情"), Loc.T("请先保存或还原当前修改，再打开设备详情。"));
                return;
            }

            DeviceDetailViewModel detail = new DeviceDetailViewModel(row.Config, _host);
            bool? ok = DialogService.ShowDeviceDetail(detail);
            if (ok != true) return;

            // 详情弹窗改了天线启用 → 保存并热更
            _host.SaveAndApply();
            Reload();
            _main.Stations.Reload();
        }

        private void ReconnectAll()
        {
            _host.Reconnect(null);
            _main.Logs.AppendNotice(Loc.T("已请求全部设备立即重连"));
        }
    }

    /// <summary>设备列表的一行（草稿态）。</summary>
    public class DeviceRowViewModel : ViewModelBase
    {
        private readonly ReaderConfig _config;
        private readonly AppHost _host;
        private readonly DevicesViewModel _owner;

        private string _nameInput;
        private string _locationInput;
        private string _ipInput;
        private string _portInput;
        private string _serialPortInput;
        private string _baudRateInput;
        private string _addressInput;
        private SettingOption _transportInput;

        private string _nameError;
        private string _ipError;
        private string _portError;

        private bool _isConnected;
        private string _statusText = Loc.T("未连接");
        private bool _canMoveUp;
        private bool _canMoveDown;

        public DeviceRowViewModel(ReaderConfig config, AppHost host, DevicesViewModel owner)
        {
            _config = config;
            _host = host;
            _owner = owner;

            _nameInput = config.Name ?? "";
            _locationInput = config.Location ?? "";
            _ipInput = config.Ip ?? "";
            _portInput = config.Port.ToString();
            _serialPortInput = string.IsNullOrWhiteSpace(config.SerialPort) ? "COM1" : config.SerialPort;
            _baudRateInput = config.BaudRate.ToString();
            _addressInput = config.Address >= 0 && config.Address <= 254 ? config.Address.ToString() : "";

            TransportOptions = new ObservableCollection<SettingOption>(SettingLabels.Options<ReaderTransport>());
            for (int i = 0; i < TransportOptions.Count; i++)
            {
                if (string.Equals(TransportOptions[i].Value, config.TransportValue.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    _transportInput = TransportOptions[i];
                    break;
                }
            }
            if (_transportInput == null && TransportOptions.Count > 0) _transportInput = TransportOptions[0];

            RefreshConnection();
        }

        /// <summary>连接方式下拉（每台设备可不同：TCP 客户端 / TCP 服务端 / 串口）。</summary>
        public ObservableCollection<SettingOption> TransportOptions { get; private set; }

        public ReaderConfig Config { get { return _config; } }

        public string Id { get { return _config.Id; } }

        /// <summary>生效的连接方式（草稿）。</summary>
        public ReaderTransport TransportValue
        {
            get
            {
                return _transportInput == null
                    ? ReaderTransport.TcpClient
                    : SettingEnums.Parse(_transportInput.Value, ReaderTransport.TcpClient);
            }
        }

        public SettingOption TransportInput
        {
            get { return _transportInput; }
            set
            {
                if (!Set(ref _transportInput, value)) return;
                RaiseAll(nameof(TransportValue), nameof(IsTcpTransport), nameof(IsTcpClient),
                    nameof(IsSerialTransport), nameof(IpAutomationName), nameof(PortAutomationName),
                    nameof(SerialPortAutomationName), nameof(BaudRateAutomationName));
                NotifyEdited();
            }
        }

        /// <summary>TCP 客户端 / 服务端（IP + 端口）；串口模式为 false。</summary>
        public bool IsTcpTransport { get { return TransportValue != ReaderTransport.Serial; } }

        public bool IsTcpClient { get { return TransportValue == ReaderTransport.TcpClient; } }

        public bool IsSerialTransport { get { return TransportValue == ReaderTransport.Serial; } }

        public string SerialPortInput
        {
            get { return _serialPortInput; }
            set
            {
                if (!Set(ref _serialPortInput, value)) return;
                NotifyEdited();
            }
        }

        public string BaudRateInput
        {
            get { return _baudRateInput; }
            set
            {
                if (!Set(ref _baudRateInput, value)) return;
                NotifyEdited();
            }
        }

        /// <summary>设备地址草稿（空 = 用全局地址）。</summary>
        public string AddressInput
        {
            get { return _addressInput; }
            set
            {
                if (!Set(ref _addressInput, value)) return;
                NotifyEdited();
            }
        }

        /// <summary>显示名（草稿优先，空则回落内部 Id）。</summary>
        public string DisplayName
        {
            get
            {
                string name = (_nameInput ?? "").Trim();
                return name.Length == 0 ? Id : name;
            }
        }

        public string NameInput
        {
            get { return _nameInput; }
            set
            {
                if (!Set(ref _nameInput, value)) return;
                ClearNameError();
                RaiseAll(nameof(DisplayName), nameof(DetailAutomationName),
                         nameof(MoveUpAutomationName), nameof(MoveDownAutomationName),
                         nameof(NameAutomationName), nameof(LocationAutomationName),
                         nameof(IpAutomationName), nameof(PortAutomationName));
                NotifyEdited();
            }
        }

        public string LocationInput
        {
            get { return _locationInput; }
            set
            {
                if (!Set(ref _locationInput, value)) return;
                ClearNameError();
                NotifyEdited();
            }
        }

        public string IpInput
        {
            get { return _ipInput; }
            set
            {
                if (!Set(ref _ipInput, value)) return;
                ClearIpError();
                NotifyEdited();
            }
        }

        public string PortInput
        {
            get { return _portInput; }
            set
            {
                if (!Set(ref _portInput, value)) return;
                ClearPortError();
                NotifyEdited();
            }
        }

        public string NameError { get { return _nameError; } }
        public bool HasNameError { get { return !string.IsNullOrEmpty(_nameError); } }
        public string IpError { get { return _ipError; } }
        public bool HasIpError { get { return !string.IsNullOrEmpty(_ipError); } }
        public string PortError { get { return _portError; } }
        public bool HasPortError { get { return !string.IsNullOrEmpty(_portError); } }

        /// <summary>草稿是否与已保存配置不同。</summary>
        public bool IsDirty
        {
            get
            {
                if (!Same(_nameInput, _config.Name)) return true;
                if (!Same(_locationInput, _config.Location)) return true;
                if (!Same(_ipInput, _config.Ip)) return true;
                if (!Same(_serialPortInput, _config.SerialPort)) return true;
                if (!string.Equals((_baudRateInput ?? "").Trim(), _config.BaudRate.ToString(), StringComparison.Ordinal)) return true;
                if (!string.Equals((_addressInput ?? "").Trim(), _config.Address >= 0 ? _config.Address.ToString() : "", StringComparison.Ordinal)) return true;
                if (!string.Equals(TransportValue.ToString(), _config.TransportValue.ToString(), StringComparison.Ordinal)) return true;
                return !string.Equals((_portInput ?? "").Trim(),
                                      _config.Port.ToString(), StringComparison.Ordinal);
            }
        }

        /// <summary>地址、端口、连接方式或串口参数变了（保存时需要重建连接）。</summary>
        public bool ConnectionChanged
        {
            get
            {
                if (!string.Equals(TransportValue.ToString(), _config.TransportValue.ToString(), StringComparison.Ordinal)) return true;
                if (!Same(_ipInput, _config.Ip)) return true;
                if (!Same(_serialPortInput, _config.SerialPort)) return true;

                int port;
                if (!int.TryParse((_portInput ?? "").Trim(), out port) || port != _config.Port) return true;

                int baud;
                if (!int.TryParse((_baudRateInput ?? "").Trim(), out baud) || baud != _config.BaudRate) return true;

                int address;
                int draftAddress = int.TryParse((_addressInput ?? "").Trim(), out address) ? address : -1;
                return draftAddress != _config.Address;
            }
        }

        /// <summary>
        /// "详情"按钮的无障碍名称（带设备名，保证每行唯一）。
        /// <para>
        /// 【为什么需要】6 行的按钮都叫"详情"，无障碍树里是 6 个同名节点，
        /// 屏幕阅读器用户和自动化工具都无法区分要点哪一行。
        /// </para>
        /// </summary>
        public string DetailAutomationName { get { return Loc.F("详情：{0}", DisplayName); } }

        public string MoveUpAutomationName { get { return Loc.F("上移：{0}", DisplayName); } }

        public string MoveDownAutomationName { get { return Loc.F("下移：{0}", DisplayName); } }

        /// <summary>行内输入框的无障碍名（带设备名，保证每行唯一）。</summary>
        public string NameAutomationName { get { return Loc.F("{0} 名称", DisplayName); } }

        public string LocationAutomationName { get { return Loc.F("{0} 位置", DisplayName); } }

        public string IpAutomationName { get { return IsTcpClient ? Loc.F("{0} IP 地址", DisplayName) : Loc.F("{0} 来源 IP", DisplayName); } }

        public string PortAutomationName { get { return IsTcpClient ? Loc.F("{0} 端口", DisplayName) : Loc.F("{0} 监听端口", DisplayName); } }

        public string SerialPortAutomationName { get { return Loc.F("{0} 串口", DisplayName); } }

        public string BaudRateAutomationName { get { return Loc.F("{0} 波特率", DisplayName); } }

        public string TransportAutomationName { get { return Loc.F("{0} 连接方式", DisplayName); } }

        /// <summary>是否启用（停用的设备显示"已停用"）。</summary>
        public bool Enabled { get { return _config.Enabled; } }

        public bool IsConnected
        {
            get { return _isConnected; }
            private set { if (Set(ref _isConnected, value)) RaiseAll(nameof(StatusText), nameof(StatusTone)); }
        }

        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>状态胶囊语义色：停用=Plain、在线=Ok、断线=Ng（ChipPresenter.Tone）。</summary>
        public string StatusTone
        {
            get
            {
                if (!Config.Enabled) return "Plain";
                return _isConnected ? "Ok" : "Ng";
            }
        }

        /// <summary>断线行整行淡红（Docs/07「保留的」第 1 条）由 XAML DataTrigger 绑定 IsConnected 实现，
        /// 不要在 VM 里返回画刷快照（换肤不会跟着变）。</summary>
        public bool CanMoveUp
        {
            get { return _canMoveUp; }
        }

        public bool CanMoveDown
        {
            get { return _canMoveDown; }
        }

        internal void SetMoveState(bool canUp, bool canDown)
        {
            if (_canMoveUp != canUp) { _canMoveUp = canUp; Raise(nameof(CanMoveUp)); }
            if (_canMoveDown != canDown) { _canMoveDown = canDown; Raise(nameof(CanMoveDown)); }
        }

        /// <summary>
        /// 整表校验本行；返回 null = 通过，否则返回给状态条显示的错误文案。
        /// 校验失败同时把错误挂到对应输入框（红框 + ToolTip）。
        /// </summary>
        public string Validate()
        {
            SetNameError(null);
            SetIpError(null);
            SetPortError(null);

            string name = (_nameInput ?? "").Trim();
            if (name.Length == 0) { SetNameError(Loc.T("名称不能为空")); return _nameError; }
            if (name.Length > 20) { SetNameError(Loc.T("名称最多 20 个字符")); return _nameError; }

            string location = (_locationInput ?? "").Trim();
            if (location.Length > 20) { SetNameError(Loc.T("位置说明最多 20 个字符")); return _nameError; }

            if (IsTcpTransport)
            {
                string ip = (_ipInput ?? "").Trim();

                if (IsTcpClient)
                {
                    IPAddress address;
                    if (!IPAddress.TryParse(ip, out address))
                    {
                        SetIpError(Loc.T("IP 地址格式不正确"));
                        return _ipError;
                    }
                }
                else if (ip.Length > 0)
                {
                    // 服务端模式的"来源 IP"可留空（不限制），填了就必须合法
                    IPAddress address;
                    if (!IPAddress.TryParse(ip, out address))
                    {
                        SetIpError(Loc.T("来源 IP 格式不正确，留空表示不限制"));
                        return _ipError;
                    }
                }

                int port;
                if (!int.TryParse((_portInput ?? "").Trim(), out port) || port < 1 || port > 65535)
                {
                    SetPortError(Loc.T("端口必须是 1~65535"));
                    return _portError;
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_serialPortInput))
                {
                    SetPortError(Loc.T("串口名不能为空，例如 COM3"));
                    return _portError;
                }

                int baud;
                if (!int.TryParse((_baudRateInput ?? "").Trim(), out baud) || baud < 300)
                {
                    SetPortError(Loc.T("波特率必须是 300 以上的整数"));
                    return _portError;
                }
            }

            string addressText = (_addressInput ?? "").Trim();
            if (addressText.Length > 0)
            {
                int address;
                if (!int.TryParse(addressText, out address) || address < 0 || address > 254)
                {
                    SetNameError(Loc.T("设备地址必须是 0~254（留空 = 用全局地址）"));
                    return _nameError;
                }
            }

            return null;
        }

        /// <summary>把草稿写回配置对象（调用前必须先 Validate 通过）。</summary>
        public void ApplyToConfig()
        {
            _config.Name = (_nameInput ?? "").Trim();
            _config.Location = (_locationInput ?? "").Trim();
            _config.Transport = TransportValue.ToString();
            _config.Ip = (_ipInput ?? "").Trim();

            int port;
            _config.Port = int.TryParse((_portInput ?? "").Trim(), out port) && port >= 1 && port <= 65535
                ? port
                : 4001;

            _config.SerialPort = string.IsNullOrWhiteSpace(_serialPortInput) ? "COM1" : _serialPortInput.Trim();

            int baud;
            _config.BaudRate = int.TryParse((_baudRateInput ?? "").Trim(), out baud) && baud >= 300 ? baud : 115200;

            int address;
            _config.Address = int.TryParse((_addressInput ?? "").Trim(), out address) && address >= 0 && address <= 254
                ? address
                : -1;
        }

        public void RefreshConnection()
        {
            if (!Config.Enabled)
            {
                IsConnected = false;
                StatusText = Loc.T("已停用");
                return;
            }

            var client = _host.FindReaderClient(Config.Id);
            IsConnected = client != null && client.IsConnected;

            if (IsConnected)
            {
                StatusText = Loc.T("已连接");
            }
            else
            {
                int fails = _host.Monitor == null ? 0 : _host.Monitor.GetFailCount(Config.Id);
                StatusText = fails > 0 ? Loc.T("断线重连中") : Loc.T("未连接");
            }
        }

        private void NotifyEdited()
        {
            Raise(nameof(IsDirty));
            if (_owner != null) _owner.OnRowEdited();
        }

        private void ClearNameError() { if (_nameError != null) SetNameError(null); }
        private void ClearIpError() { if (_ipError != null) SetIpError(null); }
        private void ClearPortError() { if (_portError != null) SetPortError(null); }

        private void SetNameError(string value)
        {
            if (string.Equals(_nameError, value, StringComparison.Ordinal)) return;
            _nameError = value;
            RaiseAll(nameof(NameError), nameof(HasNameError));
        }

        private void SetIpError(string value)
        {
            if (string.Equals(_ipError, value, StringComparison.Ordinal)) return;
            _ipError = value;
            RaiseAll(nameof(IpError), nameof(HasIpError));
        }

        private void SetPortError(string value)
        {
            if (string.Equals(_portError, value, StringComparison.Ordinal)) return;
            _portError = value;
            RaiseAll(nameof(PortError), nameof(HasPortError));
        }

        private static bool Same(string input, string configValue)
        {
            return string.Equals((input ?? "").Trim(), (configValue ?? "").Trim(),
                                 StringComparison.Ordinal);
        }
    }
}
