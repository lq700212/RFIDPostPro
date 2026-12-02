using System.Windows;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 账号中心弹窗（逻辑见 <see cref="AccountViewModel"/>）。
    ///
    /// <para>
    /// 【关闭后的登录态】点"退出登录"会先 <see cref="AccountViewModel.MarkLoggedOut"/>
    /// 再关窗；DialogService.ShowAccount 把 LoggedOut 回传给 MainViewModel，
    /// 由它清空顶栏的账号显示。弹窗自己不改全局状态，避免两边各持一份。
    /// </para>
    /// </summary>
    public partial class AccountDialog : Kaleidoscope.UI.Views.ChromeDialogWindow
    {
        public AccountDialog()
        {
            InitializeComponent();
        }

        private AccountViewModel ViewModel { get { return DataContext as AccountViewModel; } }

        private void OnChangePasswordClick(object sender, RoutedEventArgs e)
        {
            AccountViewModel vm = ViewModel;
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

        private void OnOpenUserManagerClick(object sender, RoutedEventArgs e)
        {
            AccountViewModel vm = ViewModel;
            if (vm == null) return;

            DialogService.ShowUserManager(vm.Store, this);
        }

        private void OnLogoutClick(object sender, RoutedEventArgs e)
        {
            AccountViewModel vm = ViewModel;
            if (vm != null) vm.MarkLoggedOut();

            DialogResult = true;
            Close();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
