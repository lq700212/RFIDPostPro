using System;
using System.Collections.Generic;

namespace RFIDPostPro.App.Services.Localization
{
    /// <summary>
    /// 一种可选语言（设置页下拉项 + 语言包文件名 + 流方向）。
    /// </summary>
    public sealed class LanguageOption
    {
        public LanguageOption(string code, string nativeName, string chineseName, bool isRtl)
        {
            Code = code;
            NativeName = nativeName;
            ChineseName = chineseName;
            IsRtl = isRtl;
        }

        /// <summary>BCP-47 语言代码，同时是语言包文件名（如 <c>th-TH</c> → <c>th-TH.json</c>）。</summary>
        public string Code { get; private set; }

        /// <summary>该语言的自称（下拉里显示，母语者一眼认得）。</summary>
        public string NativeName { get; private set; }

        /// <summary>中文名（悬停提示 / 辅助识别）。</summary>
        public string ChineseName { get; private set; }

        /// <summary>是否从右到左书写（维吾尔文）。</summary>
        public bool IsRtl { get; private set; }

        /// <summary>下拉显示文本：自称 + 代码，如 <c>English (en-US)</c>。</summary>
        public string DisplayText
        {
            get { return NativeName + " (" + Code + ")"; }
        }
    }

    /// <summary>
    /// 语言清单（唯一定义处）。
    ///
    /// <para>
    /// 【顺序有意义】下拉按这里列出的顺序显示：简体中文在第一位（基线语言，
    /// 现场默认），其余按"中文用户熟悉度"排。改这里要同步在
    /// <c>Assets/i18n/</c> 下补对应 JSON，否则该语言会回落中文并在日志里留痕。
    /// </para>
    /// </summary>
    public static class LanguageCatalog
    {
        private static readonly LanguageOption[] Options =
        {
            new LanguageOption("zh-CN", "简体中文", "简体中文", false),
            new LanguageOption("zh-TW", "繁體中文", "繁体中文", false),
            new LanguageOption("en-US", "English", "英语", false),
            new LanguageOption("ja-JP", "日本語", "日语", false),
            new LanguageOption("ru-RU", "Русский", "俄语", false),
            new LanguageOption("th-TH", "ไทย", "泰语", false),
            new LanguageOption("ug-CN", "ئۇيغۇرچە", "维吾尔文", true),
            new LanguageOption("bo-CN", "བོད་ཡིག", "藏语", false)
        };

        /// <summary>全部可选语言（只读）。</summary>
        public static IReadOnlyList<LanguageOption> All { get { return Options; } }

        /// <summary>按代码查找；找不到返回 null。</summary>
        public static LanguageOption Find(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;

            for (int i = 0; i < Options.Length; i++)
            {
                if (string.Equals(Options[i].Code, code, StringComparison.OrdinalIgnoreCase))
                    return Options[i];
            }

            // 容错：只写了主语言标签（如 "en"、"zh"）时按前缀匹配第一条
            int dash = code.IndexOf('-');
            string primary = dash > 0 ? code.Substring(0, dash) : code;

            for (int i = 0; i < Options.Length; i++)
            {
                int optDash = Options[i].Code.IndexOf('-');
                string optPrimary = optDash > 0 ? Options[i].Code.Substring(0, optDash) : Options[i].Code;
                if (string.Equals(optPrimary, primary, StringComparison.OrdinalIgnoreCase))
                    return Options[i];
            }

            return null;
        }
    }
}
