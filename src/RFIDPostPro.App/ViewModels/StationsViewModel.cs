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
    /// 【内联编辑 + 显式保存】原先改一个天线要先点"编辑映射"、在弹窗里选
    /// 设备/天线、再填工位号，48 个口逐个配要开 48 次弹窗。现在工位号与名称
    /// 直接是表格里的输入框；但输入只改草稿，点「保存修改」才写配置并落盘。
    /// 现场工程师可以先把整段产线配完、回头核对一遍再一次性生效，避免半截
    /// 映射被轮询器读到（配错一个工位号会让标签报错工位）。
    /// 弹窗已删除（MappingEditorDialog），不要加回来。
    /// </para>
    /// </summary>
    public class StationsViewModel : ViewModelBase
    {
        private const string DefaultStatusText =
            "点击工位号或名称直接编辑，改完点「保存修改」生效 · 未映射的天线读到标签也不会上报";

        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<StationGroupViewModel> Groups { get; private set; }

        private string _mappedText;
        private int _unmappedCount;
        private string _statusText = DefaultStatusText;
        private string _statusTone = "Plain";

        public ICommand ValidateCommand { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand RevertCommand { get; private set; }

        public StationsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Groups = new ObservableCollection<StationGroupViewModel>();

            ValidateCommand = new RelayCommand(Validate);
            SaveCommand = new RelayCommand(Save);
            RevertCommand = new RelayCommand(Revert);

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

        /// <summary>全部天线都已映射（顶部"全部已映射"标签用；空口可能停用，不代表全部启用）。</summary>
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

        /// <summary>是否有未保存的修改（工位号 / 名称 / 启用开关任一变化）。</summary>
        public bool HasUnsavedChanges
        {
            get
            {
                for (int i = 0; i < Groups.Count; i++)
                {
                    StationGroupViewModel group = Groups[i];
                    for (int r = 0; r < group.Rows.Count; r++)
                    {
                        if (group.Rows[r].IsDirty) return true;
                    }
                }
                return false;
            }
        }

        /// <summary>保存按钮可用条件：有编辑权限且确有改动。</summary>
        public bool CanSave
        {
            get { return CanEdit && HasUnsavedChanges; }
        }

        /// <summary>底部状态提示（默认说明 / 有未保存修改 / 校验错误 / 已保存）。</summary>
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

                    Groups.Add(new StationGroupViewModel(cfg, this));
                }
            }

            RefreshSummary();
            Raise(nameof(IsEmpty));
            Raise(nameof(HasGroups));
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(CanSave));

            SetStatus(DefaultStatusText, "Plain");
        }

        /// <summary>
        /// 某行草稿变化：刷新分组计数与顶部摘要，并更新脏标记。
        /// <para>
        /// 【为什么不 Reload】Reload 会丢掉所有行对象，正在编辑的单元格会被
        /// 直接销毁（焦点消失、输入中断）。内联编辑必须保留行实例。
        /// </para>
        /// </summary>
        internal void OnRowEdited()
        {
            for (int i = 0; i < Groups.Count; i++)
                Groups[i].RefreshCount();

            RefreshSummary();

            bool dirty = HasUnsavedChanges;
            Raise(nameof(HasUnsavedChanges));
            Raise(nameof(CanSave));

            SetStatus(dirty ? "有未保存的修改" : DefaultStatusText,
                      dirty ? "Warn" : "Plain");
        }

        /// <summary>
        /// 查工位名称：优先取其他行的草稿（同一工位号刚在别的行填过名称时，
        /// 这里要能立刻带出来），再查已保存的工位表。
        /// </summary>
        internal string FindDraftStationName(string stationId, MappingRowViewModel exclude)
        {
            if (string.IsNullOrWhiteSpace(stationId)) return "";

            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                for (int r = 0; r < group.Rows.Count; r++)
                {
                    MappingRowViewModel row = group.Rows[r];
                    if (ReferenceEquals(row, exclude)) continue;
                    if (!string.Equals(row.StationIdDraft, stationId, StringComparison.Ordinal)) continue;

                    string name = row.StationNameDraft;
                    if (name.Length > 0) return name;
                }
            }

            return FindStationName(stationId);
        }

        /// <summary>查已保存的工位名称（工位表是主页工位轨道的来源）。</summary>
        internal string FindStationName(string stationId)
        {
            Station station = FindStation(stationId);
            return station == null ? "" : (station.DisplayName ?? "");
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

        private void SetStatus(string text, string tone)
        {
            StatusText = text;
            StatusTone = tone;
        }

        /// <summary>
        /// 保存：整表校验 → 写配置 → 落盘 → 重建行。
        /// 映射变化不影响 socket 连接，用 SaveConfigOnly 而不是 SaveAndApply
        /// （不重启轮询、不重连 6 台设备，轮询器每次取天线时读的是同一份配置）。
        /// </summary>
        private void Save()
        {
            if (!CanEdit) return;

            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                for (int r = 0; r < group.Rows.Count; r++)
                {
                    string error = group.Rows[r].Validate();
                    if (!string.IsNullOrEmpty(error))
                    {
                        SetStatus(group.DeviceName + " " + error, "Ng");
                        return;
                    }
                }
            }

            if (_host.Settings == null) return;
            if (_host.Settings.Stations == null)
                _host.Settings.Stations = new List<Station>();

            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                for (int r = 0; r < group.Rows.Count; r++)
                {
                    MappingRowViewModel row = group.Rows[r];
                    row.ApplyToConfig();

                    string stationId = row.StationIdDraft;
                    if (stationId.Length == 0) continue;

                    // 工位名称按工位号共享：同一工位号被多个天线引用时，
                    // 保存时按行顺序写入，最后一个非空名称生效（界面显示也是同一份）。
                    string name = row.StationNameDraft;
                    Station station = FindStation(stationId);

                    if (station == null)
                    {
                        if (name.Length > 0)
                            _host.Settings.Stations.Add(
                                new Station(stationId, name, NextStationSortOrder()));
                    }
                    else if (!string.Equals(station.DisplayName ?? "", name, StringComparison.Ordinal))
                    {
                        station.DisplayName = name;
                    }
                }
            }

            _host.SaveConfigOnly();

            // 保存后重建行：草稿全部转为"已保存值"，脏标记归零。
            Reload();

            if (_main != null && _main.Overview != null)
                _main.Overview.ReloadStations();

            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice("工位映射已保存");

            SetStatus("已保存，映射已生效", "Ok");
        }

        /// <summary>还原：丢弃所有草稿，重新按配置生成表格。</summary>
        private void Revert()
        {
            Reload();
        }

        /// <summary>
        /// 校验（草稿态）：未映射 + 工位号格式 + 同设备重复映射。
        /// 保存前先看一遍，避免配错工位号直接生效。
        /// </summary>
        private void Validate()
        {
            int unmapped = 0;
            int invalid = 0;
            int multiPoint = 0;
            string detail = "";

            for (int i = 0; i < Groups.Count; i++)
            {
                StationGroupViewModel group = Groups[i];
                Dictionary<string, List<MappingRowViewModel>> seen =
                    new Dictionary<string, List<MappingRowViewModel>>(StringComparer.Ordinal);

                for (int r = 0; r < group.Rows.Count; r++)
                {
                    MappingRowViewModel row = group.Rows[r];
                    string stationId = row.StationIdDraft;

                    if (stationId.Length == 0)
                    {
                        unmapped++;
                        continue;
                    }

                    if (stationId.Length != 4 || !IsAllDigits(stationId))
                    {
                        invalid++;
                        detail += "\n· " + group.DeviceName + " 天线 " + row.AntennaIndex
                                + " 工位号「" + stationId + "」不是 4 位数字";
                        continue;
                    }

                    List<MappingRowViewModel> list;
                    if (!seen.TryGetValue(stationId, out list))
                    {
                        list = new List<MappingRowViewModel>();
                        seen[stationId] = list;
                    }
                    list.Add(row);
                }

                // 【一站多点不是错误】现场一个工位可能接缓存位 + 人工位（或设备位），
                // 多个天线映射到同一工位是合法结构。这里只检查这些读点有没有填读点名——
                // 没有名字，排障时分不清是"缓存没读到"还是"人工没读到"。
                // 【重名允许】2026-12-09 逐口表里 23 号站两个读点都叫"缓存"（双缓存位），
                // 同名是现场真实结构，不能当配置错误拦下；行内还有天线口可区分。
                foreach (var kv in seen)
                {
                    if (kv.Value.Count <= 1) continue;

                    bool allNamed = true;
                    for (int k = 0; k < kv.Value.Count; k++)
                    {
                        if (kv.Value[k].PointNameDraft.Length == 0)
                        {
                            allNamed = false;
                            break;
                        }
                    }

                    if (!allNamed)
                    {
                        multiPoint++;
                        detail += "\n· " + group.DeviceName + " 有 " + kv.Value.Count
                                + " 个天线都映射到工位 " + kv.Key
                                + "，请给每个读点填读点名（如缓存/人工）";
                    }
                }
            }

            string message;
            if (unmapped == 0 && invalid == 0 && multiPoint == 0)
                message = "映射校验通过：所有天线都已配置工位，一站多点也都填了读点名。";
            else
                message = "映射校验结果：\n· 未映射天线 " + unmapped + " 个"
                        + (invalid > 0 ? "\n· 工位号格式错误 " + invalid + " 处" + detail : "")
                        + (multiPoint > 0 && invalid == 0
                            ? "\n· 同一工位多读点但读点名为空 " + multiPoint + " 处" + detail
                            : "")
                        + "\n\n未映射的天线读到标签也不会上报（没有工位号）；关闭「上报」的读点只采集、不生成记录。";

            DialogService.ShowMessage("映射校验", message);
            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice("工位映射校验完成：未映射 " + unmapped + " 个");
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

        private static bool IsAllDigits(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }
            return true;
        }
    }

    /// <summary>按设备分组的映射表。</summary>
    public class StationGroupViewModel : ViewModelBase
    {
        private string _countText;
        private bool _hasUnmapped;

        public StationGroupViewModel(ReaderConfig config, StationsViewModel owner)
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

                Rows.Add(new MappingRowViewModel(m, config.Name, owner));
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

        /// <summary>重算本设备的映射计数（按草稿判断，输入过程中标黄实时变化）。</summary>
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
    /// 【编辑值是草稿，点保存才写配置】StationIdInput / StationNameInput / Enabled
    /// 都是输入框绑定的草稿值；只有 StationsViewModel.Save 才校验并写入
    /// AntennaMapping / Station。这样输入中途不会把半截工位号（比如 "00"）
    /// 存进配置，也可以整段配完再一次性核对生效。
    /// </para>
    ///
    /// <para>
    /// 【标黄按草稿算】IsMapped 读的是草稿工位号，输入到 4 位数字立刻变"已映射"，
    /// 清空立刻变"未映射"。现场配线时这个即时反馈比保存后才变色有用。
    /// </para>
    /// </summary>
    public class MappingRowViewModel : ViewModelBase
    {
        private readonly AntennaMapping _mapping;
        private readonly StationsViewModel _owner;
        private readonly string _deviceName;

        private string _stationIdInput;
        private string _stationNameInput;
        private string _pointNameInput;
        private string _stationIdError;
        private bool _enabled;
        private bool _reportEnabled;

        /// <summary>名称是否被用户手动改过（改工位号时只在没手动改过时才自动带出名称）。</summary>
        private bool _nameEdited;

        public MappingRowViewModel(AntennaMapping mapping, string deviceName, StationsViewModel owner)
        {
            _mapping = mapping;
            _deviceName = deviceName ?? "";
            _owner = owner;

            _stationIdInput = mapping.StationId ?? "";
            _stationNameInput = owner.FindStationName(mapping.StationId);
            _pointNameInput = mapping.PointName ?? "";
            _enabled = mapping.Enabled;
            _reportEnabled = mapping.ReportEnabled;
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

        public string PointNameAutomationName
        {
            get { return _deviceName + " 天线 " + _mapping.Index + " 读点名称"; }
        }

        public string ReportAutomationName
        {
            get { return _deviceName + " 天线 " + _mapping.Index + " 是否上报"; }
        }

        public string EnabledAutomationName
        {
            get { return _deviceName + " 天线 " + _mapping.Index + " 是否启用"; }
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

                // 名称没被手动改过时跟着工位号走：改工位号等于换工位，
                // 名称应显示新工位已保存（或其他行草稿）的名称，而不是旧工位的。
                if (!_nameEdited)
                {
                    _stationNameInput = _owner == null
                        ? ""
                        : _owner.FindDraftStationName(StationIdDraft, this);
                    Raise(nameof(StationNameInput));
                }

                Raise(nameof(IsMapped));
                NotifyEdited();
            }
        }

        /// <summary>工位名称输入框的草稿值。</summary>
        public string StationNameInput
        {
            get { return _stationNameInput; }
            set
            {
                if (!Set(ref _stationNameInput, value)) return;
                _nameEdited = true;
                NotifyEdited();
            }
        }

        /// <summary>
        /// 读点名称草稿（如"缓存""人工""螺丝机"）。
        /// 只用于界面辨识与排障，不参与 MES 报文；同一个工位的多个读点靠它区分。
        /// </summary>
        public string PointNameInput
        {
            get { return _pointNameInput; }
            set
            {
                if (!Set(ref _pointNameInput, value)) return;
                NotifyEdited();
            }
        }

        /// <summary>
        /// 该读点是否上报。关闭 = 只轮询、只计数，不生成记录（缓存位兜底用）。
        /// 未映射时禁用（没有工位号，上报开关没有意义）。
        /// </summary>
        public bool ReportEnabled
        {
            get { return _reportEnabled; }
            set
            {
                if (!Set(ref _reportEnabled, value)) return;
                NotifyEdited();
            }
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

        /// <summary>是否已映射（按草稿判断，未映射行标黄）。</summary>
        public bool IsMapped
        {
            get { return IsValidStationId(StationIdDraft); }
        }

        /// <summary>草稿工位号（去空格）。保存时由 owner 收集。</summary>
        internal string StationIdDraft
        {
            get { return (_stationIdInput ?? "").Trim(); }
        }

        /// <summary>草稿工位名称（去空格）。保存时由 owner 收集。</summary>
        internal string StationNameDraft
        {
            get { return (_stationNameInput ?? "").Trim(); }
        }

        /// <summary>草稿读点名称（去空格）。保存时由 owner 收集。</summary>
        internal string PointNameDraft
        {
            get { return (_pointNameInput ?? "").Trim(); }
        }

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (!Set(ref _enabled, value)) return;
                NotifyEdited();
            }
        }

        /// <summary>草稿是否与已保存配置不同。</summary>
        public bool IsDirty
        {
            get
            {
                if (!string.Equals(StationIdDraft, _mapping.StationId ?? "", StringComparison.Ordinal))
                    return true;

                if (_enabled != _mapping.Enabled) return true;

                if (_reportEnabled != _mapping.ReportEnabled) return true;

                if (!string.Equals(PointNameDraft, _mapping.PointName ?? "", StringComparison.Ordinal))
                    return true;

                return !string.Equals(StationNameDraft,
                                      _owner == null ? "" : _owner.FindStationName(_mapping.StationId),
                                      StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// 校验本行草稿；返回 null = 通过，否则返回给状态条显示的文案。
        /// 空工位号 = 未映射，是合法状态（只是标黄提醒），不算错误。
        /// </summary>
        public string Validate()
        {
            StationIdError = null;

            string raw = StationIdDraft;
            if (raw.Length == 0) return null;

            if (raw.Length != 4 || !IsAllDigits(raw))
            {
                StationIdError = "工位号必须是 4 位数字，例如 0012";
                return "天线 " + _mapping.Index + "：" + StationIdError;
            }

            return null;
        }

        /// <summary>把草稿写回配置对象（调用前必须先 Validate 通过）。</summary>
        public void ApplyToConfig()
        {
            _mapping.StationId = StationIdDraft;
            _mapping.Enabled = _enabled;
            _mapping.PointName = PointNameDraft;
            _mapping.ReportEnabled = _reportEnabled;
        }

        /// <summary>Esc：放弃本次工位号输入，恢复配置里的值。</summary>
        public void RevertStationId()
        {
            _stationIdInput = _mapping.StationId ?? "";
            _stationNameInput = _owner == null ? "" : _owner.FindStationName(_mapping.StationId);
            _stationIdError = null;
            _nameEdited = false;

            RaiseAll(nameof(StationIdInput), nameof(StationNameInput), nameof(IsMapped),
                     nameof(StationIdError), nameof(HasStationIdError));

            NotifyEdited();
        }

        /// <summary>Esc：放弃本次名称输入。</summary>
        public void RevertStationName()
        {
            _stationNameInput = _owner == null ? "" : _owner.FindStationName(StationIdDraft);
            _nameEdited = false;

            Raise(nameof(StationNameInput));
            NotifyEdited();
        }

        /// <summary>Esc：放弃本次读点名输入，恢复配置里的值。</summary>
        public void RevertPointName()
        {
            _pointNameInput = _mapping.PointName ?? "";
            Raise(nameof(PointNameInput));
            NotifyEdited();
        }

        private void NotifyEdited()
        {
            Raise(nameof(IsDirty));
            if (_owner != null) _owner.OnRowEdited();
        }

        private static bool IsValidStationId(string text)
        {
            return !string.IsNullOrEmpty(text) && text.Length == 4 && IsAllDigits(text);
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
    }
}
