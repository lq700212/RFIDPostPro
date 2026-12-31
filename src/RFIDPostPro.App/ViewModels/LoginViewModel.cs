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
    /// 所以密码只在弹窗的 PasswordBox 里，点"登录"时由 code-behind 传给
    /// <see cref="TryLogin(string)"/>。需要「记住密码」回填时，VM 从仓储解密后
    /// 通过 <see cref="PasswordPrefillRequested"/> 事件把值交给弹窗填入密码框，
    /// 不在 VM 里保留密码字段。
    /// </para>
    ///
    /// <para>
    /// 【账号规则】账号名大小写不敏感（现场容易把 Admin 打成 admin），
    /// 密码区分大小写；空账号/空密码一律不通过。校验失败只说"账号或密码不正确"，
    /// 不区分"账号不存在"与"密码错误"——避免把账号是否存在暴露给试密码的人。
    /// </para>
    ///
    /// <para>
    /// 【记住密码与 dev 特例】按账号记住密码（DPAPI 当前用户加密，见
    /// <see cref="LoginHistoryStore"/>）；切换账号时回填密码并同步勾选状态。
    /// dev 是最高权限，<b>完全不记住</b>：不进登录历史、不写上次账号、不保存密码；
    /// 非 dev 登录成功时顺便清掉 dev 的残留记录。
    /// </para>
    /// </summary>
    public class LoginViewModel : ViewModelBase
    {
        private static readonly IReadOnlyList<string> EmptyNames = new string[0];

        private readonly UserAccountStore _store;
        private readonly LoginHistoryStore _history;

        private string _userName = "";
        private string _errorText = "";
        private bool _rememberPassword;

        /// <param name="store">账号仓储（校验密码）。</param>
        /// <param name="history">
        /// 登录历史仓储（回填上次账号、提供下拉列表、记住密码）。允许为 null——
        /// 没有历史文件时退化成纯手输且不记住密码，登录流程不受影响。
        /// </param>
        public LoginViewModel(UserAccountStore store, LoginHistoryStore history)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            _store = store;
            _history = history;

            KnownUserNames = history == null ? EmptyNames : history.UserNames;
            // 默认填上次成功登录的账号：打开弹窗直接按密码回车即可
            _userName = history == null ? "" : history.LastUserName;

            // 勾选状态跟随默认账号的记住密码情况；密码回填由弹窗 Loaded 时调 ApplyPrefill 触发
            SyncRememberState(_userName);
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

        /// <summary>账号名（界面可编辑；回车登录）。切换账号时同步回填对应密码并刷新勾选状态。</summary>
        public string UserName
        {
            get { return _userName; }
            set
            {
                if (!Set(ref _userName, value)) return;
                // 用户一改账号就把上次的错误收起来，避免旧红字一直挂着
                if (HasError) ErrorText = "";
                // 切换账号：有记住密码则回填并勾选，没有则清空并取消勾选
                PrefillPasswordForCurrentUser();
            }
        }

        /// <summary>是否记住当前账号的密码（勾选后登录成功才保存，未勾选登录成功则清除）。</summary>
        public bool RememberPassword
        {
            get { return _rememberPassword; }
            set { Set(ref _rememberPassword, value); }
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

        /// <summary>
        /// 请求弹窗把记住的密码填入密码框；参数为空串表示清空密码框。
        /// </summary>
        public event Action<string> PasswordPrefillRequested;

        /// <summary>弹窗 Loaded 时调用：把当前账号记住的密码回填到密码框（构造期没有视图订阅事件）。</summary>
        public void ApplyPrefill()
        {
            string password;
            bool has = TryLoadPasswordFor(_userName, out password);
            PasswordPrefillRequested?.Invoke(has ? password : "");
        }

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

            bool isDev = user.Role == UserRole.Developer || LoginHistoryStore.IsDevUser(user.Name);
            if (_history != null)
            {
                if (isDev)
                {
                    // dev 完全不记住：不进历史、不写上次账号、不保存密码，并清掉可能的旧残留
                    _history.ClearDevResidue();
                }
                else
                {
                    // 只有成功登录才进历史：输错账号不能污染下拉列表
                    _history.Remember(user.Name);
                    // 非 dev 登录成功即清掉 dev 可能残留的密码与历史
                    _history.ClearDevResidue();

                    // 勾选「记住密码」才保存当前账号；未勾选则清掉旧的记住密码
                    if (RememberPassword)
                        _history.SavePassword(user.Name, password);
                    else
                        _history.ClearPassword(user.Name);
                }
            }

            LoggedInUser = user;
            ErrorText = "";
            return true;
        }

        /// <summary>切换账号后刷新勾选并请求弹窗回填密码。</summary>
        private void PrefillPasswordForCurrentUser()
        {
            string password;
            bool has = TryLoadPasswordFor(_userName, out password);
            RememberPassword = has;
            PasswordPrefillRequested?.Invoke(has ? password : "");
        }

        /// <summary>只同步勾选状态，不触发密码回填事件（构造期用）。</summary>
        private void SyncRememberState(string userName)
        {
            string ignored;
            RememberPassword = TryLoadPasswordFor(userName, out ignored);
        }

        private bool TryLoadPasswordFor(string userName, out string password)
        {
            password = null;
            string name = (userName ?? "").Trim();
            if (_history == null || name.Length == 0) return false;
            if (LoginHistoryStore.IsDevUser(name)) return false;
            return _history.TryLoadPassword(name, out password) && !string.IsNullOrEmpty(password);
        }
    }
}
