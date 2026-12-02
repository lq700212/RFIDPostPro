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
    /// </summary>
    public class StationsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<StationGroupViewModel> Groups { get; private set; }

        private string _mappedText;
        private int _unmappedCount;

        public ICommand AddMappingCommand { get; private set; }
        public ICommand ValidateCommand { get; private set; }

        public StationsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Groups = new ObservableCollection<StationGroupViewModel>();

            AddMappingCommand = new RelayCommand(AddMapping);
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
            private set { if (Set(ref _unmappedCount, value)) Raise(nameof(HasUnmapped)); }
        }

        public bool HasUnmapped
        {
            get { return _unmappedCount > 0; }
        }

        public bool IsEmpty
        {
            get { return Groups.Count == 0; }
        }

        /// <summary>从配置重建分组表。</summary>
        public void Reload()
        {
            Groups.Clear();
            int mapped = 0;
            int total = 0;

            if (_host.Settings != null && _host.Settings.Reader != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null) continue;

                    StationGroupViewModel group = new StationGroupViewModel(cfg, _host);

                    for (int a = 0; a < group.Rows.Count; a++)
                    {
                        total++;
                        if (group.Rows[a].IsMapped) mapped++;
                    }

                    Groups.Add(group);
                }
            }

            UnmappedCount = total - mapped;
            MappedText = "已映射 " + mapped + " / " + total;

            Raise(nameof(IsEmpty));
        }

        private void AddMapping()
        {
            if (_host.Settings == null || _host.Settings.Reader == null) return;

            MappingEditorViewModel editor = new MappingEditorViewModel(_host);
            bool? ok = DialogService.ShowMappingEditor(editor);
            if (ok != true) return;

            _host.SaveAndApply();
            Reload();
            _main.Devices.Reload();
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

                    System.Collections.Generic.Dictionary<string, int> seen =
                        new System.Collections.Generic.Dictionary<string, int>();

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
        public StationGroupViewModel(ReaderConfig config, AppHost host)
        {
            DeviceName = config.Name;
            Rows = new ObservableCollection<MappingRowViewModel>();

            int mapped = 0;
            int total = 0;

            if (config.Antennas != null)
            {
                for (int a = 0; a < config.Antennas.Count; a++)
                {
                    AntennaMapping m = config.Antennas[a];
                    if (m == null) continue;

                    total++;
                    if (m.IsMapped) mapped++;

                    Rows.Add(new MappingRowViewModel(m, config, host));
                }
            }

            // 确保 8 个口都列出来（配置里可能只存了部分）
            for (int a = total; a < 8; a++)
            {
                AntennaMapping m = new AntennaMapping(config.Id, a, "", false);
                config.Antennas.Add(m);
                Rows.Add(new MappingRowViewModel(m, config, host));
                total++;
            }

            CountText = mapped + "/" + total;
            HasUnmapped = mapped < total;
        }

        public string DeviceName { get; private set; }

        public ObservableCollection<MappingRowViewModel> Rows { get; private set; }

        /// <summary>映射计数（"8/8"）。</summary>
        public string CountText { get; private set; }

        /// <summary>该设备是否有未映射天线（计数标黄）。</summary>
        public bool HasUnmapped { get; private set; }
    }

    /// <summary>映射表的一行（一个天线）。</summary>
    public class MappingRowViewModel : ViewModelBase
    {
        private readonly AntennaMapping _mapping;
        private readonly ReaderConfig _reader;
        private readonly AppHost _host;

        private string _stationId;
        private string _stationName;
        private bool _enabled;

        public MappingRowViewModel(AntennaMapping mapping, ReaderConfig reader, AppHost host)
        {
            _mapping = mapping;
            _reader = reader;
            _host = host;

            _stationId = mapping.StationId;
            _stationName = FindStationName(mapping.StationId);
            _enabled = mapping.Enabled;
        }

        public int AntennaIndex { get { return _mapping.Index; } }

        public string AntennaText { get { return _mapping.Index.ToString(); } }

        public string StationId
        {
            get { return _stationId; }
            set
            {
                if (!Set(ref _stationId, value)) return;
                _mapping.StationId = value;
                StationName = FindStationName(value);
                RaiseAll(nameof(IsMapped), nameof(RowBackground), nameof(StationText));
            }
        }

        public string StationName
        {
            get { return _stationName; }
            private set { if (Set(ref _stationName, value)) Raise(nameof(StationText)); }
        }

        public string StationText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_stationId)) return "未映射";
                return string.IsNullOrWhiteSpace(_stationName) ? _stationId : _stationId + " " + _stationName;
            }
        }

        /// <summary>是否已映射（未映射行标黄）。</summary>
        public bool IsMapped
        {
            get { return !string.IsNullOrWhiteSpace(_stationId); }
        }

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (!Set(ref _enabled, value)) return;
                _mapping.Enabled = value;

                // 设计稿工位页没有"保存"按钮：开关即生效。
                // 只落盘配置、不重建连接（轮询器每次取 ShouldPollAntenna 时读的是同一份配置）。
                _host.SaveConfigOnly();
            }
        }

        /// <summary>未映射行淡黄底（Docs/07「保留的」第 3 条）。</summary>
        public Brush RowBackground
        {
            get
            {
                return IsMapped ? null : ThemeService.GetBrush("WarnDimBrush");
            }
        }

        private string FindStationName(string stationId)
        {
            if (string.IsNullOrWhiteSpace(stationId) || _host.Settings == null) return "";

            for (int i = 0; i < _host.Settings.Stations.Count; i++)
            {
                Station s = _host.Settings.Stations[i];
                if (s != null && string.Equals(s.StationId, stationId, StringComparison.Ordinal))
                    return s.DisplayName;
            }
            return "";
        }
    }
}
