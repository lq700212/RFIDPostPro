using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.App.Services;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 危险操作确认弹窗 VM（设计稿 dlg-confirm-clear，440×200）。
    ///
    /// <para>
    /// 【设计要点】Docs/07 §4.5：弹窗里必须明确写"不可撤销"和"会丢什么"。
    /// 只说"确定吗？"的确认框等于没有——用户会条件反射地点确定。
    /// 所以正文由调用方传入，必须包含具体后果。
    /// </para>
    /// </summary>
    public class ConfirmDialogViewModel : ViewModelBase
    {
        public ConfirmDialogViewModel(string title, string message)
        {
            Title = title ?? Loc.T("确认");
            Message = message ?? "";

            ConfirmCommand = new RelayCommand(() => { DialogResult = true; RaiseClose(); });
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
        }

        public string Title { get; private set; }

        public string Message { get; private set; }

        public bool? DialogResult { get; set; }

        public ICommand ConfirmCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        public event EventHandler CloseRequested;

        private void RaiseClose()
        {
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }
    }

    /// <summary>
    /// 统一消息弹窗 VM（替代系统 MessageBox，见 <see cref="Views.MessageDialog"/>）。
    ///
    /// <para>
    /// 【为什么需要 Glyph】不同语义的提示要有视觉区分：
    /// 信息是 i、警告是 ⚠、错误是 ✕。颜色也从主题取（信息用主色、警告用琥珀、错误用红），
    /// 这样即使不看文字也能一眼分辨"这是提示还是出事了"。
    /// </para>
    /// </summary>
    public class MessageDialogViewModel : ViewModelBase
    {
        private readonly Action _close;

        public MessageDialogViewModel(string title, string message, MessageBoxImage icon, Action close)
        {
            Title = string.IsNullOrWhiteSpace(title) ? Loc.T("提示") : title;
            Message = message ?? "";
            _close = close;

            switch (icon)
            {
                case MessageBoxImage.Warning:
                    Glyph = "⚠";
                    GlyphBrush = ThemeService.GetBrush("WarnBrush");
                    break;
                case MessageBoxImage.Error:
                    Glyph = "✕";
                    GlyphBrush = ThemeService.GetBrush("NgBrush");
                    break;
                default:
                    Glyph = "i";
                    GlyphBrush = ThemeService.GetBrush("PrimaryBrush");
                    break;
            }

            CloseCommand = new RelayCommand(() =>
            {
                if (_close != null) _close();
            });
        }

        public string Title { get; private set; }

        public string Message { get; private set; }

        /// <summary>语义图标字符（i / ⚠ / ✕）。</summary>
        public string Glyph { get; private set; }

        /// <summary>图标颜色（随语义走，主题键）。</summary>
        public Brush GlyphBrush { get; private set; }

        public ICommand CloseCommand { get; private set; }
    }

    /// <summary>
    /// 导出数据弹窗 VM（设计稿 dlg-export，480×290）。
    /// </summary>
    public class ExportDialogViewModel : ViewModelBase
    {
        private string _rangeText;
        private string _formatText;
        private string _targetPath;

        public ExportDialogViewModel(int recordCount)
        {
            _rangeText = Loc.F("当前查询结果（{0} 条）", recordCount.ToString("N0"));
            _formatText = Loc.T("CSV (.csv，Excel 可直接打开)");
            _targetPath = "data/exports/读取记录_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv";

            ConfirmCommand = new RelayCommand(() => { DialogResult = true; RaiseClose(); });
            CancelCommand = new RelayCommand(() => { DialogResult = false; RaiseClose(); });
        }

        public string RangeText
        {
            get { return _rangeText; }
            set { Set(ref _rangeText, value); }
        }

        public string FormatText
        {
            get { return _formatText; }
            set { Set(ref _formatText, value); }
        }

        public string TargetPath
        {
            get { return _targetPath; }
            set { Set(ref _targetPath, value); }
        }

        public bool? DialogResult { get; set; }

        public ICommand ConfirmCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }

        public event EventHandler CloseRequested;

        private void RaiseClose()
        {
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }
    }
}
