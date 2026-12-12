using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 登录弹窗（逻辑见 <see cref="LoginViewModel"/>）。
    ///
    /// <para>
    /// 【密码只在这里读一次】PasswordBox 的 Password 不是依赖属性、不能绑定，
    /// 所以密码全程只存在于这个 code-behind → UserAccountStore.Verify 的调用链里，
    /// 不进 VM 字段、不进日志（LoginViewModel 注释有同样的说明）。
    /// </para>
    ///
    /// <para>
    /// 【登录失败不关窗】失败时保持弹窗打开、光标停在密码框并全选，
    /// 现场输错密码重试时不用重新点开登录框。
    /// </para>
    ///
    /// <para>
    /// 【账号历史下拉】账号框右侧 ▾ 展开历史账号（data/login-history.json），
    /// 选中即回填账号、焦点直接交到密码框；也可继续手输新账号。
    /// 历史只存账号名，不存密码。
    /// </para>
    /// </summary>
    public partial class LoginDialog : Kaleidoscope.UI.Views.ChromeDialogWindow
    {
        public LoginDialog()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private LoginViewModel ViewModel { get { return DataContext as LoginViewModel; } }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 默认账号已由 VM 从登录历史回填：有账号就直接进密码框（回车即登录），
            // 没有历史（首次使用）才让用户先输账号。
            LoginViewModel vm = ViewModel;
            if (vm != null && string.IsNullOrEmpty(vm.UserName))
            {
                UserNameBox.Focus();
                return;
            }
            PasswordInput.Focus();
        }

        private void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            LoginViewModel vm = ViewModel;
            if (vm != null) vm.ClearError();
        }

        /// <summary>
        /// 账号框右侧 ▾：展开/收起历史账号。
        /// 与主窗账号菜单同一做法（code-behind 直接控 IsOpen），
        /// 不靠按钮状态与 Popup 双向绑定——少一层状态，行为更好预测。
        /// </summary>
        private void OnHistoryClick(object sender, RoutedEventArgs e)
        {
            HistoryPopup.IsOpen = !HistoryPopup.IsOpen;
        }

        /// <summary>账号框里按 ↓ / F4 展开历史（与下拉框的习惯一致）。</summary>
        private void OnUserNameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Down && e.Key != Key.F4) return;

            LoginViewModel vm = ViewModel;
            if (vm == null || !vm.HasKnownUsers) return;

            HistoryPopup.IsOpen = true;
            e.Handled = true;
        }

        /// <summary>点历史账号：回填账号、收起下拉、焦点交给密码框。</summary>
        private void OnHistoryUserClick(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button == null) return;

            string name = button.DataContext as string;
            LoginViewModel vm = ViewModel;
            if (vm != null && !string.IsNullOrEmpty(name))
            {
                vm.UserName = name;
                vm.ClearError();
            }

            HistoryPopup.IsOpen = false;
            PasswordInput.Focus();
        }

        private void OnLoginClick(object sender, RoutedEventArgs e)
        {
            LoginViewModel vm = ViewModel;
            if (vm == null) return;

            if (vm.TryLogin(PasswordInput.Password))
            {
                DialogResult = true;
                Close();
                return;
            }

            // 失败：密码清空重输，焦点回到密码框
            PasswordInput.Clear();
            PasswordInput.Focus();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
