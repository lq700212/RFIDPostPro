using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 通讯诊断页（逻辑见 <see cref="ViewModels.DiagnosticsViewModel"/>）。
    ///
    /// <para>
    /// 【自动滚底】与日志页同样的"只在贴底时自动滚"策略——
    /// 工程师往上翻看某个异常帧时，新帧不该把他弹回底部。
    /// </para>
    /// </summary>
    public partial class DiagnosticsView : UserControl
    {
        public DiagnosticsView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DiagnosticsViewModel oldVm = e.OldValue as DiagnosticsViewModel;
            if (oldVm != null) oldVm.RowsAppended -= OnRowsAppended;

            DiagnosticsViewModel newVm = e.NewValue as DiagnosticsViewModel;
            if (newVm != null) newVm.RowsAppended += OnRowsAppended;
        }

        private void OnRowsAppended(object sender, EventArgs e)
        {
            ListBox list = TraceList;
            if (list == null) return;

            ScrollViewer sv = FindScrollViewer(list);
            if (sv == null) return;

            bool nearBottom = sv.VerticalOffset >= sv.ExtentHeight - sv.ViewportHeight - 60;
            if (!nearBottom) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { sv.ScrollToEnd(); } catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>
        /// 找 ListBox 模板内部的 ScrollViewer。
        /// <para>
        /// 【为什么不能在 XAML 里给 ScrollViewer 命名】ListBox 的 ScrollViewer
        /// 在 ControlTemplate 里，不属于本文件的命名域，x:Name 拿不到。
        /// </para>
        /// </summary>
        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;

            ScrollViewer sv = root as ScrollViewer;
            if (sv != null) return sv;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                ScrollViewer found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }
    }
}
