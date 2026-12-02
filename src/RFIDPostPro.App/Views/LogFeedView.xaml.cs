using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 首屏实时日志面板（原独立日志页的紧凑版，逻辑见 <see cref="LogsViewModel"/>）。
    ///
    /// <para>
    /// 【自动滚动只在贴底时生效】与诊断页同一策略：新行追加时先量当前滚动位置，
    /// 距底部不足 60px 才滚到底。用户往上翻查历史时，新日志不该把他弹回底部——
    /// 这是日志窗口最经典的体验坑（原日志页已踩过一次，这里直接沿用）。
    /// </para>
    ///
    /// <para>
    /// 【为什么在 code-behind 里做】滚动位置是纯 View 关注点，
    /// VM 不该知道界面上有没有 ScrollViewer。ListBox 的 ScrollViewer 在
    /// ControlTemplate 里，x:Name 拿不到，只能沿可视树递归查找。
    /// </para>
    /// </summary>
    public partial class LogFeedView : UserControl
    {
        public LogFeedView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            LogsViewModel vm = DataContext as LogsViewModel;
            if (vm == null || !vm.AutoScroll) return;
            ScrollToEnd();
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            LogsViewModel oldVm = e.OldValue as LogsViewModel;
            if (oldVm != null) oldVm.RowAppended -= OnRowAppended;

            LogsViewModel newVm = e.NewValue as LogsViewModel;
            if (newVm != null) newVm.RowAppended += OnRowAppended;
        }

        private void OnRowAppended(object sender, EventArgs e)
        {
            LogsViewModel vm = DataContext as LogsViewModel;
            if (vm == null || !vm.AutoScroll) return;

            ScrollViewer sv = FindScrollViewer(LogFeedList);
            if (sv == null) return;

            // 距底部不足 60px 才算"贴底"（用户正在往上翻时不打扰）
            bool nearBottom = sv.VerticalOffset >= sv.ExtentHeight - sv.ViewportHeight - 60;
            if (!nearBottom) return;

            ScrollToEnd();
        }

        /// <summary>延后到布局完成后再滚（否则 ExtentHeight 还是旧值）。</summary>
        private void ScrollToEnd()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    ScrollViewer sv = FindScrollViewer(LogFeedList);
                    if (sv != null) sv.ScrollToEnd();
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>
        /// 找 ListBox 模板内部的 ScrollViewer。
        /// <para>
        /// 【为什么不能在 XAML 里命名】ListBox 的 ScrollViewer 在 ControlTemplate 里，
        /// 不属于本文件的命名域，x:Name 拿不到。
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
