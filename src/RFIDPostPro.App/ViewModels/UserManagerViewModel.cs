using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Security;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 用户管理弹窗 VM（仅 dev 可打开）。
    ///
    /// <para>
    /// 【为什么列表用 ObservableCollection 而不是每次重建】重置密码/删除后要立刻反映
    /// 到界面；重建集合会让选中项丢失，操作员刚点的那一行"跳走了"，容易误删下一行。
    /// 这里只重载数据，不换集合实例。
    /// </para>
    ///
    /// <para>
    /// 【密码从哪来】与登录同样：PasswordBox 不能绑定，密码由弹窗 code-behind
    /// 传给 <see cref="AddUser"/> / <see cref="ResetPassword"/>，VM 不保存明文。
    /// </para>
    ///
    /// <para>
    /// 【谁能删】dev 是内置最高权限，<see cref="UserRowViewModel.CanDelete"/> 恒 false；
    /// 其余账号可删。删除前由 View 弹二次确认（VM 不做确认框——VM 不碰 UI）。
    /// </para>
    ///
    /// <para>
    /// 【与记住密码/登录历史联动】重置密码后该账号记住的密码作废（清掉）；
    /// 删除账号后同时清掉它的记住密码与登录历史，登录下拉里不留死账号。
    /// </para>
    /// </summary>
    public class UserManagerViewModel : ViewModelBase
    {
        private readonly UserAccountStore _store;
        private readonly LoginHistoryStore _history;

        private UserRowViewModel _selectedRow;
        private string _newUserName = "";
        private string _statusText = "";
        private bool _isError;

        public UserManagerViewModel(UserAccountStore store, LoginHistoryStore history)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));

            _store = store;
            _history = history;
            Rows = new ObservableCollection<UserRowViewModel>();
            // 角色选项：显示文本本地化，比较仍用固定中文常量（见下方 RoleAdminText）
            RoleOptions = new List<string> { Loc.T("普通账号"), Loc.T("管理员") };
            SelectedRoleOption = RoleOptions[0];

            RefreshCommand = new RelayCommand(Reload);
            DeleteCommand = new RelayCommand(DeleteSelected);

            Reload();
        }

        /// <summary>账号列表（dev 固定排第一，其余按创建顺序）。</summary>
        public ObservableCollection<UserRowViewModel> Rows { get; private set; }

        /// <summary>可创建的角色（不提供"最高权限"：dev 唯一）。</summary>
        public List<string> RoleOptions { get; private set; }

        public string SelectedRoleOption { get; set; }

        /// <summary>
        /// 当前选中角色的索引（0 = 普通账号，1 = 管理员）。
        /// <para>
        /// 【为什么用索引判角色】<see cref="RoleOptions"/> 里是<b>翻译后</b>的显示文本，
        /// 拿它跟中文比会在切语言后失效（"管理员" → "Administrator"）。
        /// 索引是稳定的，判断角色一律用这个属性。
        /// </para>
        /// </summary>
        public int SelectedRoleIndex
        {
            get
            {
                if (RoleOptions == null) return 0;
                int index = RoleOptions.IndexOf(SelectedRoleOption);
                return index < 0 ? 0 : index;
            }
        }

        /// <summary>新增账号的账号名（密码在 View 的 PasswordBox 里）。</summary>
        public string NewUserName
        {
            get { return _newUserName; }
            set { Set(ref _newUserName, value); }
        }

        /// <summary>当前选中行（右侧"重置密码/删除"作用于它）。</summary>
        public UserRowViewModel SelectedRow
        {
            get { return _selectedRow; }
            set
            {
                if (!Set(ref _selectedRow, value)) return;
                RaiseAll(nameof(HasSelection), nameof(SelectedName),
                         nameof(CanDeleteSelected), nameof(CanResetPassword));
            }
        }

        public bool HasSelection { get { return _selectedRow != null; } }
        public bool CanDeleteSelected { get { return _selectedRow != null && _selectedRow.CanDelete; } }
        public bool CanResetPassword { get { return _selectedRow != null; } }
        public string SelectedName { get { return _selectedRow == null ? "" : _selectedRow.Name; } }

        /// <summary>操作结果提示（成功/失败共用一条，配 IsError 决定颜色）。</summary>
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

        public ICommand RefreshCommand { get; private set; }
        public ICommand DeleteCommand { get; private set; }

        /// <summary>重载账号列表（保留尽量多的选中项：按账号名恢复）。</summary>
        public void Reload()
        {
            string keep = _selectedRow == null ? "" : _selectedRow.Name;

            Rows.Clear();
            UserRowViewModel restored = null;

            // dev 排第一：现场排障第一眼要看到最高权限账号是否还在
            IReadOnlyList<UserAccount> all = _store.LoadAll();
            UserRowViewModel dev = null;
            foreach (UserAccount a in all)
            {
                UserRowViewModel row = new UserRowViewModel(a);
                if (a.Role == UserRole.Developer)
                {
                    dev = row;
                    continue;
                }
                Rows.Add(row);
                if (string.Equals(row.Name, keep, StringComparison.OrdinalIgnoreCase)) restored = row;
            }
            if (dev != null) Rows.Insert(0, dev);
            if (restored == null && dev != null
                && string.Equals(dev.Name, keep, StringComparison.OrdinalIgnoreCase))
                restored = dev;

            SelectedRow = restored;
            Raise(nameof(StatusText));
            Raise(nameof(HasStatus));
        }

        /// <summary>
        /// 新增账号。成功返回 true 并清空账号输入框；失败把原因写进 StatusText。
        /// </summary>
        public bool AddUser(string password)
        {
            // 【为什么按索引判角色而不是比中文】选项文本会随语言变（"管理员"→"Administrator"），
            // 拿翻译后的文本比较会在切语言后失效。索引是稳定的：0=普通账号，1=管理员。
            UserRole role = (SelectedRoleIndex == 1) ? UserRole.Admin : UserRole.User;

            string error;
            bool ok = _store.AddUser(NewUserName, password, role, out error);
            if (!ok)
            {
                SetStatus(error, true);
                return false;
            }

            string created = (NewUserName ?? "").Trim();
            NewUserName = "";
            SetStatus(Loc.F("已创建账号「{0}」（{1}）。", created, UserAccountStore.RoleText(role)), false);
            Reload();
            SelectByName(created);
            return true;
        }

        /// <summary>重置选中账号的密码（dev 与 admin 的密码都能在这里重置）。</summary>
        public bool ResetPassword(string password)
        {
            if (_selectedRow == null)
            {
                SetStatus(Loc.T("请先在左侧选择一个账号。"), true);
                return false;
            }

            string error;
            if (!_store.SetPassword(_selectedRow.Name, password, out error))
            {
                SetStatus(error, true);
                return false;
            }

            // 重置后旧密码对应的「记住密码」失效，立即清掉
            if (_history != null) _history.ClearPassword(_selectedRow.Name);

            SetStatus(Loc.F("已重置「{0}」的密码，立即生效。", _selectedRow.Name), false);
            return true;
        }

        /// <summary>删除选中账号（View 负责二次确认）。</summary>
        public void DeleteSelected()
        {
            if (_selectedRow == null)
            {
                SetStatus(Loc.T("请先在左侧选择一个账号。"), true);
                return;
            }

            string name = _selectedRow.Name;
            string error;
            if (!_store.DeleteUser(name, out error))
            {
                SetStatus(error, true);
                return;
            }

            // 删除账号：清掉它的记住密码与登录历史，登录下拉里不留死账号
            if (_history != null)
            {
                _history.ClearPassword(name);
                _history.Forget(name);
            }

            SetStatus(Loc.F("已删除账号「{0}」。", name), false);
            SelectedRow = null;
            Reload();
        }

        /// <summary>按名字选中一行（新增账号后自动定位，方便继续重置密码）。</summary>
        private void SelectByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            foreach (UserRowViewModel row in Rows)
            {
                if (string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedRow = row;
                    return;
                }
            }
        }

        private void SetStatus(string text, bool isError)
        {
            IsError = isError;
            StatusText = text;
        }
    }

    /// <summary>用户管理列表的一行。</summary>
    public class UserRowViewModel
    {
        public UserRowViewModel(UserAccount account)
        {
            Name = (account.Name ?? "").Trim();
            Role = account.Role;
            BuiltIn = account.BuiltIn;
            RoleText = UserAccountStore.RoleText(account.Role);
        }

        public string Name { get; private set; }
        public UserRole Role { get; private set; }
        public bool BuiltIn { get; private set; }
        public string RoleText { get; private set; }

        /// <summary>dev 是最高权限、内置账号，不可删除；其余可删。</summary>
        public bool CanDelete { get { return Role != UserRole.Developer && !BuiltIn; } }

        /// <summary>角色标签（列表里用胶囊展示，Tone 走语义色）。</summary>
        public string RoleTone
        {
            get
            {
                switch (Role)
                {
                    case UserRole.Developer: return "Warn";
                    case UserRole.Admin: return "Info";
                    default: return "Plain";
                }
            }
        }
    }
}
