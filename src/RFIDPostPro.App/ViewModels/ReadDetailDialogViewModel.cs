using System;
using System.Collections.Generic;
using System.Windows.Input;
using RFIDPostPro.Domain.Entities;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 「读取明细」弹窗 VM——总览页「今日读取」与工位行数字点开后的预览。
    ///
    /// <para>
    /// 【为什么显示内存快照而不是查落盘】总览的「今日读取」计数与明细只统计<b>本次运行</b>
    /// 产生的记录（弹窗与 KPI 同源，同一个 RecordProduced 事件流，保证"数字是几条、点开就是
    /// 几条"）。完整读取记录已由 AppHost 落盘到 SQLite（data\read-records.db），要查历史或
    /// 跨天记录请到「数据查询」页；底栏已明确提示，不让现场误以为数据丢了。
    /// </para>
    ///
    /// <para>
    /// 【为什么是快照】弹窗打开那一刻把记录整理成行（最新在上），之后 MES 回包
    /// 只更新主界面流水，不回写已打开的弹窗——避免用户在读一张边变边跳的表。
    /// 需要最新状态直接关掉重开，成本很低。
    /// </para>
    /// </summary>
    public class ReadDetailDialogViewModel : ViewModelBase
    {
        private bool _isEmpty;
        private string _subtitleText;
        private string _summaryText;
        private string _emptyTitle;
        private string _emptyHint;
        private bool _showTruncation;
        private string _truncationText;

        /// <param name="date">明细所属日期（副标题用）。</param>
        /// <param name="scopeText">范围文案（"全部工位" / "0002 2号站"）。</param>
        /// <param name="isAllStations">是否全部工位（决定空态文案）。</param>
        /// <param name="rows">已按时间倒序整理好的行（最新在上）。</param>
        /// <param name="todayTotal">今日累计条数（含超出缓存上限的部分，只用于截断提示）。</param>
        /// <param name="truncated">明细缓存是否已截断。</param>
        public ReadDetailDialogViewModel(DateTime date, string scopeText, bool isAllStations,
                                         IList<ReadDetailRowViewModel> rows,
                                         long todayTotal, bool truncated)
        {
            Rows = rows ?? new List<ReadDetailRowViewModel>();
            _isEmpty = Rows.Count == 0;

            int rec = 0, err = 0, pending = 0, skipped = 0;
            for (int i = 0; i < Rows.Count; i++)
            {
                switch (Rows[i].OutcomeKind)
                {
                    case "Rec": rec++; break;
                    case "Err": err++; break;
                    case "Skip": skipped++; break;
                    default: pending++; break;
                }
            }

            _subtitleText = Loc.F("{0} · {1} · 共 {2} 条",
                date.ToString("yyyy-MM-dd"), scopeText, Rows.Count.ToString("N0"));

            // 统计只覆盖"当前明细可见范围"。四个数固定显示（哪怕是 0），
            // 现场一眼看到"失败 0"比"没有这一项"更安心，也避免摘要行宽度跳动。
            _summaryText = Loc.F("REC {0} · ERR {1} · 待确认 {2} · 未上报 {3}",
                rec.ToString("N0"), err.ToString("N0"),
                pending.ToString("N0"), skipped.ToString("N0"));

            _emptyTitle = isAllStations ? Loc.T("今天还没有读到任何载体") : Loc.T("这个工位今天还没有读取记录");
            _emptyHint = isAllStations
                ? Loc.T("采集运行后，每次读到载体都会在这里按时间倒序列出。")
                : Loc.T("该工位的读点读到载体后，明细会出现在这里。");

            _showTruncation = truncated;
            if (!truncated)
            {
                _truncationText = "";
            }
            else if (isAllStations)
            {
                _truncationText = Loc.F("今日累计 {0} 条，明细只保留最近 {1} 条",
                    todayTotal.ToString("N0"),
                    MainOverviewViewModel.MaxTodayRecords.ToString("N0"));
            }
            else
            {
                // 工位弹窗：缓存是全局的，截断后无法知道该工位真实总数，
                // 不要拿全局 todayTotal 冒充该工位条数（会被现场当成"这个工位读了 5 万条"）。
                _truncationText = Loc.F("明细只保留最近 {0} 条读取，该工位早期记录可能未显示",
                    MainOverviewViewModel.MaxTodayRecords.ToString("N0"));
            }

            CloseCommand = new RelayCommand(() =>
            {
                EventHandler handler = CloseRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            });
        }

        /// <summary>明细行（最新在上）。用 IList 而不是 ObservableCollection：打开后不再增删。</summary>
        public IList<ReadDetailRowViewModel> Rows { get; private set; }

        /// <summary>没有记录时显示空态（正向布尔，直接绑 BoolToVis；不要用 InverseBool 绑 Visibility）。</summary>
        public bool IsEmpty
        {
            get { return _isEmpty; }
        }

        public string SubtitleText
        {
            get { return _subtitleText; }
        }

        public string SummaryText
        {
            get { return _summaryText; }
        }

        public string EmptyTitle
        {
            get { return _emptyTitle; }
        }

        public string EmptyHint
        {
            get { return _emptyHint; }
        }

        public bool ShowTruncation
        {
            get { return _showTruncation; }
        }

        public string TruncationText
        {
            get { return _truncationText; }
        }

        public ICommand CloseCommand { get; private set; }

        /// <summary>请求关窗（View 订阅后 Close；VM 不碰 Window）。</summary>
        public event EventHandler CloseRequested;
    }

    /// <summary>
    /// 读取明细一行。
    /// <para>
    /// 【为什么属性现算而不是构造函数预生成字符串】单日峰值 3 万条，
    /// 若构建时给每行都格式化时间/工位/载体，打开弹窗要分配十几万个字符串。
    /// ListBox 开了虚拟化，只会为可见的十几行创建容器、读取这些 getter，
    /// 打开弹窗基本是瞬时的。
    /// </para>
    /// </summary>
    public class ReadDetailRowViewModel : ViewModelBase
    {
        private readonly ReadRecord _record;

        public ReadDetailRowViewModel(ReadRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            _record = record;
        }

        /// <summary>读取时刻（含毫秒：MES 对账时毫秒是唯一不歧义的时间戳）。</summary>
        public string TimeText
        {
            get { return _record.ReadAt.ToString("HH:mm:ss.fff"); }
        }

        /// <summary>工位编号 + 逐口工位名称（记录自带的那份，和映射页口径一致）。</summary>
        public string StationText
        {
            get
            {
                string id = _record.StationId;
                string name = _record.StationName;

                if (string.IsNullOrWhiteSpace(name))
                    return string.IsNullOrWhiteSpace(id) ? "—" : id;
                if (string.IsNullOrWhiteSpace(id))
                    return name;

                return id + " " + name;
            }
        }

        public string CarrierText
        {
            get
            {
                return string.IsNullOrWhiteSpace(_record.CarrierId)
                    ? "—"
                    : "X" + _record.CarrierId;
            }
        }

        /// <summary>来源（设备名/天线口），如"设备二/天线3"。</summary>
        public string SourceText
        {
            get
            {
                string text = _record.SourceText;
                return string.IsNullOrWhiteSpace(text) ? "—" : text;
            }
        }

        /// <summary>结果分类：Rec / Err / Skip / Pending（摘要统计与胶囊色共用一套判定）。</summary>
        public string OutcomeKind
        {
            get
            {
                if (_record.MesResult == MesResult.Rec) return "Rec";
                if (_record.MesResult == MesResult.Err) return "Err";
                if (_record.Status == ReadStatus.Skipped) return "Skip";
                if (_record.Status == ReadStatus.Failed) return "Err";
                return "Pending";
            }
        }

        public string ResultText
        {
            get
            {
                switch (OutcomeKind)
                {
                    case "Rec": return "REC";
                    case "Err": return _record.MesResult == MesResult.Err ? "ERR" : Loc.T("失败");
                    case "Skip": return Loc.T("未上报");
                    default: return _record.ResendCount > 0 ? Loc.T("重发中") : Loc.T("待确认");
                }
            }
        }

        /// <summary>胶囊语义档（Ok / Ng / Plain），与数据查询页同一口径。</summary>
        public string ResultTone
        {
            get
            {
                string kind = OutcomeKind;
                if (kind == "Rec") return "Ok";
                if (kind == "Err") return "Ng";
                return "Plain";
            }
        }

        /// <summary>是否最后一行（去掉下边框，设计稿 .fl:last-child）。构建时设置一次。</summary>
        public bool IsLast { get; set; }
    }
}
