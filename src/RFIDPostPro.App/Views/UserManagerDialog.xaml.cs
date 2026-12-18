using System.Windows;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 用户管理弹窗（逻辑见 <see cref="UserManagerViewModel"/>）。
    ///
    /// <para>
    /// 【密码只在 code-behind 读】PasswordBox 不能绑定，新增/重置密码都由这里
    /// 读出后一次性交给 VM → 仓储，不留在界面状态里。
    /// </para>
    ///
    /// <para>
    /// 【删除必须二次确认】账号删掉不可恢复，且删错人现场要重新配账号；
    /// 这里用统一的 <see cref="DialogService.ShowConfirmClear"/>，不用系统 MessageBox
    /// （与全项目弹窗同一套外观）。
    /// </para>
    /// </summary>
    public partial class UserManagerDialog : Kaleidoscope.UI.Views.ChromeDialogWindow
    {
        public UserManagerDialog()
        {
            InitializeComponent();
        }

        private UserManagerViewModel ViewModel { get { return DataContext as UserManagerViewModel; } }

        private void OnAddUserClick(object sender, RoutedEventArgs e)
        {
            UserManagerViewModel vm = ViewModel;
            if (vm == null) return;

            if (vm.AddUser(NewPasswordInput.Password))
                NewPasswordInput.Clear();

            // 失败时保留密码，方便改账号名后直接重试（密码没输错就不用重输）
        }

        private void OnResetPasswordClick(object sender, RoutedEventArgs e)
        {
            UserManagerViewModel vm = ViewModel;
            if (vm == null) return;

            if (vm.ResetPassword(ResetPasswordInput.Password))
                ResetPasswordInput.Clear();
        }

        private void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            UserManagerViewModel vm = ViewModel;
            if (vm == null || vm.SelectedRow == null) return;

            bool? ok = DialogService.ShowConfirmClear(
                Loc.T("删除账号"),
                Loc.F("确定删除账号「{0}」吗？\n\n删除后该账号无法登录，且不能恢复。", vm.SelectedRow.Name));
            if (ok != true) return;

            vm.DeleteSelected();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
