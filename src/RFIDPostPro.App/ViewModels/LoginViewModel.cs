using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Security;

using RFIDPostPro.App.Services.Localization;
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
        private static readonly IReadOnlyList<string> EmptyNames = new string[0];

        private readonly UserAccountStore _store;
        private readonly LoginHistoryStore _history;

        private string _userName = "";
        private string _errorText = "";

        /// <param name="store">账号仓储（校验密码）。</param>
        /// <param name="history">
        /// 登录历史仓储（回填上次账号、提供下拉列表）。允许为 null——
        /// 没有历史文件时退化成纯手输，登录流程不受影响。
        /// </param>
        public LoginViewModel(UserAccountStore store, LoginHistoryStore history)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            _store = store;
            _history = history;

            KnownUserNames = history == null ? EmptyNames : history.UserNames;
            // 默认填上次成功登录的账号：打开弹窗直接按密码回车即可
            _userName = history == null ? "" : history.LastUserName;
        }

        /// <summary>登录成功后的账号（失败时为 null）。</summary>
        public UserAccount LoggedInUser { get; private set; }

        /// <summary>
        /// 登录过的账号（最近在前）。登录框账号框右侧下拉的数据源；
        /// 只读快照，构造时取一次——弹窗关闭后每次重新打开都会重建 VM。
        /// </summary>
        public IReadOnlyList<string> KnownUserNames { get; private set; }

        /// <summary>是否有历史账号可选（控制下拉按钮可用性）。</summary>
        public bool HasKnownUsers { get { return KnownUserNames != null && KnownUserNames.Count > 0; } }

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
                ErrorText = Loc.T("请输入账号。");
                return false;
            }
            if (string.IsNullOrEmpty(password))
            {
                ErrorText = Loc.T("请输入密码。");
                return false;
            }

            UserAccount user = _store.Verify(name, password);
            if (user == null)
            {
                ErrorText = Loc.T("账号或密码不正确。");
                return false;
            }

            // 只有成功登录才进历史：输错账号不能污染下拉列表
            if (_history != null) _history.Remember(user.Name);

            LoggedInUser = user;
            ErrorText = "";
            return true;
        }
    }
}
