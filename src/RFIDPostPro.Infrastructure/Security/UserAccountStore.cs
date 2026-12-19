using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Security
{
    /// <summary>
    /// 账号仓储：读写 <c>data/users.json</c>，提供登录校验与账号增删改。
    ///
    /// <para>
    /// 【为什么放在 Infrastructure 而不是 App】<br/>
    /// 账号是"运行数据"，不是界面状态；放 App 里会让 ViewModel 直接碰文件、
    /// 也没法单测。仓储只做 IO + 哈希比对，权限判断留给上层（VM），分层清楚。
    /// </para>
    ///
    /// <para>
    /// 【出厂账号（硬性要求）】<br/>
    /// · <c>dev / dev123</c>：开发者最高权限，可增删任何账号、重置任何账号密码；
    ///   <b>dev 永不可删</b>（删掉现场就再也进不了用户管理，属于不可恢复事故）。<br/>
    /// · <c>admin / 123456</c>：客户现场管理员账号，可登录、可改自己的密码。<br/>
    /// 首次启动（或 users.json 被删）时自动播种；表里已有账号时只补 dev，
    /// admin 删除后不自动复活（与 HJVision 同口径，避免客户"删了又回来"的困惑）。
    /// </para>
    ///
    /// <para>
    /// 【密码为什么只存 SHA-256】<br/>
    /// 现场风险面是"配置文件被顺走看一眼"，不是互联网拖库；SHA-256（64 位小写 hex）
    /// 已足够且实现最直白，与公司 HJVision 项目同一口径，售后服务不用记两套规则。
    /// 空密码/空账号永远不通过，避免"坏数据=默认放行"。
    /// </para>
    ///
    /// <para>
    /// 【线程】所有公开方法内部加锁，可在 UI 线程直接调用（文件很小，读写毫秒级）。
    /// </para>
    /// </summary>
    public sealed class UserAccountStore
    {
        /// <summary>开发者账号名（最高权限、不可删除）。</summary>
        public const string DeveloperName = "dev";

        /// <summary>出厂管理员账号名。</summary>
        public const string AdminName = "admin";

        /// <summary>密码最小长度（新增账号与改密同一门槛）。</summary>
        public const int MinPasswordLength = 6;

        /// <summary>账号名最大长度（与 HJVision 的 IsValidAccountName 同口径）。</summary>
        public const int MaxAccountNameLength = 32;

        /// <summary>出厂 dev 密码 dev123 的哈希字面量（源码不出现明文）。</summary>
        public const string DeveloperHash0 =
            "87274af01876341455b32d805946f272871bb42effa6604dccf28bb027afa82b";

        /// <summary>出厂 admin 密码 123456 的哈希字面量。</summary>
        public const string AdminHash0 =
            "8d969eef6ecad3c29a3a629280e686cf0c3f5d5a86aff3ca12020c923adc6c92";

        private readonly object _lock = new object();
        private readonly string _filePath;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            // 角色以 "Admin"/"Developer" 字符串落盘：现场排障时肉眼可读，
            // 也避免以后枚举值调整把旧文件读错档。
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>构造仓储。</summary>
        /// <param name="filePath">账号文件路径（通常是 <c>data/users.json</c>）。</param>
        public UserAccountStore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException(LocCore.T("账号文件路径不能为空。"), nameof(filePath));
            _filePath = filePath;
        }

        /// <summary>账号文件完整路径（界面"打开数据目录"排障时用）。</summary>
        public string FilePath { get { return _filePath; } }

        // =====================================================================
        // 读取 / 播种
        // =====================================================================

        /// <summary>
        /// 确保出厂账号存在（幂等，主程序启动时调一次）：
        /// 表全空 → 写出 dev + admin；表非空 → 只补缺失的 dev（内置最高权限）。
        /// admin 是可删账号，删了不复活。
        /// </summary>
        public void EnsureSeeded()
        {
            lock (_lock)
            {
                try
                {
                    List<UserAccount> accounts = LoadCore();
                    if (accounts.Count == 0)
                    {
                        accounts.Add(new UserAccount
                        {
                            Name = AdminName,
                            PasswordHash = AdminHash0,
                            Role = UserRole.Admin,
                            BuiltIn = false
                        });
                        accounts.Add(new UserAccount
                        {
                            Name = DeveloperName,
                            PasswordHash = DeveloperHash0,
                            Role = UserRole.Developer,
                            BuiltIn = true
                        });
                        SaveCore(accounts);
                        return;
                    }

                    bool hasDev = false;
                    foreach (UserAccount a in accounts)
                    {
                        if (string.Equals((a.Name ?? "").Trim(), DeveloperName,
                                          StringComparison.OrdinalIgnoreCase))
                        {
                            hasDev = true;
                            break;
                        }
                    }
                    if (!hasDev)
                    {
                        accounts.Add(new UserAccount
                        {
                            Name = DeveloperName,
                            PasswordHash = DeveloperHash0,
                            Role = UserRole.Developer,
                            BuiltIn = true
                        });
                        SaveCore(accounts);
                    }
                }
                catch
                {
                    // 播种失败不影响程序启动（登录时文件不存在会再兜底播种）。
                }
            }
        }

        /// <summary>读出全部账号（按文件顺序；坏行自动丢弃，保证界面不会看到空名字）。</summary>
        public IReadOnlyList<UserAccount> LoadAll()
        {
            lock (_lock)
            {
                return LoadCore().AsReadOnly();
            }
        }

        /// <summary>账号是否存在（大小写不敏感）。</summary>
        public bool Exists(string name)
        {
            string target = (name ?? "").Trim();
            if (target.Length == 0) return false;
            lock (_lock)
            {
                foreach (UserAccount a in LoadCore())
                {
                    if (string.Equals((a.Name ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
        }

        // =====================================================================
        // 登录 / 改密 / 增删
        // =====================================================================

        /// <summary>
        /// 校验登录。成功返回命中的账号（调用方读 Role/Name），失败返回 null。
        /// 用户名大小写不敏感；密码做 SHA-256 后精确比对；空账号/空密码永不通过。
        /// </summary>
        public UserAccount Verify(string name, string password)
        {
            string target = (name ?? "").Trim();
            if (target.Length == 0) return null;
            if (string.IsNullOrEmpty(password)) return null;

            string hash = HashPassword(password);
            if (hash.Length == 0) return null;

            lock (_lock)
            {
                foreach (UserAccount a in LoadCore())
                {
                    if (!string.Equals((a.Name ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string stored = (a.PasswordHash ?? "").Trim();
                    if (stored.Length == 0) return null;                 // 坏行
                    if (!string.Equals(stored, hash, StringComparison.OrdinalIgnoreCase))
                        return null;
                    return a;
                }
                return null;
            }
        }

        /// <summary>
        /// 设置密码（重置或本人改密共用）。成功返回 true；账号不存在/密码过短返回 false。
        /// 写盘即生效，不需要重启。
        /// </summary>
        public bool SetPassword(string name, string newPassword, out string error)
        {
            string target = (name ?? "").Trim();
            if (target.Length == 0)
            {
                error = LocCore.T("请先选择账号。");
                return false;
            }
            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
            {
                error = LocCore.F("密码至少 {0} 位。", MinPasswordLength);
                return false;
            }

            lock (_lock)
            {
                List<UserAccount> accounts = LoadCore();
                foreach (UserAccount a in accounts)
                {
                    if (!string.Equals((a.Name ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase))
                        continue;

                    a.PasswordHash = HashPassword(newPassword);
                    if (!SaveCore(accounts))
                    {
                        error = LocCore.T("账号文件写入失败，请检查 data 目录权限。");
                        return false;
                    }
                    error = "";
                    return true;
                }
            }
            error = LocCore.T("账号不存在。");
            return false;
        }

        /// <summary>
        /// 新增账号。名称合法性、重名（大小写不敏感）、密码长度全部通过才落盘。
        /// 自定义账号默认普通权限；管理员权限由 <paramref name="role"/> 指定
        /// （只有 dev 能打开用户管理，因此这里不再单独校验操作者）。
        /// </summary>
        public bool AddUser(string name, string password, UserRole role, out string error)
        {
            string target = (name ?? "").Trim();
            if (!IsValidAccountName(target))
            {
                error = LocCore.F("账号名需 1~{0} 位，仅限字母、数字、下划线、点、减号。", MaxAccountNameLength);
                return false;
            }
            if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            {
                error = LocCore.F("密码至少 {0} 位。", MinPasswordLength);
                return false;
            }
            if (role == UserRole.Developer)
            {
                // dev 是唯一最高权限，不开放创建第二份；避免现场出现两个"最高权限"。
                error = LocCore.T("最高权限账号不可重复创建。");
                return false;
            }

            lock (_lock)
            {
                List<UserAccount> accounts = LoadCore();
                foreach (UserAccount a in accounts)
                {
                    if (string.Equals((a.Name ?? "").Trim(), target, StringComparison.OrdinalIgnoreCase))
                    {
                        error = LocCore.F("账号「{0}」已存在。", target);
                        return false;
                    }
                }

                accounts.Add(new UserAccount
                {
                    Name = target,
                    PasswordHash = HashPassword(password),
                    Role = role,
                    BuiltIn = false
                });

                if (!SaveCore(accounts))
                {
                    error = LocCore.T("账号文件写入失败，请检查 data 目录权限。");
                    return false;
                }
            }
            error = "";
            return true;
        }

        /// <summary>
        /// 删除账号。dev 不可删（内置最高权限）；其余账号删除后整表重写。
        /// </summary>
        public bool DeleteUser(string name, out string error)
        {
            string target = (name ?? "").Trim();
            if (target.Length == 0)
            {
                error = LocCore.T("请先选择账号。");
                return false;
            }
            if (string.Equals(target, DeveloperName, StringComparison.OrdinalIgnoreCase))
            {
                error = LocCore.T("dev 是最高权限账号，不能删除。");
                return false;
            }

            lock (_lock)
            {
                List<UserAccount> accounts = LoadCore();
                for (int i = 0; i < accounts.Count; i++)
                {
                    if (!string.Equals((accounts[i].Name ?? "").Trim(), target,
                                       StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (accounts[i].BuiltIn)
                    {
                        error = LocCore.T("内置账号不能删除。");
                        return false;
                    }

                    accounts.RemoveAt(i);
                    if (!SaveCore(accounts))
                    {
                        error = LocCore.T("账号文件写入失败，请检查 data 目录权限。");
                        return false;
                    }
                    error = "";
                    return true;
                }
            }
            error = LocCore.T("账号不存在。");
            return false;
        }

        // =====================================================================
        // 工具
        // =====================================================================

        /// <summary>
        /// 密码 SHA-256（64 位小写 hex）。空输入返回空串——不把"空密码"误判成
        /// 某个固定哈希。
        /// </summary>
        public static string HashPassword(string password)
        {
            if (string.IsNullOrEmpty(password)) return "";
            try
            {
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(password));
                    StringBuilder sb = new StringBuilder(bytes.Length * 2);
                    foreach (byte b in bytes) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 账号名合法性：1~32 位，只收字母/数字/_-.（与 HJVision 同口径）。
        /// 分号、空格、路径符一律拒——账号名会进日志与界面，避免产生解析歧义。
        /// </summary>
        public static bool IsValidAccountName(string name)
        {
            string u = (name ?? "").Trim();
            if (u.Length < 1 || u.Length > MaxAccountNameLength) return false;
            foreach (char c in u)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                          || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>角色显示名（界面/日志统一口径）。</summary>
        public static string RoleText(UserRole role)
        {
            switch (role)
            {
                case UserRole.Developer: return LocCore.T("最高权限");
                case UserRole.Admin: return LocCore.T("管理员");
                default: return LocCore.T("普通账号");
            }
        }

        // =====================================================================
        // 文件读写
        // =====================================================================

        /// <summary>读文件并清洗（去掉空名/空哈希的坏行与重名行，保序）。</summary>
        private List<UserAccount> LoadCore()
        {
            List<UserAccount> result = new List<UserAccount>();
            try
            {
                if (!File.Exists(_filePath)) return result;

                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return result;

                List<UserAccount> parsed =
                    JsonSerializer.Deserialize<List<UserAccount>>(json, JsonOptions);
                if (parsed == null) return result;

                foreach (UserAccount a in parsed)
                {
                    if (a == null) continue;
                    string name = (a.Name ?? "").Trim();
                    if (name.Length == 0 || !IsValidAccountName(name)) continue;
                    if (string.IsNullOrEmpty((a.PasswordHash ?? "").Trim())) continue;

                    bool duplicate = false;
                    foreach (UserAccount exist in result)
                    {
                        if (string.Equals((exist.Name ?? "").Trim(), name,
                                          StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate) continue;

                    a.Name = name;
                    result.Add(a);
                }
            }
            catch
            {
                // 文件损坏按"空表"处理：上层会重新播种 dev/admin，避免程序起不来。
                result.Clear();
            }
            return result;
        }

        /// <summary>整表写盘（UTF-8 无 BOM；目录不存在自动创建）。</summary>
        private bool SaveCore(List<UserAccount> accounts)
        {
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(accounts, JsonOptions);
                // File.WriteAllText 默认 UTF-8 无 BOM（.NET Framework 的 UTF8Encoding(false)）。
                File.WriteAllText(_filePath, json, new UTF8Encoding(false));
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
