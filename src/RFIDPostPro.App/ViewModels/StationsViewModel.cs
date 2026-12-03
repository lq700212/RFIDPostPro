using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 工位映射页 VM（设计稿 page=stations）。
    ///
    /// <para>
    /// 【分组表而不是平表】Docs/07 §三之二：设备名从"每行重复 8 次"改成
    /// 分组行只出现一次（-87% 重复文本）。46 行数据用分组表才看得清。
    /// </para>
    ///
    /// <para>
    /// 【未映射必须标黄】Docs/07「保留的」第 3 条：不标黄会漏配。
    /// 漏配的后果是那个天线读到标签也报不出去（没工位号），
    /// 现场表现是"某段产线一直没数据"但设备灯是绿的，极难查。
    /// </para>
    ///
    /// <para>
    /// 【工位号显式列出，绝不推算】Docs/07 §4.3：旧版后期工位是
    /// 3,4,5,6,7,9,10,11,12（跳过 1、2、8）。按 1~N 循环会凭空多出 3 个
    /// 不存在的工位。
    /// </para>
    ///
    /// <para>
    /// 【内联编辑，不再开弹窗】原先改一个天线要先点"编辑映射"、在弹窗里选
    /// 设备/天线、再填工位号，48 个口逐个配要开 48 次弹窗。现在工位号与名称
    /// 直接是表格里的输入框：点一下就能改，回车/失焦即落盘，Esc 撤销。
    /// 弹窗已删除（MappingEditorDialog），不要加回来。
    /// </para>
    /// </summary>
    public class StationsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<StationGroupViewModel> Groups { get; private set; }

        private string _mappedText;
        private int _unmappedCount;

        public ICommand ValidateCommand { get; private set; }

        public StationsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Groups = new ObservableCollection<StationGroupViewModel>();

            ValidateCommand = new RelayCommand(Validate);

            Reload();
        }

        /// <summary>已映射 / 总天线（"已映射 46 / 48"）。</summary>
        public string MappedText
        {
            get { return _mappedText; }
            private set { Set(ref _mappedText, value); }
        }

        /// <summary>未映射天线数（>0 显示黄色提示）。</summary>
        public int UnmappedCount
        {
            get { return _unmappedCount; }
            private set
            {
                if (!Set(ref _unmappedCount, value)) return;
                Raise(nameof(HasUnmapped));
                Raise(nameof(AllMapped));
            }
        }

        public bool HasUnmapped
        {
            get { return _unmappedCount > 0; }
        }

        /// <summary>全部天线都已映射（顶部"全部启用"标签用）。</summary>
        public bool AllMapped
        {
            get { return _unmappedCount == 0; }
        }

        public bool IsEmpty
        {
            get { return Groups.Count == 0; }
        }

        /// <summary>有映射分组（内容区显示条件；IsEmpty 的反面不能直接给 Visibility）。</summary>
        public bool HasGroups
        {
            get { return Groups.Count > 0; }
        }

        /// <summary>
        /// 是否有权编辑映射：只有最高权限（dev）能改。
        /// <para>
        /// 页面入口（设置菜单、主页链接）对非 dev 已隐藏，跳转也拦了；
        /// 这里再兜一层，避免从代码路径或快捷键绕过入口直接写配置。
        /// </para>
        /// </summary>
        public bool CanEdit
        {
            get { return _main != null && _main.IsDeveloper; }
        }

        /// <summary>从配置重建分组表（设备增删/设置页保存后调用）。</summary>
        public void Reload()
        {
            Groups.Clear();

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null) continue;

                    Groups.Add(new StationGroupViewModel(cfg, _host, this));
                }
            }

            RefreshSummary();
            Raise(nameof(IsEmpty));
            Raise(nameof(HasGroups));
        }

        /// <summary>
        /// 某行的工位号变了：只刷新计数，不重建行。
        /// <para>
        /// 【为什么不 Reload】Reload 会丢掉所有行对象，正在编辑的单元格会被
        /// 直接销毁（焦点消失、输入中断）。内联编辑必须保留行实例。
        /// </para>
        /// </summary>
        internal void OnRowMappingChanged()
        {
            for (int i = 0; i < Groups.Count; i++)
                Groups[i].RefreshCount();

            RefreshSummary();

            // 主页工位轨道显示"每个工位几个天线"，映射变了要跟上。
            if (_main != null && _main.Overview != null)
                _main.Overview.ReloadStations();
        }

        /// <summary>
        /// 工位名称变了：同一工位号可能被多个天线引用，所有行都要重读名称。
        /// </summary>
        internal void OnStationNameChanged()
        {
            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                for (int r = 0; r < group.Rows.Count; r++)
                    group.Rows[r].RefreshStationName();
            }

            if (_main != null && _main.Overview != null)
                _main.Overview.ReloadStations();
        }

        /// <summary>重算"已映射 X / Y"与顶部未映射提示。</summary>
        private void RefreshSummary()
        {
            int mapped = 0;
            int total = 0;

            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                for (int r = 0; r < group.Rows.Count; r++)
                {
                    total++;
                    if (group.Rows[r].IsMapped) mapped++;
                }
            }

            UnmappedCount = total - mapped;
            MappedText = "已映射 " + mapped + " / " + total;
        }

        private void Validate()
        {
            // 校验：统计未映射 + 重复映射（同一工位被太多天线覆盖不一定是错，
            // 但同一设备内两个天线映到同一工位通常是配错了）
            int unmapped = 0;
            int duplicate = 0;
            string detail = "";

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null || cfg.Antennas == null) continue;

                    Dictionary<string, int> seen = new Dictionary<string, int>();

                    for (int a = 0; a < cfg.Antennas.Count; a++)
                    {
                        AntennaMapping m = cfg.Antennas[a];
                        if (m == null) continue;

                        if (!m.IsMapped)
                        {
                            unmapped++;
                            continue;
                        }

                        int n;
                        if (seen.TryGetValue(m.StationId, out n))
                        {
                            seen[m.StationId] = n + 1;
                        }
                        else
                        {
                            seen[m.StationId] = 1;
                        }
                    }

                    foreach (var kv in seen)
                    {
                        if (kv.Value > 1)
                        {
                            duplicate++;
                            detail += "\n· " + cfg.Name + " 有 " + kv.Value + " 个天线都映射到工位 " + kv.Key;
                        }
                    }
                }
            }

            string message;
            if (unmapped == 0 && duplicate == 0)
                message = "映射校验通过：所有天线都已配置工位，没有重复映射。";
            else
                message = "映射校验结果：\n· 未映射天线 " + unmapped + " 个"
                        + (duplicate > 0 ? "\n· 同设备重复映射 " + duplicate + " 处" + detail : "")
                        + "\n\n未映射的天线读到标签也不会上报（没有工位号）。";

            DialogService.ShowMessage("映射校验", message);
            _main.Logs.AppendNotice("工位映射校验完成：未映射 " + unmapped + " 个");
        }
    }

    /// <summary>按设备分组的映射表。</summary>
    public class StationGroupViewModel : ViewModelBase
    {
        private string _countText;
        private bool _hasUnmapped;

        public StationGroupViewModel(ReaderConfig config, AppHost host, StationsViewModel owner)
        {
            DeviceName = config.Name;
            Rows = new ObservableCollection<MappingRowViewModel>();

            if (config.Antennas == null)
                config.Antennas = new List<AntennaMapping>();

            // 确保 0~7 每个物理口都有一行。配置里可能只存了部分口，
            // 或 index 不连续（旧配置迁移过来时会出现），按口号补齐才不会漏行。
            for (int a = 0; a < 8; a++)
            {
                if (config.FindAntenna(a) == null)
                    config.Antennas.Add(new AntennaMapping(config.Id, a, "", false));
            }

            for (int a = 0; a < 8; a++)
            {
                AntennaMapping m = config.FindAntenna(a);
                if (m == null) continue;

                Rows.Add(new MappingRowViewModel(m, config.Name, host, owner));
            }

            RefreshCount();
        }

        public string DeviceName { get; private set; }

        public ObservableCollection<MappingRowViewModel> Rows { get; private set; }

        /// <summary>映射计数（"8/8"）。</summary>
        public string CountText
        {
            get { return _countText; }
            private set { Set(ref _countText, value); }
        }

        /// <summary>该设备是否有未映射天线（计数标黄）。</summary>
        public bool HasUnmapped
        {
            get { return _hasUnmapped; }
            private set { Set(ref _hasUnmapped, value); }
        }

        /// <summary>重算本设备的映射计数（行内编辑工位号后调用）。</summary>
        public void RefreshCount()
        {
            int mapped = 0;
            for (int i = 0; i < Rows.Count; i++)
                if (Rows[i].IsMapped) mapped++;

            CountText = mapped + "/" + Rows.Count;
            HasUnmapped = mapped < Rows.Count;
        }
    }

    /// <summary>
    /// 映射表的一行（一个天线）。
    ///
    /// <para>
    /// 【编辑值是草稿，提交才写配置】StationIdInput / StationNameInput 是
    /// 输入框绑定的草稿值；CommitStationId / CommitStationName 在回车或失焦时
    /// 才校验并写入 AntennaMapping / Station。这样输入中途不会把半截工位号
    /// （比如 "00"）存进配置，也不会让未映射标黄闪烁。
    /// </para>
    /// </summary>
    public class MappingRowViewModel : ViewModelBase
    {
        private readonly AntennaMapping _mapping;
        private readonly AppHost _host;
        private readonly StationsViewModel _owner;
        private readonly string _deviceName;

        private string _stationIdInput;
        private string _stationNameInput;
        private string _stationIdError;
        private bool _enabled;

        public MappingRowViewModel(AntennaMapping mapping, string deviceName, AppHost host, StationsViewModel owner)
        {
            _mapping = mapping;
            _deviceName = deviceName ?? "";
            _host = host;
            _owner = owner;

            _stationIdInput = mapping.StationId ?? "";
            _stationNameInput = FindStationName(mapping.StationId);
            _enabled = mapping.Enabled;
        }

        public int AntennaIndex { get { return _mapping.Index; } }

        public string AntennaText { get { return _mapping.Index.ToString(); } }

        /// <summary>
        /// 单元格的无障碍名（"设备一 天线 0 工位号"）。
        /// <para>
        /// 【为什么必须带行标识】48 行 × 2 个输入框的默认无障碍名都是 ToolTip 文本，
        /// 自动化工具（含截图/回归脚本）无法唯一定位，读屏也只能听到一串"点击直接编辑"。
        /// </para>
        /// </summary>
        public string StationIdAutomationName
        {
            get { return _deviceName + " 天线 " + _mapping.Index + " 工位号"; }
        }

        public string StationNameAutomationName
        {
            get { return _deviceName + " 天线 " + _mapping.Index + " 工位名称"; }
        }

        /// <summary>工位号输入框的草稿值（点单元格直接改）。</summary>
        public string StationIdInput
        {
            get { return _stationIdInput; }
            set
            {
                if (!Set(ref _stationIdInput, value)) return;

                // 用户一开始改就清掉上次的错误标记，避免红框一直挂着。
                if (!string.IsNullOrEmpty(_stationIdError))
                {
                    _stationIdError = null;
                    RaiseAll(nameof(StationIdError), nameof(HasStationIdError));
                }
            }
        }

        /// <summary>工位名称输入框的草稿值。</summary>
        public string StationNameInput
        {
            get { return _stationNameInput; }
            set { Set(ref _stationNameInput, value); }
        }

        /// <summary>工位号校验错误（非空时输入框标红并显示 ToolTip）。</summary>
        public string StationIdError
        {
            get { return _stationIdError; }
            private set
            {
                if (!Set(ref _stationIdError, value)) return;
                Raise(nameof(HasStationIdError));
            }
        }

        public bool HasStationIdError
        {
            get { return !string.IsNullOrEmpty(_stationIdError); }
        }

        /// <summary>是否已映射（未映射行标黄）。</summary>
        public bool IsMapped
        {
            get { return _mapping.IsMapped; }
        }

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (!CanEdit())
                {
                    // 非 dev 误入页面时不允许改配置：通知一次让开关回弹。
                    Raise(nameof(Enabled));
                    return;
                }

                if (!Set(ref _enabled, value)) return;
                _mapping.Enabled = value;

                // 设计稿工位页没有"保存"按钮：开关即生效。
                // 只落盘配置、不重建连接（轮询器每次取 ShouldPollAntenna 时读的是同一份配置）。
                _host.SaveConfigOnly();
            }
        }

        /// <summary>
        /// 提交工位号：4 位数字 = 建立映射；空 = 取消映射；其他保留输入并标红。
        /// 由视图在回车/失焦时调用。
        /// </summary>
        public void CommitStationId()
        {
            if (!CanEdit())
            {
                RevertStationId();
                return;
            }

            string raw = (_stationIdInput ?? "").Trim();
            string current = _mapping.StationId ?? "";

            if (string.Equals(raw, current, StringComparison.Ordinal))
            {
                // 没改（回车提交后紧跟着失焦会再进来一次），不重复落盘。
                StationIdError = null;
                return;
            }

            if (raw.Length == 0)
            {
                // 清空 = 取消映射：行变黄，轮询器随即跳过这个口。
                ApplyStationId("");
                return;
            }

            if (raw.Length != 4 || !IsAllDigits(raw))
            {
                StationIdError = "工位号必须是 4 位数字，例如 0012";
                return;
            }

            ApplyStationId(raw);
        }

        /// <summary>Esc：放弃本次输入，恢复配置里的值。</summary>
        public void RevertStationId()
        {
            _stationIdInput = _mapping.StationId ?? "";
            StationIdError = null;
            Raise(nameof(StationIdInput));
        }

        /// <summary>
        /// 提交工位名称：写入工位表（同名工位号共享一个名称）。
        /// 工位表是主页工位轨道的来源，所以空名称也允许（界面只显示编号）。
        /// </summary>
        public void CommitStationName()
        {
            if (!CanEdit())
            {
                RevertStationName();
                return;
            }

            string raw = (_stationNameInput ?? "").Trim();

            if (!IsMapped)
            {
                // 未映射行名称框是禁用的，正常走不到这里。
                _stationNameInput = "";
                Raise(nameof(StationNameInput));
                return;
            }

            if (_host.Settings == null) return;
            if (_host.Settings.Stations == null)
                _host.Settings.Stations = new List<Station>();

            Station station = FindStation(_mapping.StationId);

            if (station == null)
            {
                if (raw.Length == 0) return;

                _host.Settings.Stations.Add(
                    new Station(_mapping.StationId, raw, NextStationSortOrder()));
            }
            else
            {
                if (string.Equals(station.DisplayName ?? "", raw, StringComparison.Ordinal)) return;
                station.DisplayName = raw;
            }

            _stationNameInput = raw;
            Raise(nameof(StationNameInput));

            _host.SaveConfigOnly();
            if (_owner != null) _owner.OnStationNameChanged();
        }

        /// <summary>Esc：放弃本次名称输入。</summary>
        public void RevertStationName()
        {
            _stationNameInput = FindStationName(_mapping.StationId);
            Raise(nameof(StationNameInput));
        }

        /// <summary>工位表被别的行改过之后，重读本行显示名。</summary>
        public void RefreshStationName()
        {
            string name = FindStationName(_mapping.StationId);
            if (string.Equals(_stationNameInput ?? "", name, StringComparison.Ordinal)) return;

            _stationNameInput = name;
            Raise(nameof(StationNameInput));
        }

        private void ApplyStationId(string stationId)
        {
            _mapping.StationId = stationId;

            _stationIdInput = stationId;
            _stationNameInput = FindStationName(stationId);
            _stationIdError = null;

            RaiseAll(nameof(StationIdInput), nameof(StationNameInput),
                     nameof(IsMapped), nameof(StationIdError), nameof(HasStationIdError));

            // 与"启用"开关同一口径：只落盘，不重建连接。
            _host.SaveConfigOnly();

            if (_owner != null) _owner.OnRowMappingChanged();
        }

        private bool CanEdit()
        {
            return _owner != null && _owner.CanEdit;
        }

        private static bool IsAllDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }
            return true;
        }

        private string FindStationName(string stationId)
        {
            Station station = FindStation(stationId);
            return station == null ? "" : (station.DisplayName ?? "");
        }

        private Station FindStation(string stationId)
        {
            if (string.IsNullOrWhiteSpace(stationId)) return null;
            if (_host.Settings == null || _host.Settings.Stations == null) return null;

            for (int i = 0; i < _host.Settings.Stations.Count; i++)
            {
                Station s = _host.Settings.Stations[i];
                if (s != null && string.Equals(s.StationId, stationId, StringComparison.Ordinal))
                    return s;
            }
            return null;
        }

        private int NextStationSortOrder()
        {
            int max = -1;
            if (_host.Settings == null || _host.Settings.Stations == null) return 0;

            for (int i = 0; i < _host.Settings.Stations.Count; i++)
            {
                Station s = _host.Settings.Stations[i];
                if (s != null && s.SortOrder > max) max = s.SortOrder;
            }
            return max + 1;
        }
    }
}
