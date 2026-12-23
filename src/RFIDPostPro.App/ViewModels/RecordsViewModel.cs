using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Business;
using RFIDPostPro.Infrastructure.Storage;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 数据查询页 VM（设计稿 page=records）。
    ///
    /// <para>
    /// 【数据从哪来】读取记录由 <see cref="AppHost"/> 在采集时写入 SQLite 库
    /// <c>data\read-records.db</c>（<see cref="ReadRecordStore"/>）。本页不再把全量历史放内存，
    /// 而是<b>每次查询 / 翻页 / 导出都按条件查库</b>：可跨天按日期范围查历史，程序重启后仍在。
    /// </para>
    ///
    /// <para>
    /// 【为什么不把记录放内存】旧实现只留最近 5000 条且只在进程内，关掉软件再打开数据查询页
    /// 什么都没有（现场反馈）。改查库后内存只保留当页 50 行；统计（命中 / REC / ERR / 载体数）
    /// 由 SQL 聚合一次查回（<see cref="ReadRecordStore.Query"/> 同一短连接内完成）。
    /// </para>
    ///
    /// <para>
    /// 【线程纪律】SQLite 读是同步阻塞的（独立短连接，BusyTimeout 5 秒），禁止在 UI 线程直接调。
    /// 查询与导出都放 <c>Task.Run</c>，结果经 <see cref="ViewModelBase.UiInvoke"/> 回 UI 线程。
    /// 每次发起查询递增 <see cref="_queryVersion"/>，迟到的旧结果直接丢弃（只认最后一次查询）。
    /// </para>
    ///
    /// <para>
    /// 【实时事件】采集产生新记录 / 收到 MES 回执时仍经事件推送：新记录命中当前查询条件且
    /// 停在第 1 页、不在查询中时本地插到首屏顶部并更新命中数（查询结果回来以库为准）；
    /// 状态更新刷新当前页已有行。翻页、重新查询和导出都以库里的数据为准。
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

        private const int PageSize = 50;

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

        /// <summary>
        /// 最近一次发起查询时固化的筛选条件。翻页、导出、实时插入都按这份条件，
        /// 避免用户改了筛选框但还没点「查询」就翻页/实时插入导致口径不一致。
        /// </summary>
        private ReadRecordQuery _activeQuery = new ReadRecordQuery();

        /// <summary>
        /// 查询版本号：每次发起查询递增。后台查询回来时若版本号已变（用户又点了查询/翻页），
        /// 直接丢弃旧结果，避免旧查询把新查询的结果覆盖掉。
        /// </summary>
        private int _queryVersion;

        /// <summary>导出进行中标志（后台查全量 + 写 CSV 期间防止重复触发）。</summary>
        private bool _isExporting;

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
            PrevPageCommand = new RelayCommand(PrevPage, () => _pageIndex > 0 && !_isQuerying);
            NextPageCommand = new RelayCommand(NextPage, () => _pageIndex < _totalPages - 1 && !_isQuerying);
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

        /// <summary>
        /// 把界面当前筛选框的值固化成查询条件（不读库，只组装 DTO）。
        /// 时间、载体、工位、结果四个维度原样交给 <see cref="ReadRecordStore"/> 拼 SQL；
        /// 哨兵值（全部工位/全部结果）转成 null 表示不过滤。
        /// </summary>
        private ReadRecordQuery BuildQuery()
        {
            ReadRecordQuery q = new ReadRecordQuery();
            q.From = _dateFrom;
            q.To = _dateTo;
            q.CarrierFilter = _carrierFilter;

            if (_stationFilter != null && _stationFilter.Key != AllStationsKey)
                q.StationId = _stationFilter.Key;

            if (_resultFilter != null)
            {
                if (_resultFilter.Key == "REC") q.Result = MesResult.Rec;
                else if (_resultFilter.Key == "ERR") q.Result = MesResult.Err;
            }

            return q;
        }

        /// <summary>按界面筛选条件重新查询（从第 1 页开始）。</summary>
        private void DoQuery()
        {
            QueryPage(0, BuildQuery());
        }

        /// <summary>
        /// 后台查询指定页并回 UI 线程刷新（查询按钮 / 翻页 / 启动首查共用）。
        /// </summary>
        /// <param name="pageIndex">0 基页号</param>
        /// <param name="query">固化后的查询条件（翻页时沿用上次查询的条件）</param>
        private void QueryPage(int pageIndex, ReadRecordQuery query)
        {
            if (query == null) query = new ReadRecordQuery();

            int version = Interlocked.Increment(ref _queryVersion);
            _activeQuery = query;
            _pageIndex = Math.Max(0, pageIndex);

            ReadRecordStore store = _host.ReadRecords;
            if (store == null || !store.IsReady)
            {
                // 库不可用（注册失败 / 已关闭）：按空结果收尾，不让界面卡在"查询中"
                ApplyQueryResult(new ReadRecordQueryResult(), _pageIndex, version);
                return;
            }

            IsQuerying = true;
            CommandManager.InvalidateRequerySuggested();

            int askedPage = _pageIndex;
            Task.Run(() =>
            {
                ReadRecordQueryResult result;
                try { result = store.Query(query, askedPage, PageSize); }
                catch { result = new ReadRecordQueryResult(); }

                UiInvoke(() => ApplyQueryResult(result, askedPage, version));
            });
        }

        /// <summary>
        /// UI 线程应用查询结果：丢弃过期版本；页号因记录被清理而越界时夹到末页重查。
        /// </summary>
        private void ApplyQueryResult(ReadRecordQueryResult result, int askedPage, int version)
        {
            if (version != _queryVersion) return;
            if (result == null) result = new ReadRecordQueryResult();

            long total = result.TotalCount;
            int totalPages = Math.Max(1, (int)Math.Min(int.MaxValue, Math.Ceiling(total / (double)PageSize)));

            if (askedPage > 0 && askedPage >= totalPages)
            {
                // 翻页期间旧记录被清理导致页号越界：夹到末页重查一次（IsQuerying 保持 true，不闪）
                QueryPage(totalPages - 1, _activeQuery);
                return;
            }

            HitCount = total;
            RecCount = result.RecCount;
            ErrCount = result.ErrCount;
            CarrierCount = result.CarrierCount;
            _totalPages = totalPages;
            _hasResult = total > 0;

            PageRows.Clear();
            if (result.Records != null)
            {
                for (int i = 0; i < result.Records.Count; i++)
                    PageRows.Add(new RecordRowViewModel(result.Records[i]));
            }

            IsQuerying = false;
            RaiseAll(nameof(HasResult), nameof(IsEmpty), nameof(IsNormal),
                     nameof(PageText), nameof(PageSummaryText));
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// 某条记录是否满足给定查询条件（与 <see cref="ReadRecordStore"/> 的 SQL 条件保持同一口径：
        /// 时间是否闭合到整分钟、载体去前导 X/x 后 Ordinal 子串匹配、工位精确匹配、结果精确匹配）。
        /// </summary>
        private static bool Matches(ReadRecordQuery q, ReadRecord r)
        {
            if (r == null) return false;
            if (q == null) return true;

            if (q.From.HasValue && r.ReadAt < q.From.Value) return false;
            if (q.To.HasValue && q.To.Value <= DateTime.MaxValue.AddMinutes(-1) &&
                r.ReadAt > q.To.Value.AddMinutes(1).AddTicks(-1))
                return false;

            string carrier = q.CarrierFilter == null ? "" : q.CarrierFilter.Trim();
            if (carrier.StartsWith("X", StringComparison.Ordinal) || carrier.StartsWith("x", StringComparison.Ordinal))
                carrier = carrier.Substring(1);
            if (carrier.Length > 0 &&
                (r.CarrierId == null || r.CarrierId.IndexOf(carrier, StringComparison.Ordinal) < 0))
                return false;

            if (!string.IsNullOrEmpty(q.StationId) &&
                !string.Equals(r.StationId, q.StationId, StringComparison.Ordinal))
                return false;

            if (q.Result.HasValue && r.MesResult != q.Result.Value) return false;

            return true;
        }

        /// <summary>
        /// 追加一条新记录：只处理"停在第 1 页、命中当前查询条件、且不在查询中"的情况，
        /// 直接插到首屏顶部并递增命中数；其余情况等下次查询/翻页从库里取。
        /// </summary>
        private void AppendRecord(ReadRecord record)
        {
            if (record == null) return;

            // 查询在途时先不插：等本次查询结果回来统一刷新，避免本地插入被迟到结果覆盖造成闪动
            if (IsQuerying) return;
            if (_pageIndex != 0) return;
            if (!Matches(_activeQuery, record)) return;

            PageRows.Insert(0, new RecordRowViewModel(record));
            while (PageRows.Count > PageSize)
                PageRows.RemoveAt(PageRows.Count - 1);

            HitCount = _hitCount + 1;
            if (record.MesResult == MesResult.Rec) RecCount = _recCount + 1;
            else if (record.MesResult == MesResult.Err) ErrCount = _errCount + 1;

            _totalPages = Math.Max(1, (int)Math.Min(int.MaxValue, Math.Ceiling(_hitCount / (double)PageSize)));
            _hasResult = true;

            RaiseAll(nameof(HasResult), nameof(IsEmpty), nameof(IsNormal),
                     nameof(PageText), nameof(PageSummaryText));
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>更新已有记录（收到 REC/ERR 后）：当前页有这一行就刷新它。</summary>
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

        private void PrevPage()
        {
            if (_pageIndex <= 0 || IsQuerying) return;
            QueryPage(_pageIndex - 1, _activeQuery);
        }

        private void NextPage()
        {
            if (_pageIndex >= _totalPages - 1 || IsQuerying) return;
            QueryPage(_pageIndex + 1, _activeQuery);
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
            if (_isExporting) return;

            if (HitCount <= 0)
            {
                DialogService.ShowMessage(Loc.T("导出数据"), Loc.T("当前没有查询结果，无法导出。"));
                return;
            }

            int count = (int)Math.Min(HitCount, (long)int.MaxValue);
            bool? ok = DialogService.ShowExportDialog(count);
            if (ok != true) return;

            ReadRecordStore store = _host.ReadRecords;
            if (store == null || !store.IsReady)
            {
                DialogService.ShowMessage(Loc.T("导出失败"), Loc.T("文件写入失败，请检查磁盘空间与目录权限。"));
                return;
            }

            // 导出按最近一次查询固化的条件取全量（不受当前页/翻页影响）
            ReadRecordQuery query = _activeQuery ?? new ReadRecordQuery();
            _isExporting = true;

            Task.Run(() =>
            {
                string path = null;
                int exported = 0;
                try
                {
                    List<ReadRecord> list = store.QueryAll(query);
                    if (list != null && list.Count > 0)
                    {
                        // 导出保留 CSV（Excel 可直接打开，无需 EPPlus 依赖）
                        path = CsvExporter.ExportRecords(list, null);
                        exported = list.Count;
                    }
                }
                catch { }

                UiInvoke(() => FinishExport(path, exported));
            });
        }

        /// <summary>导出结束回 UI 线程提示（成功写日志 + 弹窗，失败弹失败原因）。</summary>
        private void FinishExport(string path, int exported)
        {
            _isExporting = false;

            if (string.IsNullOrEmpty(path))
            {
                DialogService.ShowMessage(Loc.T("导出失败"), Loc.T("文件写入失败，请检查磁盘空间与目录权限。"));
                return;
            }

            _main.Logs.AppendNotice(Loc.F("已导出 {0} 条记录到 {1}", exported, path));
            DialogService.ShowMessage(Loc.T("导出完成"), Loc.F("已导出 {0} 条记录到：", exported) + "\n" + path);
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
