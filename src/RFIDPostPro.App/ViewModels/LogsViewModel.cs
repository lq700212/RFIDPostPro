using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;
using RFIDPostPro.Infrastructure.Logging;
using RFIDPostPro.Business;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 实时日志 VM（首屏右下"实时日志"面板 + 齿轮菜单"日志与数据"弹窗共用）。
    ///
    /// <para>
    /// 【原独立日志页已下线】日志是使用频率最高的信息，现在常驻运行总览页右下角；
    /// 历史数据查询收拢到顶栏"数据查询"一个入口。完整日志仍在文件里
    /// （data/logs/{日期}RunLog.txt），界面只负责"实时看"。
    /// </para>
    ///
    /// <para>
    /// 【自动滚动只在贴底时生效】Docs/07 设计稿 data-points 第 2 条：
    /// "实时追加时只在贴底状态自动滚"。如果用户在往上翻查历史，
    /// 新日志把他弹回底部是很恼人的——这是日志窗口的经典体验坑。
    /// 本 VM 只提供 <see cref="AutoScroll"/> 开关，是否贴底由 View 判断。
    /// </para>
    ///
    /// <para>
    /// 【两级缓冲：全量 + 视图】<see cref="_buffer"/> 存"最近 N 条原始行"，
    /// <see cref="Rows"/> 只是它按当前筛选条件过滤后的投影。
    /// 首轮目检抓获的 bug：早期版本切换级别筛选时直接 Rows.Clear()，
    /// 用户一切到 INFO 就什么都看不到了（历史被自己清掉）——
    /// 现在改条件只重建投影，原始数据不动。
    /// </para>
    ///
    /// <para>
    /// 【容量】界面最多保留 2000 行（再多渲染会卡）。
    /// 完整日志在文件里（data/logs/{日期}RunLog.txt），
    /// 界面只是"实时看"，不是"归档查"。
    /// </para>
    /// </summary>
    public class LogsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        /// <summary>界面最多渲染的行数（再多 WPF 会明显卡顿）。</summary>
        private const int MaxRows = 2000;

        /// <summary>原始缓冲上限：比视图大一点，这样切筛选还能看到稍早的历史。</summary>
        private const int MaxBuffer = 6000;

        /// <summary>全量原始行（未筛选）。筛选条件变化时从这里重建视图。</summary>
        private readonly List<LogRowViewModel> _buffer = new List<LogRowViewModel>();

        /// <summary>当前筛选后的视图（界面绑定这个）。</summary>
        public ObservableCollection<LogRowViewModel> Rows { get; private set; }

        /// <summary>
        /// 「全部级别」的稳定哨兵值。
        /// <para>
        /// 【为什么用常量】筛选逻辑是 <c>_levelFilter == "全部级别"</c>——
        /// 中文既当显示又当比较值，界面切英文后比较永远不成立、筛选静默失效。
        /// 内部统一用不可翻译的哨兵值，显示层经 FilterValue 转换器翻译。
        /// </para>
        /// </summary>
        private const string AllLevelsKey = "__all_levels__";

        private LocalizedOption _levelFilter;
        private string _keyword = "";
        private bool _autoScroll = true;

        private long _infoCount;
        private long _warnCount;
        private long _errorCount;

        public ObservableCollection<LocalizedOption> LevelOptions { get; private set; }

        public ICommand ClearViewCommand { get; private set; }
        public ICommand OpenFolderCommand { get; private set; }

        /// <summary>新行追加（View 订阅它判断是否要滚到底）。</summary>
        public event EventHandler RowAppended;

        public LogsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Rows = new ObservableCollection<LogRowViewModel>();
            LevelOptions = new ObservableCollection<LocalizedOption>
            {
                new LocalizedOption(AllLevelsKey, "全部级别"),
                new LocalizedOption("INFO", "INFO"),
                new LocalizedOption("WARN", "WARN"),
                new LocalizedOption("ERROR", "ERROR")
            };
            _levelFilter = LevelOptions[0];

            ClearViewCommand = new RelayCommand(ClearView);
            OpenFolderCommand = new RelayCommand(OpenFolder);

            if (host.Logger != null)
                host.Logger.EntryWritten += OnLogEntry;
        }

        /// <summary>
        /// 当前级别筛选（LocalizedOption：显示走 Display，比较走 Key）。
        /// <para>不能用裸字符串：中文既是显示值又是比较值，切语言后比较会静默失效。</para>
        /// </summary>
        public LocalizedOption LevelFilter
        {
            get { return _levelFilter; }
            set
            {
                if (!Set(ref _levelFilter, value)) return;
                RebuildFromBuffer();
            }
        }

        /// <summary>
        /// 语言切换后刷新下拉项的显示文本。
        /// <para>
        /// LocalizedOption.Display 是计算属性，但 WPF 不会自己知道"译文变了"，
        /// 必须逐个发 PropertyChanged，否则下拉里仍显示旧语言（本项目实测过）。
        /// </para>
        /// </summary>
        public void RefreshLanguage()
        {
            LocalizedOptions.RefreshAll(LevelOptions);
            Raise(nameof(LevelFilter));
        }

        public string Keyword
        {
            get { return _keyword; }
            set
            {
                if (!Set(ref _keyword, value)) return;
                RebuildFromBuffer();
            }
        }

        public bool AutoScroll
        {
            get { return _autoScroll; }
            set { Set(ref _autoScroll, value); }
        }

        public long InfoCount
        {
            get { return _infoCount; }
            private set { if (Set(ref _infoCount, value)) Raise(nameof(InfoCountText)); }
        }

        public long WarnCount
        {
            get { return _warnCount; }
            private set { if (Set(ref _warnCount, value)) Raise(nameof(WarnCountText)); }
        }

        public long ErrorCount
        {
            get { return _errorCount; }
            private set { if (Set(ref _errorCount, value)) Raise(nameof(ErrorCountText)); }
        }

        public string InfoCountText { get { return "INFO " + _infoCount.ToString("N0"); } }
        public string WarnCountText { get { return "WARN " + _warnCount.ToString("N0"); } }
        public string ErrorCountText { get { return "ERROR " + _errorCount.ToString("N0"); } }

        public string TodayText { get { return DateTime.Now.ToString("yyyy-MM-dd"); } }

        /// <summary>标题右侧的"共 N 行"——统计的是<b>当前视图</b>，与界面所见一致。</summary>
        public string HeaderSubText
        {
            get
            {
                if (_levelFilter != null && _levelFilter.Key == AllLevelsKey && string.IsNullOrWhiteSpace(_keyword))
                    return Loc.F("{0} 行", Rows.Count);
                return Loc.F("{0} 行 / 共 {1} 行", Rows.Count, _buffer.Count);
            }
        }

        /// <summary>
        /// 当前视图是否为空。
        /// <para>
        /// 【为什么要 Raise】首轮目检抓获：日志明明有 51 行，中间仍盖着"还没有日志"空态，
        /// 原因是 Rows 变化后没有通知 IsEmpty。现在每次增删行都显式 Raise。
        /// </para>
        /// </summary>
        public bool IsEmpty
        {
            get { return Rows.Count == 0; }
        }

        /// <summary>空态提示的第二行：区分"一条都没有"和"被筛选过滤掉了"。</summary>
        public string EmptyHintText
        {
            get
            {
                if (_buffer.Count == 0) return Loc.T("日志会在程序运行过程中实时追加");
                return Loc.T("当前筛选条件下没有匹配行，可放宽级别或清空关键词");
            }
        }

        public string LogFilePath
        {
            get
            {
                if (_host.Logger == null) return "";
                return Path.Combine(_host.Logger.Directory, DateTime.Now.ToString("yyyy-MM-dd") + "RunLog.txt");
            }
        }

        /// <summary>追加一条"通知"（业务侧事件，不写文件）。</summary>
        public void AppendNotice(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            LogEntry entry = new LogEntry();
            entry.Time = DateTime.Now;
            entry.Level = LogLevel.Info;
            entry.Message = message;
            OnLogEntry(null, entry);
        }

        private void OnLogEntry(object sender, LogEntry entry)
        {
            if (entry == null) return;

            // 业务事件在后台线程触发，必须封送
            UiInvoke(() =>
            {
                switch (entry.Level)
                {
                    case LogLevel.Error: ErrorCount++; break;
                    case LogLevel.Warn: WarnCount++; break;
                    default: InfoCount++; break;
                }

                LogRowViewModel row = new LogRowViewModel(entry);

                // ① 先进全量缓冲（不管当前筛选条件）
                _buffer.Add(row);
                while (_buffer.Count > MaxBuffer)
                    _buffer.RemoveAt(0);

                // ② 命中筛选才进视图
                if (!Matches(row))
                {
                    RaiseAll(nameof(HeaderSubText), nameof(EmptyHintText));
                    return;
                }

                Rows.Add(row);
                while (Rows.Count > MaxRows)
                    Rows.RemoveAt(0);

                RaiseAll(nameof(HeaderSubText), nameof(IsEmpty), nameof(EmptyHintText));

                EventHandler handler = RowAppended;
                if (handler != null)
                {
                    try { handler(this, EventArgs.Empty); }
                    catch { }
                }
            });
        }

        /// <summary>一行是否命中当前筛选条件（级别 + 关键词）。</summary>
        private bool Matches(LogRowViewModel row)
        {
            if (_levelFilter != null && _levelFilter.Key == "INFO" && row.Level != LogLevel.Info) return false;
            if (_levelFilter != null && _levelFilter.Key == "WARN" && row.Level != LogLevel.Warn) return false;
            if (_levelFilter != null && _levelFilter.Key == "ERROR" && row.Level != LogLevel.Error) return false;

            if (!string.IsNullOrWhiteSpace(_keyword))
            {
                if (row.Message == null ||
                    row.Message.IndexOf(_keyword.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// 筛选条件变化后从全量缓冲重建视图。
        /// <para>
        /// 【为什么不清空数据】早期版本这里 Rows.Clear()，切一次级别历史就没了。
        /// 正确做法是只重建投影（_buffer 不动），这样来回切筛选不丢任何行。
        /// </para>
        /// </summary>
        private void RebuildFromBuffer()
        {
            Rows.Clear();

            // 只取缓冲尾部 MaxRows 条，避免一次渲染几千行
            int start = Math.Max(0, _buffer.Count - MaxRows);
            for (int i = start; i < _buffer.Count; i++)
            {
                if (Matches(_buffer[i]))
                    Rows.Add(_buffer[i]);
            }

            RaiseAll(nameof(HeaderSubText), nameof(IsEmpty), nameof(EmptyHintText));

            // 重建后视图内容整体换了一遍，通知 View 滚到底（与自动滚动开关配合）
            EventHandler handler = RowAppended;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }

        private void ClearView()
        {
            bool? ok = DialogService.ShowConfirmClear(
                Loc.T("确认清空"),
                Loc.T("确定清空当前日志视图？\n清空后文件仍保留在日志目录，只是界面不再显示。"));
            if (ok != true) return;

            _buffer.Clear();
            Rows.Clear();
            InfoCount = 0;
            WarnCount = 0;
            ErrorCount = 0;
            RaiseAll(nameof(HeaderSubText), nameof(IsEmpty), nameof(EmptyHintText));
        }

        private void OpenFolder()
        {
            string dir = _host.Logger == null ? "" : _host.Logger.Directory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                DialogService.ShowMessage(Loc.T("打开目录"), Loc.F("日志目录尚不存在：{0}", dir));
                return;
            }

            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); }
            catch (Exception ex) { DialogService.ShowMessage(Loc.T("打开目录失败"), ex.Message); }
        }
    }

    /// <summary>日志页的一行。</summary>
    public class LogRowViewModel
    {
        public LogRowViewModel(LogEntry entry)
        {
            TimeText = entry.Time.ToString("HH:mm:ss");
            LevelText = entry.LevelText;
            Message = entry.Message;
            Level = entry.Level;
        }

        public string TimeText { get; private set; }
        public string LevelText { get; private set; }
        public string Message { get; private set; }
        public LogLevel Level { get; private set; }
    }
}
