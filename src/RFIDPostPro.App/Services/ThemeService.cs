using System;
using System.Windows;
using System.Windows.Media;
using Kaleidoscope.UI.Views;
using RFIDPostPro.Domain.Configuration;

namespace RFIDPostPro.App.Services
{
    /// <summary>
    /// 主题服务：深浅双主题热切换（Docs/02 FR-05.7、Docs/07 §4.6）。
    ///
    /// <para>
    /// 【实现方式】只替换 App.Resources 里的<b>第一个</b>主题字典
    /// （MergedDictionaries[0]），控件样式全部写 DynamicResource 语义键，
    /// 换字典后自动跟随，无需重启（FR-05.7 要求"切换即时生效"）。
    /// </para>
    ///
    /// <para>
    /// 【红线：绝不用 StaticResource】<br/>
    /// StaticResource 在 XAML 解析时就把值固化进控件，之后换字典完全不生效。
    /// 这是 WPF 换肤最常见的坑（`AGENTS.md`「已知 UI 坑位」第一条）。
    /// 本工程的 XAML 里凡是主题键一律 DynamicResource。
    /// </para>
    ///
    /// <para>
    /// 【为什么把主题字典放索引 0】<br/>
    /// 后面的字典（Controls.xaml 等）会引用主题键，WPF 的资源查找是
    /// "后合并的优先"，所以主题字典必须在<b>前面</b>，
    /// 控件样式在<b>后面</b>——这样样式里的 DynamicResource 才能找到键。
    /// </para>
    /// </summary>
    public static class ThemeService
    {
        private const string DarkUri = "pack://application:,,,/RFIDPostPro;component/Themes/ThemeDark.xaml";
        private const string LightUri = "pack://application:,,,/RFIDPostPro;component/Themes/ThemeLight.xaml";

        private const string ShellDarkUri = "pack://application:,,,/RFIDPostPro;component/Themes/DialogShell.xaml";
        private const string ShellLightUri = "pack://application:,,,/RFIDPostPro;component/Themes/DialogShellLight.xaml";

        // V1.0.12：主题/外壳字典按需加载一次后缓存复用（首次用到哪套才加载哪套）。
        // 换肤发生在 KxThemeRevealTransition 的同步关键路径上（拍旧图 → 换肤 → 拍新图），
        // 每次 new ResourceDictionary + 重新解析 XAML 实测要 0.9~4.5ms；缓存后只做只读字典替换。
        // 字典内容来自固定 pack URI、运行期不改，单 UI 线程访问，无需加锁。
        private static ResourceDictionary _darkDict;
        private static ResourceDictionary _lightDict;
        private static ResourceDictionary _shellDarkDict;
        private static ResourceDictionary _shellLightDict;

        /// <summary>当前是否深色（默认浅色，与 UiSettings 的默认值保持一致）。</summary>
        public static bool IsDark { get; private set; } = false;

        /// <summary>主题变化通知（界面订阅它做额外调整，如刷新图表配色）。</summary>
        public static event EventHandler Changed;

        /// <summary>
        /// 应用主题。
        /// </summary>
        /// <param name="dark">true = 深色</param>
        public static void Apply(bool dark)
        {
            Application app = Application.Current;
            if (app == null) return;

            try
            {
                // 真正切换主题时，如果主窗可见就先播圆形揭示过渡（库 KxThemeRevealTransition）：
                // · 浅→深（月亮→太阳，dark=true）：反向收缩——浅色旧图从四周收回主题按钮圆心，
                //   深色新主题先从窗口四周露出；
                // · 深→浅（太阳→月亮，dark=false）：正向扩散——旧图从按钮圆心向外推开，
                //   浅色新主题从按钮处涌出。
                // 启动阶段主窗尚未构造 / 最小化 / 找不到合适窗口时 TryPlayForApplication 返回 false，
                // 直接换字典（启动不能有动画）。
                if (dark != IsDark
                    && KxThemeRevealTransition.TryPlayForApplication(
                        () => ApplyCore(dark),
                        ResolveRevealAccentColor,
                        converge: dark))
                {
                    return;
                }

                ApplyCore(dark);
            }
            catch (Exception ex)
            {
                // 主题加载失败不该让程序起不来（最坏情况是界面难看，不是不能用），
                // 但必须留下痕迹——静默失败会让"换了主题没反应"变成无从下手的悬案。
                try
                {
                    System.Diagnostics.Debug.WriteLine("ThemeService.Apply 失败: " + ex);
                }
                catch { }
            }
        }

        /// <summary>
        /// 只做资源字典替换与状态通知（不含揭示过渡的编排）。
        /// 供 <see cref="Apply"/> 直接调用，或作为 <see cref="KxThemeRevealTransition"/> 的换肤回调。
        /// 异常由 <see cref="Apply"/> 统一捕获记录。
        /// </summary>
        private static void ApplyCore(bool dark)
        {
            ResourceDictionary dict = GetCachedDictionary(
                dark, ref _darkDict, ref _lightDict, DarkUri, LightUri);
            ResourceDictionary shell = GetCachedDictionary(
                dark, ref _shellDarkDict, ref _shellLightDict, ShellDarkUri, ShellLightUri);

            System.Collections.ObjectModel.Collection<ResourceDictionary> merged =
                Application.Current.Resources.MergedDictionaries;

            if (merged.Count == 0)
            {
                merged.Add(dict);
                merged.Add(shell);
            }
            else
            {
                // 索引 0 = 主题色板（约定位置），索引 2 = 弹窗外壳语义键
                merged[0] = dict;

                // 外壳字典按文件名定位：App.xaml 里它的位置是索引 2，
                // 但用文件名匹配更稳（以后调整合并顺序也不会错位）。
                // 注意两点：
                // ① 要同时匹配深/浅两个文件（DialogShell.xaml / DialogShellLight.xaml），
                //    所以判据是"路径里含 DialogShell"，不是等于某个固定文件名；
                // ② App.xaml 里写的是相对路径 "Themes/DialogShell.xaml"，
                //    OriginalString 没有前导斜杠——早期写成 "/DialogShell" 永远匹配不到，
                //    结果弹窗外壳字典一直停在深色版（浅色主题下标题栏变白、白字看不见）。
                int shellIndex = -1;
                for (int i = 0; i < merged.Count; i++)
                {
                    Uri src = merged[i].Source;
                    if (src == null) continue;
                    string s = src.OriginalString;
                    if (s.IndexOf("DialogShell", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        shellIndex = i;
                        break;
                    }
                }

                if (shellIndex >= 0) merged[shellIndex] = shell;
                else merged.Add(shell);
            }

            IsDark = dark;

            // 诊断（默认关闭）：换肤问题靠肉眼无法定位（WPF 缺键是静默回退），
            // 现场排障时把下面这行打开，每次切主题会把关键键的实际取值写一行到
            // 运行目录 theme-diag.txt。平时关闭，避免给运行目录添垃圾文件。
            // System.IO.File.AppendAllText(
            //     System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "theme-diag.txt"),
            //     DateTime.Now.ToString("HH:mm:ss") + " " + DescribeKeys() + Environment.NewLine);

            EventHandler handler = Changed;
            if (handler != null)
            {
                try { handler(null, EventArgs.Empty); }
                catch { }
            }
        }

        /// <summary>
        /// 取（或首次加载并缓存）深浅某一套资源字典。传 ref 字段是为了让静态字段在
        /// 首次真正用到时才 new ResourceDictionary + 加载 XAML，启动时只解析默认主题。
        /// </summary>
        private static ResourceDictionary GetCachedDictionary(
            bool dark,
            ref ResourceDictionary darkCache,
            ref ResourceDictionary lightCache,
            string darkUri,
            string lightUri)
        {
            if (dark)
            {
                if (darkCache == null)
                {
                    ResourceDictionary d = new ResourceDictionary();
                    d.Source = new Uri(darkUri);
                    darkCache = d;
                }
                return darkCache;
            }
            if (lightCache == null)
            {
                ResourceDictionary d = new ResourceDictionary();
                d.Source = new Uri(lightUri);
                lightCache = d;
            }
            return lightCache;
        }

        /// <summary>
        /// 揭示过渡的光晕主色：优先主题按钮主色键（浅色 #7C3AED / 深色 #8B5CF6，比 PrimaryBrush 更饱满），
        /// 再回落 PrimaryBrush，最后回落 #7C3AED。在换肤之后调用（能取到新主题配色）。
        /// </summary>
        private static Color ResolveRevealAccentColor()
        {
            try
            {
                Application app = Application.Current;
                if (app != null)
                {
                    SolidColorBrush brush = app.TryFindResource("BtnPrimaryBrush") as SolidColorBrush
                        ?? app.TryFindResource("PrimaryBrush") as SolidColorBrush;
                    if (brush != null) return brush.Color;
                }
            }
            catch { }
            return Color.FromRgb(0x7C, 0x3A, 0xED);
        }

        /// <summary>按配置应用主题。</summary>
        public static void Apply(UiSettings ui)
        {
            Apply(ui == null || ui.IsDark);
        }

        /// <summary>在深浅之间切换，返回切换后的状态。</summary>
        public static bool Toggle()
        {
            Apply(!IsDark);
            return IsDark;
        }

        /// <summary>
        /// 取主题键对应的画刷（供代码后置里需要手动画的地方用）。
        /// 找不到返回 null。
        /// </summary>
        public static Brush GetBrush(string key)
        {
            Application app = Application.Current;
            if (app == null) return null;

            object v = app.TryFindResource(key);
            return v as Brush;
        }

        /// <summary>
        /// 诊断：把关键键的当前取值打到 Debug 输出。
        /// <para>
        /// 【为什么留着】换肤问题（"切了没反应"/"只有一半变"）靠肉眼极难定位，
        /// 因为 WPF 缺键是静默回退。这个方法一行就能看出"字典里到底有没有这个键"，
        /// 现场排障与开发自检都用得上（输出在 DebugView / VS 输出窗口）。
        /// </para>
        /// </summary>
        public static string DescribeKeys()
        {
            Application app = Application.Current;
            if (app == null) return "(no application)";

            string[] keys = { "Brush.HeaderGrad", "Brush.TopbarFg", "Brush.Fresh.WinBg", "Fn.ShellRadius" };
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("dark=").Append(IsDark).Append(" merged=")
              .Append(app.Resources.MergedDictionaries.Count).Append(" | ");

            for (int i = 0; i < keys.Length; i++)
            {
                object v = app.TryFindResource(keys[i]);
                string desc;
                if (v == null) desc = "MISSING";
                else if (v is SolidColorBrush scb) desc = "Solid#" + scb.Color;
                else if (v is GradientBrush gb)
                {
                    System.Text.StringBuilder g = new System.Text.StringBuilder("Grad[");
                    foreach (GradientStop gs in gb.GradientStops)
                        g.Append(gs.Color).Append(' ');
                    g.Append(']');
                    desc = g.ToString();
                }
                else desc = v.GetType().Name;

                sb.Append(keys[i]).Append('=').Append(desc).Append("; ");
            }

            return sb.ToString();
        }
    }
}
