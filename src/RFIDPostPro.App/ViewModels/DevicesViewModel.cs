using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 设备与通讯页 VM（设计稿 page=devices）。
    ///
    /// <para>
    /// 【设计稿的减法】Docs/07 §三之二：设备表从 7 列砍到 5 列
    /// （状态点 / 名称 / 地址 / 状态 / 详情），天线配置全部移进"设备详情"弹窗。
    /// 理由：天线 8 格挤在列表里既看不清也点不准，而且列表是"看"的、详情是"配"的，
    /// 混在一起两边都做不好。
    /// </para>
    ///
    /// <para>
    /// 【断线行整行淡红】Docs/07 §三之二「保留的」第 1 条：
    /// 不标红操作员会以为在正常采集。这是"删了会做错"的元素。
    /// </para>
    /// </summary>
    public class DevicesViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<DeviceRowViewModel> Devices { get; private set; }

        private string _headerSubText;
        private DeviceRowViewModel _selectedDevice;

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

        public DevicesViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Devices = new ObservableCollection<DeviceRowViewModel>();

            AddDeviceCommand = new RelayCommand(AddDevice);
            ReconnectAllCommand = new RelayCommand(ReconnectAll);
            ShowDetailCommand = new RelayCommand(p => ShowDetail(p as DeviceRowViewModel));

            host.ReaderStateChanged += (s, e) => UiInvoke(RefreshConnectionStates);

            Reload();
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
                    Devices.Add(new DeviceRowViewModel(cfg, _host));
                }
            }

            // 通讯参数回显（只读，改值去设置页）
            if (_host.Settings != null)
            {
                ConnectTimeoutText = _host.Settings.Reader.ConnectTimeoutMs + " ms";
                ReadTimeoutText = _host.Settings.Reader.ReadTimeoutMs + " ms";
                PollIntervalText = _host.Settings.Reader.PollIntervalMs + " ms";
                ChecksumText = _host.Settings.Reader.Checksum + " · 未确认";
                DedupWindowText = _host.Settings.Business.DedupWindowSeconds + " s";
                ResendIntervalText = _host.Settings.Business.ResendIntervalSeconds + " s";
                ResendTimesText = _host.Settings.Business.ResendMaxTimes.ToString();
                MaxPendingText = _host.Settings.Queue.MaxPending.ToString();

                RaiseAll(nameof(ConnectTimeoutText), nameof(ReadTimeoutText),
                    nameof(PollIntervalText), nameof(ChecksumText), nameof(DedupWindowText),
                    nameof(ResendIntervalText), nameof(ResendTimesText), nameof(MaxPendingText));
            }

            RefreshConnectionStates();
            Raise(nameof(IsEmpty));
            Raise(nameof(HasReaders));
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

            HeaderSubText = Devices.Count + " 台 · " + online + " 在线";
        }

        private void AddDevice()
        {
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
        }

        private void ShowDetail(DeviceRowViewModel row)
        {
            if (row == null) return;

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
            _main.Logs.AppendNotice("已请求全部设备立即重连");
        }
    }

    /// <summary>设备列表的一行。</summary>
    public class DeviceRowViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private bool _isConnected;
        private string _statusText = "未连接";

        public DeviceRowViewModel(ReaderConfig config, AppHost host)
        {
            Config = config;
            _host = host;
            RefreshConnection();
        }

        public ReaderConfig Config { get; private set; }

        public string Id { get { return Config.Id; } }

        public string Name { get { return Config.Name; } }

        public string Location { get { return Config.Location; } }

        public string AddressText { get { return Config.AddressText; } }

        /// <summary>
        /// "详情"按钮的无障碍名称（带设备名，保证每行唯一）。
        /// <para>
        /// 【为什么需要】目检时发现 6 行的按钮都叫"详情"，无障碍树里是 6 个同名节点，
        /// 屏幕阅读器用户和自动化工具都无法区分要点哪一行。
        /// 给每行拼上设备名后变成"详情：设备一"，既唯一又更好读。
        /// </para>
        /// </summary>
        public string DetailAutomationName
        {
            get { return "详情：" + (string.IsNullOrWhiteSpace(Name) ? Id : Name); }
        }

        /// <summary>是否启用（停用的设备显示"已停用"）。</summary>
        public bool Enabled { get { return Config.Enabled; } }

        public bool IsConnected
        {
            get { return _isConnected; }
            private set { if (Set(ref _isConnected, value)) RaiseAll(nameof(StatusText), nameof(StatusTone), nameof(RowBackground), nameof(NameBrush)); }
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

        /// <summary>断线行整行淡红（Docs/07「保留的」第 1 条）。</summary>
        public Brush RowBackground
        {
            get
            {
                if (!Config.Enabled) return null;
                return _isConnected ? null : ThemeService.GetBrush("NgDimBrush");
            }
        }

        /// <summary>断线设备名标红。</summary>
        public Brush NameBrush
        {
            get
            {
                if (!Config.Enabled) return ThemeService.GetBrush("MutedBrush");
                return _isConnected ? ThemeService.GetBrush("FgBrush") : ThemeService.GetBrush("NgBrush");
            }
        }

        public void RefreshConnection()
        {
            if (!Config.Enabled)
            {
                IsConnected = false;
                StatusText = "已停用";
                return;
            }

            var client = _host.FindReaderClient(Config.Id);
            IsConnected = client != null && client.IsConnected;

            if (IsConnected)
            {
                StatusText = "已连接";
            }
            else
            {
                int fails = _host.Monitor == null ? 0 : _host.Monitor.GetFailCount(Config.Id);
                StatusText = fails > 0 ? "断线重连中" : "未连接";
            }
        }
    }
}
