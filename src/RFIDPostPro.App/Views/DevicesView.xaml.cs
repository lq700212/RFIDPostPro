using System.Windows;
using System.Windows.Controls;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 设备与通讯页（设计稿 page=devices）。
    /// <para>
    /// 唯一的 code-behind 逻辑是折叠「通讯参数」：这是纯 View 展开状态，
    /// 不进 VM（不参与业务判断，也不需要跨页保持）。
    /// </para>
    /// </summary>
    public partial class DevicesView : UserControl
    {
        public DevicesView()
        {
            InitializeComponent();
        }

        private void OnToggleCommParams(object sender, RoutedEventArgs e)
        {
            if (CommBody == null) return;

            bool open = CommBody.Visibility != Visibility.Visible;
            CommBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

            // 箭头跟随展开状态（⌄ 收起 / ⌃ 展开）
            TextBlock chevron = FindChevron();
            if (chevron != null) chevron.Text = open ? "⌃" : "⌄";
        }

        private TextBlock FindChevron()
        {
            // 模板里的 Chevron 不是命名元素（Button.Template 内部），
            // 通过视觉树找第一个 "⌄"/"⌃" 的 TextBlock。
            return FindVisualChild<TextBlock>(CommHeaderButton,
                t => t.Text == "⌄" || t.Text == "⌃");
        }

        private static T FindVisualChild<T>(DependencyObject root,
            System.Predicate<T> match) where T : DependencyObject
        {
            if (root == null) return null;

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                T typed = child as T;
                if (typed != null && (match == null || match(typed))) return typed;

                T nested = FindVisualChild(child, match);
                if (nested != null) return nested;
            }
            return null;
        }
    }
}
