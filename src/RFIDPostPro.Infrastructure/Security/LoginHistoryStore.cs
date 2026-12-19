using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Security
{
    /// <summary>
    /// 登录历史仓储：读写 <c>data/login-history.json</c>，记住登录过的账号与上次登录账号。
    ///
    /// <para>
    /// 【为什么只记账号名】账号名不是机密（登录框里本来就要显示），落盘只为省现场
    /// 每次手输。密码只以 SHA-256 哈希存在 <c>users.json</c>，这里<b>绝不</b>保存
    /// 任何凭据，也不做"记住密码"——那需要可逆存储，风险与收益不成比例。
    /// </para>
    ///
    /// <para>
    /// 【为什么独立文件而不是塞进 appsettings.json】登录历史是运行数据，不是运行配置：
    /// 配置页保存、主题切换都会整份重写 appsettings.json，混在一起容易出现
    /// "改设备配置把登录历史冲掉"这类问题。独立文件由本仓储独占读写，互不干扰。
    /// </para>
    ///
    /// <para>
    /// 【容错】文件缺失 / 损坏 / 无权限一律按"无历史"处理，绝不阻塞登录。
    /// 所有公开方法内部加锁，文件很小，可在 UI 线程直接调用。
    /// </para>
    /// </summary>
    public sealed class LoginHistoryStore
    {
        /// <summary>最多记住的账号数（足够覆盖现场几个角色，再多也没人选）。</summary>
        public const int MaxEntries = 8;

        private readonly object _lock = new object();
        private readonly string _filePath;
        private readonly List<string> _userNames = new List<string>();

        /// <summary>上次成功登录的账号（空串 = 从未登录过）。</summary>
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
            LoadCore();
        }

        /// <summary>历史文件完整路径（排障用）。</summary>
        public string FilePath { get { return _filePath; } }

        /// <summary>上次成功登录的账号（空串 = 从未登录）。</summary>
        public string LastUserName { get { return _lastUserName ?? ""; } }

        /// <summary>登录过的账号（最近登录在前，最多 <see cref="MaxEntries"/> 个）。</summary>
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
        /// 记录一次成功登录：账号去重（大小写不敏感）后移到最前，并记为"上次登录"。
        /// 写盘失败只丢历史，不影响本次登录结果。
        /// </summary>
        public void Remember(string userName)
        {
            string name = (userName ?? "").Trim();
            if (name.Length == 0) return;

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
                        if (ContainsIgnoreCase(name)) continue;

                        _userNames.Add(name);
                        if (_userNames.Count >= MaxEntries) break;
                    }
                }

                string last = (parsed.LastUserName ?? "").Trim();
                if (last.Length > 0)
                {
                    // 自愈：上次登录账号必须在列表里，否则插到最前（列表才是下拉的数据源）
                    if (!ContainsIgnoreCase(last))
                    {
                        _userNames.Insert(0, last);
                        if (_userNames.Count > MaxEntries)
                            _userNames.RemoveAt(_userNames.Count - 1);
                    }
                    _lastUserName = last;
                }
                else if (_userNames.Count > 0)
                {
                    _lastUserName = _userNames[0];
                }
            }
            catch
            {
                // 文件损坏 / 无权限：按无历史处理，登录流程照常可用
                _userNames.Clear();
                _lastUserName = "";
            }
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
