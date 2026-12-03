using System.Windows;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 修改密码弹窗（顶栏账号菜单 → 修改密码）。
    ///
    /// <para>
    /// 【职责边界】弹窗只改当前账号密码，不处理退出登录/切换账号；
    /// 那些动作在顶栏账号下拉菜单里直接完成，不再需要"账号中心"聚合弹窗。
    /// </para>
    /// </summary>
    public partial class ChangePasswordDialog : Kaleidoscope.UI.Views.ChromeDialogWindow
    {
        public ChangePasswordDialog()
        {
            InitializeComponent();
        }

        private ChangePasswordViewModel ViewModel { get { return DataContext as ChangePasswordViewModel; } }

        private void OnChangePasswordClick(object sender, RoutedEventArgs e)
        {
            ChangePasswordViewModel vm = ViewModel;
            if (vm == null) return;

            bool ok = vm.ChangePassword(
                OldPasswordInput.Password,
                NewPasswordInput.Password,
                ConfirmPasswordInput.Password);

            if (!ok) return;

            // 成功后清空三个输入，避免密码框里留着明文
            OldPasswordInput.Clear();
            NewPasswordInput.Clear();
            ConfirmPasswordInput.Clear();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
