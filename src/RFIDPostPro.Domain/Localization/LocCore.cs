using System;
using System.Collections.Generic;

namespace RFIDPostPro.Domain.Localization
{
    /// <summary>
    /// 语言核心（纯字符串查表，零依赖，Domain 层）。
    ///
    /// <para>
    /// 【为什么放在 Domain 层】<br/>
    /// 本项目四层架构有硬性红线：Business / Infrastructure <b>禁止引用 UI</b>。
    /// 但日志（<c>OperationLog</c>）、错误码（<c>ReaderErrorCode</c>）、
    /// 自检结论（<c>MesSelfTest</c> / <c>ReaderProbe</c>）都在 Business / Infrastructure 里，
    /// 它们产出的文字同样要跟随语言切换。所以"查译文"必须下沉到最底层；
    /// 上层的 App 负责读 JSON 语言包并塞进来（本类不碰文件、不碰 JSON、不碰 WPF）。
    /// </para>
    ///
    /// <para>
    /// 【键 = 简体中文原文】<br/>
    /// 简体中文是基线语言，界面文案本身就是最准确的语义描述。用它作键：
    /// ① 中文包是恒等映射，无需额外维护；② 译者打开 JSON 就能对照原文；
    /// ③ 新增文案忘翻时自动回落中文原文，界面不会出现空白。
    /// </para>
    ///
    /// <para>
    /// 【线程安全】<br/>
    /// 后台采集线程、重发线程、UI 线程都会调 <see cref="T"/>。
    /// 这里用「不可变字典快照 + volatile 引用」实现无锁读：切语言时整体替换引用，
    /// 读方拿到的永远是一份完整快照，不会读到"换到一半"的字典。
    /// </para>
    /// </summary>
    public static class LocCore
    {
        /// <summary>基线语言代码（简体中文）。</summary>
        public const string DefaultLanguage = "zh-CN";

        /// <summary>当前译文快照（键 = 中文原文，值 = 译文）。整体替换，无锁读。</summary>
        private static volatile Dictionary<string, string> _map =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>当前语言代码。</summary>
        private static volatile string _language = DefaultLanguage;

        /// <summary>语言切换通知（App 层订阅它去替换 WPF 资源字典、刷新 VM 文案）。</summary>
        public static event EventHandler LanguageChanged;

        /// <summary>当前语言代码（BCP-47）。</summary>
        public static string CurrentLanguage { get { return _language; } }

        /// <summary>
        /// 标记一个「文案键」（原样返回，不翻译）。用于数据目录、状态机等
        /// 先存键、显示时再查表的场景；build_keys 会把这些字面量收进语言包清单。
        /// </summary>
        public static string Key(string source)
        {
            return source;
        }

        /// <summary>
        /// 取译文。找不到时<b>回落中文原文</b>——这是新增文案忘记翻译时的安全网。
        /// </summary>
        public static string T(string source)
        {
            if (string.IsNullOrEmpty(source)) return source ?? "";

            Dictionary<string, string> map = _map;
            if (map.Count == 0) return source;   // 中文基线：恒等映射，不必查表

            string value;
            if (map.TryGetValue(source, out value) && !string.IsNullOrEmpty(value)) return value;

            return source;
        }

        /// <summary>
        /// 取带占位符的译文并格式化（<c>{0}</c> / <c>{1}</c> …）。
        /// <para>
        /// 拼接句必须走这个方法，不能再用 <c>"前缀" + n + "后缀"</c>——
        /// 不同语言的语序不同（日语「{0} 件」、俄语按数词变格、泰语无空格分词），
        /// 只有整句模板才能让译者调整顺序。
        /// </para>
        /// </summary>
        public static string F(string source, params object[] args)
        {
            string template = T(source);
            if (args == null || args.Length == 0) return template;

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                // 译文占位符写错时不能让程序崩：退回原文模板，并在 Debug 留痕
                System.Diagnostics.Debug.WriteLine("Loc.F 占位符不匹配：" + source);
                try { return string.Format(source, args); }
                catch { return source; }
            }
        }

        /// <summary>
        /// 装载译文表并切换当前语言（由 App 层解析完 JSON 后调用）。
        /// <para><paramref name="map"/> 传 null 或空表 = 简体中文基线（恒等回落原文）。</para>
        /// </summary>
        public static void Apply(string language, Dictionary<string, string> map)
        {
            string normalized = string.IsNullOrWhiteSpace(language) ? DefaultLanguage : language;

            bool changed = !string.Equals(_language, normalized, StringComparison.OrdinalIgnoreCase);

            _language = normalized;
            _map = map ?? new Dictionary<string, string>(StringComparer.Ordinal);

            if (!changed) return;

            EventHandler handler = LanguageChanged;
            if (handler != null)
            {
                try { handler(null, EventArgs.Empty); }
                catch { }
            }
        }
    }
}
