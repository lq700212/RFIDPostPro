using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 数据查询页 VM（设计稿 page=records）。
    ///
    /// <para>
    /// 【数据从哪来】本页查询的是<b>进程内的读取历史</b>（内存环形缓冲），
    /// 不是数据库。为什么：Docs/03 §9 的部署形态里没有数据库文件，
    /// 而"历史查询"需求（FR-05.4）只要查得到当天的就够用（旧版日志也是当天的）。
    /// 若后续要跨天查询，把 <see cref="AppendRecord"/> 改成写 SQLite 即可，
    /// 本页的筛选/分页逻辑不用动。
    /// </para>
    ///
    /// <para>
    /// 【内存上限】保留最近 5000 条（约 2~3 个生产日，旧版单日约 1300 条）。
    /// 超过后丢最旧——这与"日志保留 90 天"不冲突，日志是全量的，
    /// 这里只是界面快速查询用的热数据。
    /// </para>
    ///
    /// <para>
    /// 【分页】每页 50 条（Docs/07 设计稿的"每页 50 条"）。
    /// 数据量大时不做全量渲染，避免 DataGrid 卡顿。
    /// </para>
    /// </summary>
    public class RecordsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        /// <summary>全量热数据（按时间倒序，最新在前）。</summary>
        private readonly List<ReadRecord> _all = new List<ReadRecord>();
        private const int MaxRecords = 5000;
        private const int PageSize = 50;

        private List<ReadRecord> _filtered = new List<ReadRecord>();

        /// <summary>当前页显示的行。</summary>
        public ObservableCollection<RecordRowViewModel> PageRows { get; private set; }

        /// <summary>工位筛选下拉项（"全部工位" + 各工位）。比较值用 Key，显示走 Display。</summary>
        public ObservableCollection<LocalizedOption> StationOptions { get; private set; }

        /// <summary>结果筛选下拉项（"全部结果" / REC / ERR）。</summary>
        public ObservableCollection<LocalizedOption> ResultOptions { get; private set; }

        private string _carrierFilter = "";
        /// <summary>
        /// 「全部工位」的稳定哨兵值。
        /// <para>
        /// 【为什么用常量而不是中文字面量】筛选逻辑原来是
        /// <c>_stationFilter != "全部工位"</c>——中文既当显示又当比较值，
        /// 界面切英文后 <c>_stationFilter</c> 变成 "All stations"，比较永远成立，
        /// <b>筛选静默失效</b>。这里用不可翻译的哨兵值，显示层单独翻译。
        /// </para>
        /// </summary>
        private const string AllStationsKey = "__all_stations__";

        /// <summary>「全部结果」的稳定哨兵值（同上，不可翻译）。</summary>
        private const string AllResultsKey = "__all_results__";

        private LocalizedOption _stationFilter;
        private LocalizedOption _resultFilter;
        // 默认查「今天全天」：起点 00:00，终点 23:59（匹配时按含该整分钟处理）
        private DateTime _dateFrom = DateTime.Today;
        private DateTime _dateTo = DateTime.Today.AddDays(1).AddMinutes(-1);

        private int _pageIndex;
        private int _totalPages = 1;
        private long _hitCount;
        private long _recCount;
        private long _errCount;
        private int _carrierCount;
        private bool _isQuerying;
        private bool _hasResult;

        public ICommand QueryCommand { get; private set; }
        public ICommand ResetCommand { get; private set; }
        public ICommand PrevPageCommand { get; private set; }
        public ICommand NextPageCommand { get; private set; }
        public ICommand ExportCommand { get; private set; }

        public RecordsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            PageRows = new ObservableCollection<RecordRowViewModel>();
            StationOptions = new ObservableCollection<LocalizedOption>();
            ResultOptions = new ObservableCollection<LocalizedOption>
            {
                new LocalizedOption(AllResultsKey, "全部结果"),
                new LocalizedOption("REC", "REC"),
                new LocalizedOption("ERR", "ERR")
            };

            QueryCommand = new RelayCommand(DoQuery);
            ResetCommand = new RelayCommand(Reset);
            PrevPageCommand = new RelayCommand(PrevPage, () => _pageIndex > 0);
            NextPageCommand = new RelayCommand(NextPage, () => _pageIndex < _totalPages - 1);
            ExportCommand = new RelayCommand(Export);

            host.RecordProduced += (s, r) => UiInvoke(() => AppendRecord(r));
            host.RecordUpdated += (s, r) => UiInvoke(() => UpdateRecord(r));

            ReloadStationOptions();
            _stationFilter = StationOptions[0];
            _resultFilter = ResultOptions[0];
            DoQuery();
        }

        // ---------- 筛选条件 ----------

        public string CarrierFilter
        {
            get { return _carrierFilter; }
            set { Set(ref _carrierFilter, value); }
        }

        public LocalizedOption StationFilter
        {
            get { return _stationFilter; }
            set { Set(ref _stationFilter, value); }
        }

        public LocalizedOption ResultFilter
        {
            get { return _resultFilter; }
            set { Set(ref _resultFilter, value); }
        }

        /// <summary>时间范围起点（日期 + 时分，秒恒为 0）。</summary>
        public DateTime DateFrom
        {
            get { return _dateFrom; }
            set { Set(ref _dateFrom, value); }
        }

        /// <summary>时间范围终点（日期 + 时分，秒恒为 0；匹配时含该整分钟）。</summary>
        public DateTime DateTo
        {
            get { return _dateTo; }
            set { Set(ref _dateTo, value); }
        }

        // ---------- 统计 ----------

        public long HitCount
        {
            get { return _hitCount; }
            private set { if (Set(ref _hitCount, value)) Raise(nameof(HitCountText)); }
        }

        public string HitCountText { get { return _hitCount.ToString("N0"); } }

        public long RecCount
        {
            get { return _recCount; }
            private set { if (Set(ref _recCount, value)) Raise(nameof(RecCountText)); }
        }

        public string RecCountText { get { return _recCount.ToString("N0"); } }

        public long ErrCount
        {
            get { return _errCount; }
            private set { if (Set(ref _errCount, value)) Raise(nameof(ErrCountText)); }
        }

        public string ErrCountText { get { return _errCount.ToString("N0"); } }

        public int CarrierCount
        {
            get { return _carrierCount; }
            private set { if (Set(ref _carrierCount, value)) Raise(nameof(CarrierCountText)); }
        }

        public string CarrierCountText { get { return _carrierCount.ToString("N0"); } }

        public string PageText
        {
            get { return (_pageIndex + 1) + " / " + _totalPages; }
        }

        public string PageSummaryText
        {
            get { return Loc.F("共 {0} 条 · 每页 {1} 条", _hitCount.ToString("N0"), PageSize); }
        }

        public bool HasResult
        {
            get { return _hasResult; }
            private set { if (Set(ref _hasResult, value)) RaiseAll(nameof(IsEmpty), nameof(IsNormal)); }
        }

        public bool IsEmpty
        {
            get { return !_hasResult; }
        }

        public bool IsNormal
        {
            get { return _hasResult; }
        }

        // ---------- 数据操作 ----------

        /// <summary>追加一条新记录到热数据（超过上限丢最旧）。</summary>
        private void AppendRecord(ReadRecord record)
        {
            if (record == null) return;

            _all.Insert(0, record);
            while (_all.Count > MaxRecords)
                _all.RemoveAt(_all.Count - 1);

            // 如果当前筛选条件能容纳它，且在第一页，实时插入让用户看到新数据
            if (_pageIndex == 0 && Matches(record))
            {
                _filtered.Insert(0, record);
                HitCount = _filtered.Count;
                RebuildPage();
            }
        }

        /// <summary>更新已有记录（收到 REC/ERR 后）。</summary>
        private void UpdateRecord(ReadRecord record)
        {
            if (record == null) return;

            for (int i = 0; i < PageRows.Count; i++)
            {
                if (PageRows[i].RecordId == record.Id)
                {
                    PageRows[i].Update(record);
                    break;
                }
            }
        }

        private void DoQuery()
        {
            _isQuerying = true;
            Raise(nameof(IsQuerying));

            _filtered = new List<ReadRecord>();
            HashSet<string> carriers = new HashSet<string>();
            long rec = 0;
            long err = 0;

            for (int i = 0; i < _all.Count; i++)
            {
                ReadRecord r = _all[i];
                if (r == null || !Matches(r)) continue;

                _filtered.Add(r);
                carriers.Add(r.CarrierId);

                if (r.MesResult == MesResult.Rec) rec++;
                else if (r.MesResult == MesResult.Err) err++;
            }

            HitCount = _filtered.Count;
            RecCount = rec;
            ErrCount = err;
            CarrierCount = carriers.Count;

            _pageIndex = 0;
            _totalPages = Math.Max(1, (int)Math.Ceiling(_filtered.Count / (double)PageSize));
            _hasResult = _filtered.Count > 0;

            RebuildPage();

            _isQuerying = false;
            RaiseAll(nameof(IsQuerying), nameof(HasResult), nameof(IsEmpty), nameof(IsNormal),
                     nameof(PageText), nameof(PageSummaryText));
        }

        /// <summary>某条记录是否满足当前筛选条件。</summary>
        private bool Matches(ReadRecord r)
        {
            // 时间范围：选择器只到分钟，终点按「含该整分钟」比较
            // （选 10:30 ~ 10:30 能查到 10:30:00~10:30:59 的记录）。
            if (r.ReadAt < _dateFrom) return false;
            if (r.ReadAt > _dateTo.AddMinutes(1).AddTicks(-1)) return false;

            // 载体（支持部分匹配，用户可以只输后 4 位）
            if (!string.IsNullOrWhiteSpace(_carrierFilter))
            {
                string f = _carrierFilter.Trim();
                if (f.StartsWith("X") || f.StartsWith("x")) f = f.Substring(1);

                if (r.CarrierId == null || r.CarrierId.IndexOf(f, StringComparison.Ordinal) < 0)
                    return false;
            }

            // 工位
            if (_stationFilter != null && _stationFilter.Key != AllStationsKey)
            {
                if (!string.Equals(r.StationId, _stationFilter.Key, StringComparison.Ordinal)) return false;
            }

            // 结果
            if (_resultFilter != null)
            {
                if (_resultFilter.Key == "REC" && r.MesResult != MesResult.Rec) return false;
                if (_resultFilter.Key == "ERR" && r.MesResult != MesResult.Err) return false;
            }

            return true;
        }

        private void RebuildPage()
        {
            PageRows.Clear();

            int start = _pageIndex * PageSize;
            int end = Math.Min(start + PageSize, _filtered.Count);

            for (int i = start; i < end; i++)
                PageRows.Add(new RecordRowViewModel(_filtered[i]));
        }

        private void PrevPage()
        {
            if (_pageIndex <= 0) return;
            _pageIndex--;
            RebuildPage();
            Raise(nameof(PageText));
        }

        private void NextPage()
        {
            if (_pageIndex >= _totalPages - 1) return;
            _pageIndex++;
            RebuildPage();
            Raise(nameof(PageText));
        }

        private void Reset()
        {
            _carrierFilter = "";
            _stationFilter = StationOptions[0];
            _resultFilter = ResultOptions[0];
            _dateFrom = DateTime.Today;
            _dateTo = DateTime.Today.AddDays(1).AddMinutes(-1);

            RaiseAll(nameof(CarrierFilter), nameof(StationFilter), nameof(ResultFilter),
                     nameof(DateFrom), nameof(DateTo));

            DoQuery();
        }

        private void Export()
        {
            if (_filtered.Count == 0)
            {
                DialogService.ShowMessage(Loc.T("导出数据"), Loc.T("当前没有查询结果，无法导出。"));
                return;
            }

            bool? ok = DialogService.ShowExportDialog(_filtered.Count);
            if (ok != true) return;

            // 导出实现：写 CSV（Excel 可直接打开，无需 EPPlus 依赖）
            string path = Infrastructure.Storage.CsvExporter.ExportRecords(_filtered, null);
            if (path == null)
            {
                DialogService.ShowMessage(Loc.T("导出失败"), Loc.T("文件写入失败，请检查磁盘空间与目录权限。"));
                return;
            }

            _main.Logs.AppendNotice(Loc.F("已导出 {0} 条记录到 {1}", _filtered.Count, path));
            DialogService.ShowMessage(Loc.T("导出完成"), Loc.F("已导出 {0} 条记录到：", _filtered.Count) + "\n" + path);
        }

        /// <summary>
        /// 语言切换后刷新筛选下拉的显示文本。
        /// <para>
        /// 下拉项是 <see cref="LocalizedOption"/>：比较用 Key（哨兵值，永不翻译），
        /// 显示用 Display（计算属性）。逐个刷新 Display 通知后，下拉立即显示新语言。
        /// </para>
        /// </summary>
        public void RefreshLanguage()
        {
            LocalizedOptions.RefreshAll(StationOptions);
            LocalizedOptions.RefreshAll(ResultOptions);
            RaiseAll(nameof(StationFilter), nameof(ResultFilter));
        }

        private void ReloadStationOptions()
        {
            StationOptions.Clear();
            StationOptions.Add(new LocalizedOption(AllStationsKey, "全部工位"));
            if (_host.Settings == null) return;

            // 下拉列实际读点级工位号（4101 / 4101_1 …）：新口径下客户按"芯片号=工位号"
            // 过账，进站和出站是两个号，筛 4101_1 必须能单独查到出站记录。
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            seen.Add(AllStationsKey);

            if (_host.Settings.Reader != null && _host.Settings.Reader.Devices != null)
            {
                for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
                {
                    ReaderConfig cfg = _host.Settings.Reader.Devices[i];
                    if (cfg == null || cfg.Antennas == null) continue;

                    for (int a = 0; a < cfg.Antennas.Count; a++)
                    {
                        AntennaMapping m = cfg.Antennas[a];
                        if (m == null || !m.Enabled || !m.IsMapped) continue;

                        string id = m.StationId.Trim();
                        if (seen.Add(id)) StationOptions.Add(new LocalizedOption(id, id));
                    }
                }
            }

            // 站级号兜底（没有映射的站在站表里仍可见），保持原有工位表顺序。
            if (_host.Settings.Stations != null)
            {
                for (int i = 0; i < _host.Settings.Stations.Count; i++)
                {
                    Station s = _host.Settings.Stations[i];
                    if (s == null || !s.Enabled || string.IsNullOrWhiteSpace(s.StationId)) continue;

                    string id = s.StationId.Trim();
                    if (seen.Add(id)) StationOptions.Add(new LocalizedOption(id, id));
                }
            }
        }

        /// <summary>查询中标志（设计稿 loading 态）。</summary>
        public bool IsQuerying
        {
            get { return _isQuerying; }
            private set { Set(ref _isQuerying, value); }
        }
    }

    /// <summary>查询结果的一行。</summary>
    public class RecordRowViewModel : ViewModelBase
    {
        private ReadRecord _record;

        public RecordRowViewModel(ReadRecord record)
        {
            _record = record;
        }

        public long RecordId { get { return _record.Id; } }

        public string TimeText { get { return _record.ReadAt.ToString("yyyy-MM-dd HH:mm:ss"); } }

        public string CarrierText { get { return "X" + _record.CarrierId; } }

        public string StationText
        {
            get
            {
                return string.IsNullOrWhiteSpace(_record.StationName)
                    ? _record.StationId
                    : _record.StationId + " " + _record.StationName;
            }
        }

        public string SourceText { get { return _record.SourceText; } }

        public int ResendCount { get { return _record.ResendCount; } }

        public string ResendText { get { return _record.ResendCount == 0 ? "0" : _record.ResendCount.ToString(); } }

        public string ResultText
        {
            get
            {
                switch (_record.MesResult)
                {
                    case MesResult.Rec: return "REC";
                    case MesResult.Err: return "ERR";
                    case MesResult.None:
                    default:
                        if (_record.Status == ReadStatus.Failed) return Loc.T("失败");
                        if (_record.Status == ReadStatus.Skipped) return Loc.T("未上报");
                        return _record.ResendCount > 0 ? Loc.T("重发中") : Loc.T("待确认");
                }
            }
        }

        /// <summary>
        /// 结果胶囊的悬停说明。
        ///
        /// <para>
        /// 【为什么原来显示"…"】早期用省略号表示"等 MES 回包"，现场把它当成了
        /// 文本被截断的省略号，点它没反应就报成 bug。改成「待确认」并把原因放进
        /// ToolTip：省略号本身不是可点控件，真正的信息在悬停说明里。
        /// </para>
        /// </summary>
        public string ResultTooltip
        {
            get
            {
                switch (_record.MesResult)
                {
                    case MesResult.Rec:
                        return Loc.T("MES 已回 REC：服务器判定通过");
                    case MesResult.Err:
                        return Loc.T("MES 已回 ERR：服务器判定不通过");
                    case MesResult.None:
                    default:
                        if (_record.Status == ReadStatus.Failed)
                            return _record.ResendCount > 0
                    ? Loc.F("上报失败：已超过重发次数（重发 {0} 次）", _record.ResendCount)
                    : Loc.T("上报失败：已超过重发次数");
                        if (_record.Status == ReadStatus.Skipped)
                            return Loc.T("未上报：该读点的「上报」开关未打开，只采集不占去重窗口");
                        if (_record.ResendCount > 0)
                            return Loc.F("重发中：已重发 {0} 次，尚未收到 MES 回执", _record.ResendCount);
                        return Loc.T("待确认：已采集，尚未收到 MES 回执（检查「通用配置 → MES 对接」的上报闸门与 MES 连接）");
                }
            }
        }

        /// <summary>结果胶囊语义色：REC=Ok、ERR/失败=Ng、待回包=Plain（ChipPresenter.Tone）。</summary>
        public string ResultTone
        {
            get
            {
                switch (_record.MesResult)
                {
                    case MesResult.Rec: return "Ok";
                    case MesResult.Err: return "Ng";
                    default: return _record.Status == ReadStatus.Failed ? "Ng" : "Plain";
                }
            }
        }

        public Brush ResultBrush
        {
            get
            {
                switch (_record.MesResult)
                {
                    case MesResult.Rec: return ThemeService.GetBrush("OkBrush");
                    case MesResult.Err: return ThemeService.GetBrush("NgBrush");
                    default: return ThemeService.GetBrush("MutedBrush");
                }
            }
        }

        public void Update(ReadRecord record)
        {
            if (record == null) return;
            _record = record;
            RaiseAll(nameof(ResultText), nameof(ResultTone), nameof(ResultTooltip),
                     nameof(ResultBrush), nameof(ResendText), nameof(ResendCount));
        }
    }
}
