using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.App.Services.Localization
{
    /// <summary>
    /// 多语言服务（App 层外壳）：读语言包 → 装进 WPF 资源字典 → 驱动整界面即时换语言。
    ///
    /// <para>
    /// 【分工】<br/>
    /// · 查译文本身在 <see cref="LocCore"/>（Domain 层，零 UI 依赖），
    ///   因为 Business / Infrastructure 的日志与错误文案也要跟随语言；<br/>
    /// · 本类只做 WPF 相关的事：读 JSON 文件、生成 <see cref="ResourceDictionary"/>、
    ///   挂进 <c>Application.Resources</c>、按语种换字体、通知 VM 刷新。
    /// </para>
    ///
    /// <para>
    /// 【怎么做到「切换即时生效、不用重启」】<br/>
    /// 语言包被翻译成一份资源字典（键 = 中文原文，值 = 译文），挂在
    /// <c>Application.Resources.MergedDictionaries</c> 的<b>末尾</b>。
    /// XAML 里所有文案都写成 <c>{loc:Loc '中文原文'}</c>，该标记扩展内部转成
    /// <c>DynamicResource</c>；切语言时整份替换字典，WPF 资源查找自动让全树重新取值。
    /// 这与本项目深浅主题的换肤机制完全同源（见 <see cref="ThemeService"/>），
    /// 已经过现场验证。
    /// </para>
    ///
    /// <para>
    /// 【为什么字典必须挂在 MergedDictionaries 末尾】<br/>
    /// WPF 资源查找规则是「后合并的优先」。语言字典放末尾才能覆盖主题字典里的同名键
    /// （语言包会按语种覆盖 <c>Fn.UiFont</c>，见 <see cref="BuildFontFamily"/>）。
    /// 同时主题换肤只替换索引 0（色板）与 DialogShell 字典，不会动到语言字典。
    /// </para>
    /// </summary>
    public static class Loc
    {
        /// <summary>语言包在程序集里的目录（嵌入资源，随 exe 走，不会被现场误删）。</summary>
        private const string ResourcePrefix = "pack://application:,,,/RFIDPostPro;component/Assets/i18n/";

        /// <summary>
        /// 全量键清单（键 = 中文原文，值 = 中文原文）。
        /// <para>
        /// 【为什么必须有它】XAML 的文案是 <c>{loc:Loc '中文'}</c> → DynamicResource，
        /// 而 WPF 的 DynamicResource <b>找不到键时不会回落，而是变成空值</b>，
        /// 界面直接空白。所以资源字典必须始终包含<b>全部键</b>：
        /// 以中文原文兜底，再用当前语言包覆盖已翻译的部分。
        /// </para>
        /// </summary>
        private static Dictionary<string, string> _keys;

        /// <summary>挂进 Application.Resources 的那份字典（切语言时整份替换）。</summary>
        private static ResourceDictionary _dictionary;

        /// <summary>当前语言是否从右到左书写（维吾尔文为 true）。</summary>
        public static bool IsRtl { get; private set; }

        /// <summary>
        /// 当前语言对应的 WPF 流方向。
        /// <para>
        /// 维吾尔文整界面镜像（导航、卡片、表格列序全部翻转），其余语言 LeftToRight。
        /// 窗口根元素绑这个属性即可全局生效（见 MainWindow 与各弹窗）。
        /// </para>
        /// </summary>
        public static FlowDirection FlowDirection
        {
            get { return IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; }
        }

        /// <summary>当前语言代码。</summary>
        public static string CurrentLanguage { get { return LocCore.CurrentLanguage; } }

        /// <summary>
        /// 取译文（VM 里拼句子用）。找不到回落中文原文。
        /// </summary>
        public static string T(string source)
        {
            return LocCore.T(source);
        }

        /// <summary>
        /// 取带占位符的译文并格式化。拼接句一律走这里，不要用字符串加法。
        /// </summary>
        public static string F(string source, params object[] args)
        {
            return LocCore.F(source, args);
        }

        /// <summary>
        /// 启动时装载配置里的语言（App.OnStartup 调，必须在主窗构造之前）。
        /// <para>失败时保持简体中文基线，不抛异常（界面难看也比起不来强）。</para>
        /// </summary>
        public static void Initialize(string languageCode)
        {
            try
            {
                Apply(languageCode);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Loc.Initialize 失败：" + ex);
            }
        }

        /// <summary>
        /// 切换语言并立即生效（设置页调）。
        /// <para>返回 false 表示语言包不可用（已保持原语言，调用方应提示用户）。</para>
        /// </summary>
        public static bool SetLanguage(string languageCode)
        {
            return Apply(languageCode);
        }

        private static bool Apply(string languageCode)
        {
            LanguageOption option = LanguageCatalog.Find(languageCode);
            string code = option == null ? LocCore.DefaultLanguage : option.Code;

            Dictionary<string, string> map;
            if (!TryLoadMap(code, out map))
            {
                // 语言包坏了：不改变当前语言，避免界面变成一片空白
                System.Diagnostics.Debug.WriteLine("Loc: 语言包不可用 " + code);
                return false;
            }

            IsRtl = option != null && option.IsRtl;

            // 先换查表快照，再换资源字典：VM 刷新时 T() 必须已经拿到新译文
            LocCore.Apply(code, map);

            ApplyDictionary(map, code);
            return true;
        }

        /// <summary>
        /// 把译文装进 Application.Resources（末尾字典）。
        /// <para>
        /// 用程序化 ResourceDictionary 而不是 XAML 字典：语言包是 JSON，
        /// 便于翻译人员维护与后续新增语种，不必为每种语言再写一份 XAML。
        /// </para>
        /// </summary>
        private static void ApplyDictionary(Dictionary<string, string> map, string code)
        {
            Application app = Application.Current;
            if (app == null) return;

            ResourceDictionary dict = new ResourceDictionary();

            // ① 先用全量键清单铺底（值 = 中文原文）。
            //    DynamicResource 找不到键会变成空值，不是回落原文，所以这一步不能省——
            //    少了它，任何一条没翻译的文案都会让界面出现一块空白。
            Dictionary<string, string> keys = LoadKeys();
            if (keys != null)
            {
                foreach (KeyValuePair<string, string> pair in keys)
                    dict[pair.Key] = pair.Key;
            }

            // ② 再用当前语言包覆盖已翻译的条目
            if (map != null)
            {
                foreach (KeyValuePair<string, string> pair in map)
                {
                    // 空译文视为未翻译，保留中文原文兜底，避免界面出现空白
                    if (!string.IsNullOrEmpty(pair.Value)) dict[pair.Key] = pair.Value;
                }
            }

            // ③ 语言包顺带覆盖字体族：泰语/藏语/维吾尔文需要各自的系统字体，
            //    否则 WPF 会落到雅黑回退链的兜底字形，泰文变方框、藏文糊成一团。
            dict["Fn.UiFont"] = BuildFontFamily(code);

            // 先把新字典插到末尾（覆盖旧语言字典与主题字典的同名键），再移除旧字典。
            // 顺序不能反：先删后加会让界面在中间那一瞬查不到键（闪一帧中文原文）。
            app.Resources.MergedDictionaries.Add(dict);

            if (_dictionary != null)
            {
                app.Resources.MergedDictionaries.Remove(_dictionary);
            }

            _dictionary = dict;
        }

        /// <summary>读取全量键清单（只读一次，缓存）。</summary>
        private static Dictionary<string, string> LoadKeys()
        {
            if (_keys != null) return _keys;

            string json = ReadPackageText("_keys");
            if (json == null)
            {
                System.Diagnostics.Debug.WriteLine("Loc: 键清单 _keys.json 缺失，界面文案会空白");
                _keys = new Dictionary<string, string>(StringComparer.Ordinal);
                return _keys;
            }

            Dictionary<string, string> parsed = ParseStrings(json);
            _keys = parsed ?? new Dictionary<string, string>(StringComparer.Ordinal);
            return _keys;
        }

        /// <summary>
        /// 按语种挑字体族。
        /// <para>
        /// 全部使用 Windows 10/11 自带字体（工控机不一定装了额外字体），
        /// 每种都留回退链，缺字体时退到 Segoe UI 而不是画方框。
        /// </para>
        /// </summary>
        private static FontFamily BuildFontFamily(string code)
        {
            switch (code)
            {
                case "zh-TW":
                    // 微软正黑体（繁体口径），回退雅黑
                    return new FontFamily("Microsoft JhengHei UI, Microsoft JhengHei, 微软正黑体, Microsoft YaHei UI, Segoe UI");

                case "ja-JP":
                    // 日文汉字字形与中文不同，必须优先日文字体
                    return new FontFamily("Yu Gothic UI, Meiryo UI, Meiryo, MS Gothic, Microsoft YaHei UI, Segoe UI");

                case "th-TH":
                    // 泰文：Leelawadee UI 是 Win10 起自带的泰文 UI 字体
                    return new FontFamily("Leelawadee UI, Tahoma, Segoe UI, Microsoft YaHei UI");

                case "ug-CN":
                    // 维吾尔文（阿拉伯字母）：Microsoft Uighur 是 Windows 自带维文字体
                    return new FontFamily("Microsoft Uighur, Segoe UI, Tahoma, Microsoft YaHei UI");

                case "bo-CN":
                    // 藏文：Microsoft Himalaya 是 Windows 自带藏文字体
                    return new FontFamily("Microsoft Himalaya, Microsoft YaHei UI, Segoe UI");

                case "ru-RU":
                    // 西里尔字母：雅黑与 Segoe UI 都覆盖，但 Segoe UI 的西里尔字形更好看
                    return new FontFamily("Segoe UI, Microsoft YaHei UI, Tahoma");

                default:
                    // zh-CN / en-US：拉丁字母 Segoe UI 优先，中文回退雅黑
                    return new FontFamily("Microsoft YaHei UI, 微软雅黑, Segoe UI");
            }
        }

        // =====================================================================
        // 语言包读取
        // =====================================================================

        /// <summary>读取语言包（简体中文返回空表 = 恒等回落原文）。</summary>
        private static bool TryLoadMap(string code, out Dictionary<string, string> map)
        {
            map = null;

            // 简体中文是基线：不需要维护"中文翻中文"的 JSON，直接空表回落原文
            if (string.Equals(code, LocCore.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
            {
                map = new Dictionary<string, string>(StringComparer.Ordinal);
                return true;
            }

            string json = ReadPackageText(code);
            if (json == null) return false;

            map = ParseStrings(json);
            return map != null;
        }

        /// <summary>
        /// 读语言包正文。优先读程序集嵌入资源，失败再读运行目录 <c>i18n/</c>。
        /// <para>
        /// 嵌入资源是主通道：绿色部署时整个 00_ExeBuild 目录被拷走，语言包在 exe 里不会丢。
        /// 文件通道是给"现场临时改一个词"留的出口（改完重启即生效），不影响主流程。
        /// </para>
        /// </summary>
        private static string ReadPackageText(string code)
        {
            // ① 嵌入资源：必须用绝对 pack URI。相对路径按「入口程序集」解析，
            //    离屏截图工具 UiShot 的入口是它自己，会找不到资源（本项目已踩过这个坑）。
            try
            {
                Uri uri = new Uri(ResourcePrefix + code + ".json", UriKind.Absolute);
                System.Windows.Resources.StreamResourceInfo info = Application.GetResourceStream(uri);
                if (info != null && info.Stream != null)
                {
                    using (StreamReader reader = new StreamReader(info.Stream, Encoding.UTF8))
                        return reader.ReadToEnd();
                }
            }
            catch { }

            // ② 运行目录 i18n/*.json（现场可覆盖，改完重启生效）
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "i18n", code + ".json");
                if (File.Exists(path)) return File.ReadAllText(path, Encoding.UTF8);
            }
            catch { }

            return null;
        }

        /// <summary>
        /// 解析语言包：<c>{ "strings": { "中文原文": "译文" } }</c>。
        /// <para>兼容两种写法：带 strings 外层，或根对象直接就是键值对。</para>
        /// </summary>
        private static Dictionary<string, string> ParseStrings(string json)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return null;

                    JsonElement strings;
                    if (!root.TryGetProperty("strings", out strings)) strings = root;
                    if (strings.ValueKind != JsonValueKind.Object) return null;

                    Dictionary<string, string> map =
                        new Dictionary<string, string>(StringComparer.Ordinal);

                    foreach (JsonProperty prop in strings.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.String) continue;
                        map[prop.Name] = prop.Value.GetString();
                    }

                    return map;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Loc: 语言包解析失败 " + ex.Message);
                return null;
            }
        }
    }
}
