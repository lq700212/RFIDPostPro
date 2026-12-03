using System;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Security;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 账号中心弹窗 VM（顶部人物按钮 → 已登录时打开）。
    ///
    /// <para>
    /// 【职责】展示当前账号与角色、修改自己的密码、退出登录；
    /// dev 额外能看到"用户管理"入口（由 View 判断 <see cref="IsDeveloper"/> 显隐）。
    /// </para>
    ///
    /// <para>
    /// 【为什么改密要验原密码】登录态在内存里，谁都能走到这台工控机前点"账号中心"；
    /// 不验原密码等于给了"任何人改掉当前登录账号密码"的机会。
    /// 改密成功后本 VM 不保存新密码（PasswordBox 读完即弃）。
    /// </para>
    /// </summary>
    public class AccountViewModel : ViewModelBase
    {
        private readonly UserAccountStore _store;
        private readonly UserAccount _user;

        private string _statusText = "";
        private bool _isError;

        public AccountViewModel(UserAccountStore store, UserAccount user)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (user == null) throw new ArgumentNullException(nameof(user));

            _store = store;
            _user = user;
        }

        public string UserName { get { return (_user.Name ?? "").Trim(); } }

        /// <summary>仓储引用（仅供账号中心打开"用户管理"时传 owner 用，界面不直接读写）。</summary>
        internal UserAccountStore Store { get { return _store; } }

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

        public bool IsDeveloper { get { return _user.Role == UserRole.Developer; } }

        /// <summary>改密/用户管理的结果提示。</summary>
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

        /// <summary>用户点了"退出登录"（View 关窗后由 MainViewModel 清登录态）。</summary>
        public bool LoggedOut { get; private set; }

        /// <summary>
        /// 修改自己的密码。三个输入全部由 View 的 PasswordBox 传入。
        /// </summary>
        public bool ChangePassword(string oldPassword, string newPassword, string confirmPassword)
        {
            if (string.IsNullOrEmpty(oldPassword))
            {
                SetStatus("请输入原密码。", true);
                return false;
            }
            if (newPassword != confirmPassword)
            {
                SetStatus("两次输入的新密码不一致。", true);
                return false;
            }
            if (newPassword == oldPassword)
            {
                SetStatus("新密码不能与原密码相同。", true);
                return false;
            }

            // 先验原密码：Verify 成功返回账号，失败 null（不区分原因，避免试密码探测）
            UserAccount check = _store.Verify(UserName, oldPassword);
            if (check == null)
            {
                SetStatus("原密码不正确。", true);
                return false;
            }

            string error;
            if (!_store.SetPassword(UserName, newPassword, out error))
            {
                SetStatus(error, true);
                return false;
            }

            SetStatus("密码已修改，下次登录请使用新密码。", false);
            return true;
        }

        /// <summary>标记退出登录（View 在关闭前调用）。</summary>
        public void MarkLoggedOut()
        {
            LoggedOut = true;
        }

        private void SetStatus(string text, bool isError)
        {
            IsError = isError;
            StatusText = text;
        }
    }
}
