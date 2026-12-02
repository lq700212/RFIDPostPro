using System;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Security;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 登录弹窗 VM。
    ///
    /// <para>
    /// 【密码为什么不放 VM 属性】WPF 的 PasswordBox 出于安全考虑不支持绑定 Password，
    /// 所以密码永远只在弹窗的 PasswordBox 里，点"登录"时由 code-behind 传给
    /// <see cref="TryLogin(string)"/>。VM 只保存账号名和错误提示，进程内不额外留明文。
    /// </para>
    ///
    /// <para>
    /// 【账号规则】账号名大小写不敏感（现场容易把 Admin 打成 admin），
    /// 密码区分大小写；空账号/空密码一律不通过。校验失败只说"账号或密码不正确"，
    /// 不区分"账号不存在"与"密码错误"——避免把账号是否存在暴露给试密码的人。
    /// </para>
    /// </summary>
    public class LoginViewModel : ViewModelBase
    {
        private readonly UserAccountStore _store;

        private string _userName = "";
        private string _errorText = "";

        public LoginViewModel(UserAccountStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            _store = store;
        }

        /// <summary>登录成功后的账号（失败时为 null）。</summary>
        public UserAccount LoggedInUser { get; private set; }

        /// <summary>账号名（界面可编辑；回车登录）。</summary>
        public string UserName
        {
            get { return _userName; }
            set
            {
                if (!Set(ref _userName, value)) return;
                // 用户一改账号就把上次的错误收起来，避免旧红字一直挂着
                if (HasError) ErrorText = "";
            }
        }

        /// <summary>错误提示（空串 = 不显示）。</summary>
        public string ErrorText
        {
            get { return _errorText; }
            private set
            {
                if (!Set(ref _errorText, value)) return;
                Raise(nameof(HasError));
            }
        }

        public bool HasError { get { return !string.IsNullOrEmpty(_errorText); } }

        /// <summary>清掉错误提示（用户重新输入时调，避免旧红字一直挂着）。</summary>
        public void ClearError()
        {
            if (HasError) ErrorText = "";
        }

        /// <summary>
        /// 尝试登录。
        /// </summary>
        /// <param name="password">密码（由弹窗从 PasswordBox 读出，不存 VM 字段）。</param>
        /// <returns>true = 登录成功，<see cref="LoggedInUser"/> 已赋值。</returns>
        public bool TryLogin(string password)
        {
            LoggedInUser = null;

            string name = (_userName ?? "").Trim();
            if (name.Length == 0)
            {
                ErrorText = "请输入账号。";
                return false;
            }
            if (string.IsNullOrEmpty(password))
            {
                ErrorText = "请输入密码。";
                return false;
            }

            UserAccount user = _store.Verify(name, password);
            if (user == null)
            {
                ErrorText = "账号或密码不正确。";
                return false;
            }

            LoggedInUser = user;
            ErrorText = "";
            return true;
        }
    }
}
