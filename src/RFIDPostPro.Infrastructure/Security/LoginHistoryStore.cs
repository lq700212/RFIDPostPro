using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Security
{
    /// <summary>
    /// 登录历史仓储：读写 <c>data/login-history.json</c>，记住登录过的账号与上次登录账号；
    /// 并按账号用 Windows DPAPI 加密保存「记住密码」（<c>data/remembered_账号小写.dat</c>）。
    ///
    /// <para>
    /// 【账号历史】只存非 dev 的账号名（登录框里本来就要显示），落盘只为省现场
    /// 每次手输。dev 是最高权限，<b>完全不记住</b>：不进历史、不写上次登录账号、
    /// 不保存密码；非 dev 登录成功时会顺带清掉 dev 的密码残留。
    /// </para>
    ///
    /// <para>
    /// 【为什么密码可以用 DPAPI 存】「记住密码」要求回填可逆，而 users.json 里只有
    /// SHA-256 哈希（不可逆）。这里用 Windows DPAPI（<see cref="ProtectedData"/>，
    /// 当前 Windows 用户凭据加密）按账号每个账号一个独立文件：拷走文件到别的机器/
    /// 别的账户解不开，也不需要自己管密钥；与公司 HJVision 项目同一口径。
    /// 明文只在本进程内解密后直接交给密码框，不写日志、不进 VM 字段。
    /// </para>
    ///
    /// <para>
    /// 【为什么独立文件而不是塞进 appsettings.json】登录历史是运行数据，不是运行配置：
    /// 配置页保存、主题切换都会整份重写 appsettings.json，混在一起容易出现
    /// "改设备配置把登录历史冲掉"这类问题。独立文件由本仓储独占读写，互不干扰。
    /// </para>
    ///
    /// <para>
    /// 【容错】文件缺失 / 损坏 / 无权限 / DPAPI 解密失败一律按"没记住"处理，绝不阻塞登录。
    /// 所有公开方法内部加锁，文件很小，可在 UI 线程直接调用。
    /// </para>
    /// </summary>
    public sealed class LoginHistoryStore
    {
        /// <summary>最多记住的账号数（足够覆盖现场几个角色，再多也没人选）。</summary>
        public const int MaxEntries = 8;

        /// <summary>记住密码文件名前缀（与账号小写拼接，落在 login-history.json 同目录，如 data\remembered_admin.dat）。</summary>
        public const string RememberedFilePrefix = "remembered_";

        private readonly object _lock = new object();
        private readonly string _filePath;
        private readonly string _rememberedDir;
        private readonly List<string> _userNames = new List<string>();

        /// <summary>上次成功登录的非 dev 账号（空串 = 从未登录过）。</summary>
        private volatile string _lastUserName = "";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        /// <summary>构造仓储并立即加载（加载失败按空历史处理）。</summary>
        /// <param name="filePath">历史文件路径（通常是 <c>data/login-history.json</c>）。</param>
        public LoginHistoryStore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException(LocCore.T("登录历史文件路径不能为空。"), nameof(filePath));

            _filePath = filePath;
            string dir = Path.GetDirectoryName(filePath);
            _rememberedDir = string.IsNullOrEmpty(dir) ? "." : dir;
            LoadCore();
            // 启动自愈：旧版可能留下 dev 的密码文件 / 历史条目，dev 完全不记住
            ClearDevResidue();
        }

        /// <summary>历史文件完整路径（排障用）。</summary>
        public string FilePath { get { return _filePath; } }

        /// <summary>记住密码文件所在目录（排障用）。</summary>
        public string RememberedDirectory { get { return _rememberedDir; } }

        /// <summary>上次成功登录的非 dev 账号（空串 = 从未登录）。</summary>
        public string LastUserName { get { return _lastUserName ?? ""; } }

        /// <summary>登录过的账号（最近登录在前，最多 <see cref="MaxEntries"/> 个；不含 dev）。</summary>
        public IReadOnlyList<string> UserNames
        {
            get
            {
                lock (_lock)
                {
                    return _userNames.ToArray();
                }
            }
        }

        /// <summary>
        /// dev 账号判定（忽略大小写与首尾空格）。dev 是最高权限，<b>完全不记住</b>：
        /// 不进历史、不写上次账号、不保存密码。
        /// </summary>
        public static bool IsDevUser(string userName)
        {
            return string.Equals((userName ?? "").Trim(), UserAccountStore.DeveloperName,
                                 StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 记录一次成功登录：账号去重（大小写不敏感）后移到最前，并记为"上次登录"。
        /// dev 或非法账号名直接忽略（原样返回）；写盘失败只丢历史，不影响本次登录结果。
        /// </summary>
        public void Remember(string userName)
        {
            string name = (userName ?? "").Trim();
            if (name.Length == 0) return;
            if (IsDevUser(name) || !UserAccountStore.IsValidAccountName(name)) return;

            lock (_lock)
            {
                for (int i = _userNames.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_userNames[i], name, StringComparison.OrdinalIgnoreCase))
                        _userNames.RemoveAt(i);
                }

                _userNames.Insert(0, name);
                while (_userNames.Count > MaxEntries)
                    _userNames.RemoveAt(_userNames.Count - 1);

                _lastUserName = name;
                SaveCore();
            }
        }

        /// <summary>
        /// 从登录历史中移除某账号（删除账号时联动）：列表去重清理，若它正是"上次登录"
        /// 则回落到列表第一个（列表空了就置空），并落盘。dev 本就不在历史里，调用无副作用。
        /// </summary>
        public void Forget(string userName)
        {
            string name = (userName ?? "").Trim();
            if (name.Length == 0) return;

            lock (_lock)
            {
                bool changed = false;
                for (int i = _userNames.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_userNames[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        _userNames.RemoveAt(i);
                        changed = true;
                    }
                }
                if (string.Equals(_lastUserName ?? "", name, StringComparison.OrdinalIgnoreCase))
                {
                    _lastUserName = _userNames.Count > 0 ? _userNames[0] : "";
                    changed = true;
                }
                if (changed) SaveCore();
            }
        }

        // =====================================================================
        // 记住密码（DPAPI 当前用户加密，按账号独立文件）
        // =====================================================================

        /// <summary>已保存记住密码的账号数（启动日志排障用；只数历史中合法非 dev 且密码文件存在的账号）。</summary>
        public int CountRememberedPasswords()
        {
            string[] names;
            lock (_lock)
            {
                names = _userNames.ToArray();
            }

            int count = 0;
            foreach (string name in names)
            {
                try
                {
                    if (File.Exists(PasswordFilePath(name))) count++;
                }
                catch
                {
                    // 统计失败不影响启动
                }
            }
            return count;
        }

        /// <summary>
        /// 清掉 dev 可能残留的记住密码与登录历史（构造自愈 / dev 登录成功 / 非 dev 登录成功时调）。
        /// dev 完全不记住：历史里不留名、不写上次账号、不留密码文件。
        /// </summary>
        public void ClearDevResidue()
        {
            ClearPassword(UserAccountStore.DeveloperName);
            Forget(UserAccountStore.DeveloperName);
        }

        /// <summary>
        /// 保存某账号的密码（DPAPI 当前用户加密）。dev / 非法账号名 / 空密码拒绝保存
        /// （dev 还会顺手清掉可能存在的残留文件）；写盘或加密失败静默，不挡登录。
        /// </summary>
        public void SavePassword(string userName, string password)
        {
            string name = (userName ?? "").Trim();
            if (IsDevUser(name))
            {
                ClearPassword(name);
                return;
            }
            if (name.Length == 0 || !UserAccountStore.IsValidAccountName(name)) return;
            if (string.IsNullOrEmpty(password)) return;

            try
            {
                // 明文带上账号名：解密后校验账号一致，防止文件被改名后回填到别的账号
                string plain = name + "\n" + password;
                byte[] encrypted = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);

                lock (_lock)
                {
                    Directory.CreateDirectory(_rememberedDir);
                    File.WriteAllBytes(PasswordFilePath(name), encrypted);
                }
            }
            catch
            {
                // 记住密码是锦上添花，失败不挡登录
            }
        }

        /// <summary>
        /// 读取某账号记住的密码。dev / 非法账号名 / 文件不存在 / 解密失败 /
        /// 文件内账号对不上 / 密码为空，一律返回 false（当没记住处理）。
        /// </summary>
        public bool TryLoadPassword(string userName, out string password)
        {
            password = null;
            string name = (userName ?? "").Trim();
            if (name.Length == 0 || IsDevUser(name) || !UserAccountStore.IsValidAccountName(name))
                return false;

            try
            {
                string path = PasswordFilePath(name);
                byte[] encrypted;
                lock (_lock)
                {
                    if (!File.Exists(path)) return false;
                    encrypted = File.ReadAllBytes(path);
                }

                byte[] plainBytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string plain = Encoding.UTF8.GetString(plainBytes);
                int sep = plain.IndexOf('\n');
                if (sep < 0) return false;

                string savedUser = plain.Substring(0, sep);
                if (!string.Equals(savedUser, name, StringComparison.OrdinalIgnoreCase)) return false;

                string savedPassword = plain.Substring(sep + 1);
                if (savedPassword.Length == 0) return false;

                password = savedPassword;
                return true;
            }
            catch
            {
                password = null;
                return false;
            }
        }

        /// <summary>删除某账号记住的密码（取消勾选 / 改密 / 重置 / 删账号 / 清 dev 残留时调）。</summary>
        public void ClearPassword(string userName)
        {
            try
            {
                string name = (userName ?? "").Trim();
                if (name.Length == 0 || !UserAccountStore.IsValidAccountName(name)) return;

                string path = PasswordFilePath(name);
                lock (_lock)
                {
                    if (File.Exists(path)) File.Delete(path);
                }
            }
            catch
            {
                // 删除失败不阻塞登录/账号操作
            }
        }

        private string PasswordFilePath(string userName)
        {
            // 调用方已用 IsValidAccountName 把关：只剩字母数字_-., 文件名安全，统一小写
            return Path.Combine(_rememberedDir,
                RememberedFilePrefix + (userName ?? "").Trim().ToLowerInvariant() + ".dat");
        }

        // =====================================================================
        // 文件读写
        // =====================================================================

        /// <summary>落盘结构（属性名即 JSON 字段名）。</summary>
        private sealed class HistoryFile
        {
            public string LastUserName { get; set; }
            public List<string> UserNames { get; set; }
        }

        private void LoadCore()
        {
            _userNames.Clear();
            _lastUserName = "";
            bool cleaned = false;

            try
            {
                if (!File.Exists(_filePath)) return;

                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;

                HistoryFile parsed = JsonSerializer.Deserialize<HistoryFile>(json, JsonOptions);
                if (parsed == null) return;

                if (parsed.UserNames != null)
                {
                    foreach (string raw in parsed.UserNames)
                    {
                        string name = (raw ?? "").Trim();
                        if (name.Length == 0) continue;
                        if (IsDevUser(name) || !UserAccountStore.IsValidAccountName(name))
                        {
                            cleaned = true;
                            continue;
                        }
                        if (ContainsIgnoreCase(name)) continue;

                        _userNames.Add(name);
                        if (_userNames.Count >= MaxEntries)
                        {
                            cleaned = true; // 超出上限的旧项在写回时清掉
                            break;
                        }
                    }
                }

                string last = (parsed.LastUserName ?? "").Trim();
                if (last.Length > 0)
                {
                    if (IsDevUser(last) || !UserAccountStore.IsValidAccountName(last))
                    {
                        cleaned = true;
                    }
                    else
                    {
                        // 自愈：上次登录账号必须在列表里，否则插到最前（列表才是下拉的数据源）
                        if (!ContainsIgnoreCase(last))
                        {
                            _userNames.Insert(0, last);
                            if (_userNames.Count > MaxEntries)
                            {
                                _userNames.RemoveAt(_userNames.Count - 1);
                                cleaned = true;
                            }
                        }
                        _lastUserName = last;
                    }
                }

                if (_lastUserName.Length == 0 && _userNames.Count > 0)
                    _lastUserName = _userNames[0];
            }
            catch
            {
                // 文件损坏 / 无权限：按无历史处理，登录流程照常可用
                _userNames.Clear();
                _lastUserName = "";
                return;
            }

            // 旧文件里若混入 dev / 非法账号（或超出上限），加载时顺手清理回写，避免每次再过滤
            if (cleaned) SaveCore();
        }

        private bool ContainsIgnoreCase(string name)
        {
            foreach (string exist in _userNames)
            {
                if (string.Equals(exist, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void SaveCore()
        {
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                HistoryFile file = new HistoryFile
                {
                    LastUserName = _lastUserName,
                    UserNames = new List<string>(_userNames)
                };

                string json = JsonSerializer.Serialize(file, JsonOptions);
                // UTF-8 无 BOM：整个 data 目录口径一致，排障时肉眼可读
                File.WriteAllText(_filePath, json, new UTF8Encoding(false));
            }
            catch
            {
                // 历史写不进去不影响登录本身（最坏情况是下次仍要手输账号）
            }
        }
    }
}
