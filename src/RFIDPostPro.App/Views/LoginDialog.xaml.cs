using System;
using System.Windows;
using System.Windows.Controls;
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
            // 账号为空先填账号，否则直接把焦点给密码框（省一次 Tab）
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
