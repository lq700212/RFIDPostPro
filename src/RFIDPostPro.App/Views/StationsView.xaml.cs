using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 工位映射页（逻辑见 <see cref="ViewModels.StationsViewModel"/>）。
    ///
    /// <para>
    /// 【为什么事件写在 code-behind】单元格输入框需要"回车提交并跳到下一行、
    /// Esc 撤销、点一下全选"这类纯视图行为。做成附加行为或命令会引入一层
    /// 额外的交互对象，收益不抵复杂度；这里只做转发，校验与落盘全在 VM。
    /// </para>
    /// </summary>
    public partial class StationsView : UserControl
    {
        public StationsView()
        {
            InitializeComponent();
        }

        private void MappingCell_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box == null || box.Name != "StationIdBox") return;

            // 工位号只有 4 位：点一下全选，直接输入覆盖。
            // 否则光标落在末尾时再输入会被 MaxLength 挡住，看起来像"点不动"。
            if (!box.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                box.Focus();
            }
            box.SelectAll();
        }

        private void MappingCell_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box != null && box.Name == "StationIdBox") box.SelectAll();
        }

        private void MappingCell_LostFocus(object sender, RoutedEventArgs e)
        {
            Commit(sender as TextBox);
        }

        private void MappingCell_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box == null) return;

            if (e.Key == Key.Enter)
            {
                Commit(box);
                e.Handled = true;

                // 跳到下一行同一列，方便连续录入 48 个口。
                box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));
            }
            else if (e.Key == Key.Escape)
            {
                MappingRowViewModel row = GetRow(box);
                if (row != null)
                {
                    if (box.Name == "StationIdBox") row.RevertStationId();
                    else row.RevertStationName();
                }

                BindingExpression binding = box.GetBindingExpression(TextBox.TextProperty);
                if (binding != null) binding.UpdateTarget();

                e.Handled = true;
            }
        }

        private static MappingRowViewModel GetRow(TextBox box)
        {
            return box == null ? null : box.DataContext as MappingRowViewModel;
        }

        private static void Commit(TextBox box)
        {
            MappingRowViewModel row = GetRow(box);
            if (row == null) return;

            if (box.Name == "StationIdBox") row.CommitStationId();
            else row.CommitStationName();
        }
    }
}
