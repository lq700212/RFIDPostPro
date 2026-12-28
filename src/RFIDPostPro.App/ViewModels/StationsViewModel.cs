using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;
using RFIDPostPro.Infrastructure.Storage;

using RFIDPostPro.App.Services.Localization;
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
        private static readonly string DefaultStatusKey =
            RFIDPostPro.Domain.Localization.LocCore.Key("点击工位号或名称直接编辑，改完点「保存修改」生效 · 未映射的天线读到标签也不会上报");

        private readonly AppHost _host;
        private readonly MainViewModel _main;

        public ObservableCollection<StationGroupViewModel> Groups { get; private set; }

        private string _mappedText;
        private int _unmappedCount;
        private string _statusSource = DefaultStatusKey;
        private object[] _statusArgs;
        private string _statusText = "";
        private string _statusTone = "Plain";

        public ICommand ValidateCommand { get; private set; }
        public ICommand SaveCommand { get; private set; }
        public ICommand RevertCommand { get; private set; }
        public ICommand BatchBuildCommand { get; private set; }

        public StationsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Groups = new ObservableCollection<StationGroupViewModel>();

            ValidateCommand = new RelayCommand(Validate);
            SaveCommand = new RelayCommand(Save);
            RevertCommand = new RelayCommand(Revert);
            BatchBuildCommand = new RelayCommand(BatchBuild);

            // 顶部"已映射 X / Y"与底部状态条是按当前语言算出来的，切语言后重算一次
            RFIDPostPro.Domain.Localization.LocCore.LanguageChanged += (s, e) => UiInvoke(() =>
            {
                RefreshSummary();
                RefreshStatusText();
            });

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

        /// <summary>业务规则（工位号格式等）。行 VM 校验工位号时要它，别自己写死规则。</summary>
        internal BusinessSettings Business
        {
            get
            {
                return _host != null && _host.Settings != null && _host.Settings.Business != null
                    ? _host.Settings.Business
                    : new BusinessSettings();
            }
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

            SetStatus(DefaultStatusKey, "Plain");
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

            SetStatus(dirty ? RFIDPostPro.Domain.Localization.LocCore.Key("有未保存的修改") : DefaultStatusKey,
                      dirty ? "Warn" : "Plain");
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
            MappedText = Loc.F("已映射 {0} / {1}", mapped, total);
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

        /// <summary>
        /// 保存：整表校验 → 写配置 → 落盘 → 重建行。
        ///
        /// <para>
        /// 【工位名称逐口存】"工位名称"是《天线逐口确认表》的逐口列
        /// （<c>1_1号站</c> / <c>1_2号站</c>），写在 <see cref="AntennaMapping.StationName"/>，
        /// 不覆盖站级 <see cref="Station.DisplayName"/>（总览轨道仍按"1号站"显示）。
        /// 工位号如果还不在工位表里，补一条站级记录，保证总览与查询下拉能找到它。
        /// </para>
        ///
        /// <para>映射变化不影响 socket 连接，用 SaveConfigOnly 而不是 SaveAndApply
        /// （不重启轮询、不重连 6 台设备）：<see cref="RFIDPostPro.Business.ReaderPoller"/> 每轮
        /// 都会按同一份 ReaderConfig 重算启用天线集合并重建命令帧，保存后下一轮即按新映射轮询。</para>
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
                        SetStatus("{0} {1}", "Ng", group.DeviceName, error);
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

                    // 逐口名称已写进 AntennaMapping；这里只兜站级工位表缺号。
                    // 出站读点号（4101_1）归回基础站号 4101 补站，绝不要把 _1 后缀
                    // 当成新工位塞进工位表（否则总览 24 工位轨道会凭空多出一倍行）。
                    string baseStationId = StationIdFormat.BaseOf(stationId);
                    if (FindStation(baseStationId) == null)
                        _host.Settings.Stations.Add(
                            new Station(baseStationId, DefaultStationName(baseStationId), NextStationSortOrder()));
                }
            }

            _host.SaveConfigOnly();

            // 保存后重建行：草稿全部转为"已保存值"，脏标记归零。
            Reload();

            if (_main != null && _main.Overview != null)
                _main.Overview.ReloadStations();

            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice(Loc.T("工位映射已保存"));

            SetStatus("已保存，映射已生效", "Ok");
        }

        /// <summary>
        /// 工位表缺号时补站级记录的默认名（<c>4101</c> → <c>1号站</c>，<c>4110</c> → <c>10号站</c>）。
        /// 不把产线前缀 <c>41</c> 当站号（换 42/43 线同样取后两位）。
        /// </summary>
        private static string DefaultStationName(string stationId)
        {
            string raw = (stationId ?? "").Trim();
            if (raw.Length == 0) return "";

            // 4 位纯数字工位号：产线前缀 2 位 + 站序号 2 位
            if (raw.Length == 4)
            {
                bool allDigits = true;
                for (int i = 0; i < raw.Length; i++)
                {
                    if (raw[i] < '0' || raw[i] > '9') { allDigits = false; break; }
                }
                if (allDigits) raw = raw.Substring(2);
            }

            string trimmed = raw.TrimStart('0');
            if (trimmed.Length == 0) trimmed = "0";
            return Loc.F("{0}号站", trimmed);
        }

        /// <summary>还原：丢弃所有草稿，重新按配置生成表格。</summary>
        private void Revert()
        {
            Reload();
        }

        /// <summary>
        /// 批量建线：按「设备数 × 每台口数 ÷ 每站读点数」生成工位与映射。
        ///
        /// <para>
        /// 【为什么直接落盘而不是只改草稿】这是"建线"操作，不是逐行编辑：
        /// 生成结果整表重建，用户看到的就是生成结果，再点一次「保存修改」反而
        /// 多一步且容易漏。生成前有二次确认，之后仍可在表格里微调。
        /// </para>
        /// </summary>
        private void BatchBuild()
        {
            if (!CanEdit) return;

            if (HasUnsavedChanges)
            {
                SetStatus("请先保存或还原当前映射修改，再批量建线", "Warn");
                return;
            }

            BatchBuildViewModel vm = new BatchBuildViewModel(_host);
            if (DialogService.ShowBatchBuild(vm) != true || vm.Options == null) return;

            BatchBuildOptions o = vm.Options;

            int total = o.DeviceCount * o.AntennasPerDevice;
            int stationCount = total / o.PointsPerStation;
            int readPointCount = stationCount * o.PointsPerStation;

            // 整句模板：不同语言语序不同，不能拆成多段拼接
            string tail = o.ReplaceExisting
                ? Loc.T("，并清空现有工位表与映射")
                : Loc.F("（只覆盖前 {0} 台设备）", o.DeviceCount);

            string message = Loc.F("将按 {0} 台 × {1} 口生成 {2} 个工位、{3} 个读点{4}。\n\n生成后仍可在表格里微调。继续吗？",
                o.DeviceCount, o.AntennasPerDevice, stationCount, readPointCount, tail);

            if (DialogService.ShowConfirmClear(Loc.T("批量建线"), message) != true) return;

            ApplyBatchBuild(o, stationCount, readPointCount, total);
        }

        /// <summary>把批量参数写进配置并落盘（调用前已二次确认）。</summary>
        private void ApplyBatchBuild(BatchBuildOptions o, int stationCount, int readPointCount, int total)
        {
            if (_host == null || _host.Settings == null) return;

            if (_host.Settings.Reader == null) _host.Settings.Reader = new ReaderSettings();
            if (_host.Settings.Reader.Devices == null) _host.Settings.Reader.Devices = new List<ReaderConfig>();
            if (_host.Settings.Stations == null) _host.Settings.Stations = new List<Station>();

            List<ReaderConfig> readers = _host.Settings.Reader.Devices;

            // 设备不够就补建（IP 明显是占位，提醒工程师必须改成现场实际地址）
            while (readers.Count < o.DeviceCount)
            {
                int n = readers.Count + 1;
                ReaderConfig created = new ReaderConfig();
                created.Id = "R" + n;
                created.Name = Loc.T("设备") + DefaultSettingsFactory.ChineseNumber(n);
                created.Location = "";
                created.Ip = "192.168.0." + (200 + n);
                created.Port = 4001;
                created.Enabled = true;
                readers.Add(created);
            }

            if (o.ReplaceExisting) _host.Settings.Stations.Clear();

            // 工位表：先按参数生成，已有同号工位不重复加
            for (int s = 0; s < stationCount; s++)
            {
                string id = FormatStationId(o.StartStationNumber + (long)s * o.StationStep, o.StationIdWidth);
                if (FindStation(id) != null) continue;

                string name = RenderTemplate(o.StationNameTemplate, s + 1, id, 0, 0, 0);
                _host.Settings.Stations.Add(new Station(id, name, NextStationSortOrder()));
            }

            uint mask = o.AntennasPerDevice >= 32
                ? 0xFFFFFFFFu
                : (1u << o.AntennasPerDevice) - 1u;

            // 前 N 台设备按参数重建映射；其余设备保持原样
            for (int d = 0; d < o.DeviceCount; d++)
            {
                ReaderConfig r = readers[d];

                // 先建完整的新映射表再一次性替换引用：轮询线程每轮会读 r.Antennas，
                // 不能让它看到「刚清空、还没填完」的半成品列表（否则有一轮会漏轮询）。
                List<AntennaMapping> mappings = new List<AntennaMapping>(o.AntennasPerDevice);

                for (int a = 0; a < o.AntennasPerDevice; a++)
                {
                    int flat = d * o.AntennasPerDevice + a;
                    int stationIdx = flat / o.PointsPerStation;
                    int pointIdx = flat % o.PointsPerStation;

                    AntennaMapping m = new AntennaMapping(r.Id, a, "", false);

                    if (stationIdx < stationCount)
                    {
                        string id = FormatStationId(
                            o.StartStationNumber + (long)stationIdx * o.StationStep, o.StationIdWidth);

                        // 读点级工位号（MES 上报用）：第 1 个读点 = 站号（41XX），
                        // 第 2 个读点起加 _1、_2…（出站读点）。工位表本身仍只建站级 id。
                        m.StationId = StationIdFormat.ForReadPoint(id, pointIdx);
                        m.StationName = RenderTemplate(o.StationNameTemplate, stationIdx + 1, id, pointIdx + 1, d + 1, a);
                        m.PointName = RenderTemplate(o.PointNameTemplate, stationIdx + 1, id, pointIdx + 1, d + 1, a);
                        m.Enabled = true;
                        m.ReportEnabled = true;
                    }

                    mappings.Add(m);
                }

                r.AntennaCount = o.AntennasPerDevice;
                r.AntennaMask = mask;
                r.Antennas = mappings;
            }

            // 未被重建的设备若引用了工位表里没有的工位号，补一条站级记录，
            // 否则总览轨道与查询下拉里看不到这些工位。
            for (int d = 0; d < readers.Count; d++)
            {
                ReaderConfig r = readers[d];
                if (r.Antennas == null) continue;

                for (int i = 0; i < r.Antennas.Count; i++)
                {
                    AntennaMapping m = r.Antennas[i];
                    if (m == null || !m.IsMapped) continue;

                    string baseId = StationIdFormat.BaseOf(m.StationId);
                    if (FindStation(baseId) == null)
                        _host.Settings.Stations.Add(
                            new Station(baseId, DefaultStationName(baseId), NextStationSortOrder()));
                }
            }

            _host.SaveConfigOnly();
            Reload();

            if (_main != null && _main.Overview != null)
                _main.Overview.ReloadStations();

            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice(Loc.F("批量建线：生成 {0} 个工位 / {1} 个读点", stationCount, readPointCount));

            SetStatus("已生成并保存：{0} 个工位、{1} 个读点、{2} 个天线口", "Ok",
                stationCount, readPointCount, total);
        }

        /// <summary>工位号按起始号的位数补零（<c>4101</c> + 1 → <c>4102</c>；出站读点另加 _1）。</summary>
        private static string FormatStationId(long value, int width)
        {
            if (width < 1) width = 4;

            string s = value.ToString();
            return s.Length >= width ? s : s.PadLeft(width, '0');
        }

        /// <summary>渲染批量建线的名称模板（<c>{n}</c> <c>{id}</c> <c>{p}</c> <c>{d}</c> <c>{a}</c>）。</summary>
        private static string RenderTemplate(string template, int n, string id, int p, int d, int a)
        {
            if (string.IsNullOrWhiteSpace(template)) return "";

            return template.Trim()
                .Replace("{n}", n.ToString())
                .Replace("{id}", id ?? "")
                .Replace("{p}", p.ToString())
                .Replace("{d}", d.ToString())
                .Replace("{a}", a.ToString());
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

                    if (!_host.Settings.Business.IsValidStationId(stationId))
                    {
                        invalid++;
                        detail += Loc.F("\n· {0} 天线 {1} 工位号「{2}」不符合格式规则（{3}）",
                                group.DeviceName, row.AntennaIndex, stationId,
                                _host.Settings.Business.StationIdPattern);
                        continue;
                    }

                    // 按站级基础号分组：进站 4101 与出站 4101_1 属于同一工位，
                    // 两个读点都要有读点名（否则排障分不清哪个点位没读到）。
                    // 23 号站两读点为"进站（缓存）"/"出站（缓存）"（历史口径同为缓存位，同名允许）。
                    List<MappingRowViewModel> list;
                    string groupId = StationIdFormat.BaseOf(stationId);
                    if (!seen.TryGetValue(groupId, out list))
                    {
                        list = new List<MappingRowViewModel>();
                        seen[groupId] = list;
                    }
                    list.Add(row);
                }

                // 【一站多点不是错误】现场一个工位可能接缓存位 + 人工位（或设备位），
                // 多个天线映射到同一工位是合法结构。这里只检查这些读点有没有填读点名——
                // 没有名字，排障时分不清是"缓存没读到"还是"人工没读到"。
                // 【重名允许】2026-12-09 逐口表里 23 号站两个读点同为缓存位（2026-12-22 起读点名为
                // "进站（缓存）"/"出站（缓存）"），重名是现场真实结构，不能当配置错误拦下；
                // 行内还有天线口可区分。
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
                        detail += Loc.F("\n· {0} 有 {1} 个天线都映射到工位 {2}，请给每个读点填读点名（如缓存/人工）",
                                group.DeviceName, kv.Value.Count, kv.Key);
                    }
                }
            }

            string message;
            if (unmapped == 0 && invalid == 0 && multiPoint == 0)
            {
                message = Loc.T("映射校验通过：所有天线都已配置工位，一站多点也都填了读点名。");
            }
            else
            {
                message = Loc.F("映射校验结果：\n· 未映射天线 {0} 个", unmapped)
                        + (invalid > 0 ? Loc.F("\n· 工位号格式错误 {0} 处{1}", invalid, detail) : "")
                        + (multiPoint > 0 && invalid == 0
                            ? Loc.F("\n· 同一工位多读点但读点名为空 {0} 处{1}", multiPoint, detail)
                            : "")
                        + Loc.T("\n\n未映射的天线读到标签也不会上报（没有工位号）；关闭「上报」的读点只采集、不生成记录。");
            }

            DialogService.ShowMessage(Loc.T("映射校验"), message);
            if (_main != null && _main.Logs != null)
                _main.Logs.AppendNotice(Loc.F("工位映射校验完成：未映射 {0} 个", unmapped));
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

            // 确保每个物理口都有一行。配置里可能只存了部分口，
            // 或 index 不连续（旧配置迁移过来时会出现），按口号补齐才不会漏行。
            config.EnsureAntennaChannels();
            int antennaCount = config.EffectiveAntennaCount;

            for (int a = 0; a < antennaCount; a++)
            {
                AntennaMapping m = config.FindAntenna(a);
                if (m == null) continue;

                Rows.Add(new MappingRowViewModel(m, config.Name, owner, owner.Business));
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
        private readonly BusinessSettings _business;

        private string _stationIdInput;
        private string _stationNameInput;
        private string _pointNameInput;
        private string _stationIdError;
        private bool _enabled;
        private bool _reportEnabled;

        public MappingRowViewModel(AntennaMapping mapping, string deviceName, StationsViewModel owner,
            BusinessSettings business)
        {
            _mapping = mapping;
            _deviceName = deviceName ?? "";
            _owner = owner;
            _business = business ?? new BusinessSettings();

            _stationIdInput = mapping.StationId ?? "";
            // 工位名称逐口存（客户确认表原文，如 1_1号站），不从工位表共享。
            _stationNameInput = mapping.StationName ?? "";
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
            get { return Loc.F("{0} 天线 {1} 工位号", _deviceName, _mapping.Index); }
        }

        public string StationNameAutomationName
        {
            get { return Loc.F("{0} 天线 {1} 工位名称", _deviceName, _mapping.Index); }
        }

        public string PointNameAutomationName
        {
            get { return Loc.F("{0} 天线 {1} 读点名称", _deviceName, _mapping.Index); }
        }

        public string ReportAutomationName
        {
            get { return Loc.F("{0} 天线 {1} 是否上报", _deviceName, _mapping.Index); }
        }

        public string EnabledAutomationName
        {
            get { return Loc.F("{0} 天线 {1} 是否启用", _deviceName, _mapping.Index); }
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

                Raise(nameof(IsMapped));
                NotifyEdited();
            }
        }

        /// <summary>
        /// 工位名称草稿（《天线逐口确认表》"工位名称"列，如 <c>1_1号站</c>）。
        /// 逐口独立，不随工位号联动，也不写站级工位表。
        /// </summary>
        public string StationNameInput
        {
            get { return _stationNameInput; }
            set
            {
                if (!Set(ref _stationNameInput, value)) return;
                NotifyEdited();
            }
        }

        /// <summary>
        /// 读点名称草稿（如"进站（缓存）""出站（人工）""出站（螺丝机）"）。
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
        /// 该读点是否上报。关闭 = 只轮询、只计数，不生成记录（默认所有启用读点都上报）。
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

                return !string.Equals(StationNameDraft, _mapping.StationName ?? "", StringComparison.Ordinal);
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

            if (!_business.IsValidStationId(raw))
            {
                StationIdError = Loc.F("工位号格式不符合当前规则（{0}）", _business.StationIdPattern);
                return Loc.F("天线 {0}：{1}", _mapping.Index, StationIdError);
            }

            return null;
        }

        /// <summary>把草稿写回配置对象（调用前必须先 Validate 通过）。</summary>
        public void ApplyToConfig()
        {
            _mapping.StationId = StationIdDraft;
            _mapping.StationName = StationNameDraft;
            _mapping.Enabled = _enabled;
            _mapping.PointName = PointNameDraft;
            _mapping.ReportEnabled = _reportEnabled;
        }

        /// <summary>Esc：放弃本次工位号输入，恢复配置里的值。</summary>
        public void RevertStationId()
        {
            _stationIdInput = _mapping.StationId ?? "";
            _stationNameInput = _mapping.StationName ?? "";
            _stationIdError = null;

            RaiseAll(nameof(StationIdInput), nameof(StationNameInput), nameof(IsMapped),
                     nameof(StationIdError), nameof(HasStationIdError));

            NotifyEdited();
        }

        /// <summary>Esc：放弃本次名称输入。</summary>
        public void RevertStationName()
        {
            _stationNameInput = _mapping.StationName ?? "";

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

        private bool IsValidStationId(string text)
        {
            return _business.IsValidStationId(text);
        }

    }
}
