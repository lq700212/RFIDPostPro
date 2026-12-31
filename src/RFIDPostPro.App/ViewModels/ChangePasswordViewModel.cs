using System;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Security;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 修改密码弹窗 VM（顶栏账号菜单 → 修改密码）。
    ///
    /// <para>
    /// 【职责】只做一件事：改当前登录账号自己的密码。
    /// 用户管理、切换账号、退出登录都已从原「账号中心」拆到顶栏账号下拉菜单，
    /// 弹窗里不再承载这些入口（一个弹窗一个职责，菜单才是入口集合）。
    /// </para>
    ///
    /// <para>
    /// 【为什么改密要验原密码】登录态在内存里，谁都能走到这台工控机前点开改密；
    /// 不验原密码等于给了"任何人改掉当前登录账号密码"的机会。
    /// 改密成功后本 VM 不保存新密码（PasswordBox 读完即弃），并清掉该账号「记住密码」
    /// （旧密码已失效，留着下次回填会登录失败）。
    /// </para>
    /// </summary>
    public class ChangePasswordViewModel : ViewModelBase
    {
        private readonly UserAccountStore _store;
        private readonly UserAccount _user;
        private readonly LoginHistoryStore _history;

        private string _statusText = "";
        private bool _isError;

        public ChangePasswordViewModel(UserAccountStore store, UserAccount user, LoginHistoryStore history)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (user == null) throw new ArgumentNullException(nameof(user));

            _store = store;
            _user = user;
            _history = history;
        }

        public string UserName { get { return (_user.Name ?? "").Trim(); } }

        public string RoleText { get { return UserAccountStore.RoleText(_user.Role); } }

        /// <summary>角色胶囊语义色（dev=橙、admin=蓝、普通=灰），与用户管理列表/顶栏账号色同一口径。</summary>
        public string RoleTone
        {
            get
            {
                switch (_user.Role)
                {
                    case UserRole.Developer: return "Warn";
                    case UserRole.Admin: return "Info";
                    default: return "Plain";
                }
            }
        }

        /// <summary>改密结果提示。</summary>
        public string StatusText
        {
            get { return _statusText; }
            private set { if (Set(ref _statusText, value)) Raise(nameof(HasStatus)); }
        }

        public bool HasStatus { get { return !string.IsNullOrEmpty(_statusText); } }

        public bool IsError
        {
            get { return _isError; }
            private set { Set(ref _isError, value); }
        }

        /// <summary>
        /// 修改自己的密码。三个输入全部由 View 的 PasswordBox 传入。
        /// </summary>
        public bool ChangePassword(string oldPassword, string newPassword, string confirmPassword)
        {
            if (string.IsNullOrEmpty(oldPassword))
            {
                SetStatus(Loc.T("请输入原密码。"), true);
                return false;
            }
            if (newPassword != confirmPassword)
            {
                SetStatus(Loc.T("两次输入的新密码不一致。"), true);
                return false;
            }
            if (newPassword == oldPassword)
            {
                SetStatus(Loc.T("新密码不能与原密码相同。"), true);
                return false;
            }

            // 先验原密码：Verify 成功返回账号，失败 null（不区分原因，避免试密码探测）
            UserAccount check = _store.Verify(UserName, oldPassword);
            if (check == null)
            {
                SetStatus(Loc.T("原密码不正确。"), true);
                return false;
            }

            string error;
            if (!_store.SetPassword(UserName, newPassword, out error))
            {
                SetStatus(error, true);
                return false;
            }

            // 密码已变：旧密码对应的「记住密码」立即作废，清掉该账号记住的密码
            if (_history != null) _history.ClearPassword(UserName);

            SetStatus(Loc.T("密码已修改，下次登录请使用新密码。"), false);
            return true;
        }

        private void SetStatus(string text, bool isError)
        {
            IsError = isError;
            StatusText = text;
        }
    }
}
