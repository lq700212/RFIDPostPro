using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace RFIDPostPro.App
{
    /// <summary>
    /// 进程入口（替代 WPF 自动生成的 App.Main，v0.0.79 P0）。
    ///
    /// <para>
    /// 【为什么需要自己的 Main】<br/>
    /// 启动配置守卫必须跑在「任何可被 exe.config 重定向的程序集被加载」之前：
    /// WPF 自动生成的 Main 会先 new App() 再 InitializeComponent()，而 App.xaml 一解析就会加载
    /// Kaleidoscope.UI / Kaleidoscope 等程序集；如果把守卫放在 App.OnStartup，App.xaml 阶段已经被
    /// &lt;codeBase&gt; 重定向的恶意程序集就可能执行过模块初始化器了。<br/>
    /// 本类只依赖 BCL（mscorlib / System.Xml / user32），<b>不引用 Loc</b>（LocCore 在 Domain
    /// 程序集里，同样可被 codeBase 重定向）、<b>不引用任何第三方 DLL</b>；检查通过后才通过单独的
    /// 非内联方法触碰 App 类型（App 的字段/方法引用 Business 等程序集）。
    /// </para>
    /// <para>
    /// 【为什么守卫文案不走 Loc.T】<br/>
    /// 守卫失败时本地化依赖（RFIDPostPro.Domain.dll）在此时也可能正是被重定向的对象，
    /// 不能为了显示一句提示去加载它。所以拒绝消息用内置中英双语硬编码。
    /// </para>
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static int Main()
        {
            string reason;
            if (!ConfigGuard.Check(out reason))
            {
                ConfigGuard.Reject(reason);
                return 1;
            }
            return StartApp();
        }

        /// <summary>
        /// 检查通过后才触碰 App 类型。NoInlining 保证 JIT 编译 Main 时不会顺带解析 App 的依赖。
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int StartApp()
        {
            App app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }

    /// <summary>
    /// 启动配置守卫（v0.0.79 P0，纯 BCL）：检查 RFIDPostPro.exe.config，拒绝
    /// &lt;codeBase&gt; 程序集重定向、越界 &lt;probing privatePath&gt; 与 &lt;appDomainManager*&gt;。
    ///
    /// <para>
    /// 【威胁】.NET Framework 在进入 Main 之前就已读取 exe.config 并建立程序集解析规则：
    /// &lt;codeBase href="..."&gt; 能把某个程序集（例如 System.Text.Json.dll）重定向到发布目录之外的
    /// 任意路径，被重定向的程序集在首次使用时就会执行其模块初始化器——此时 integrity.dat 的文件
    /// 哈希校验还没跑到，且清单也管不到「根本没从发布目录加载」的文件。
    /// </para>
    /// <para>
    /// 【为什么只拦这些】bindingRedirect（版本重定向）是正常配置（当前 config 就有
    /// System.Runtime.CompilerServices.Unsafe 的重定向），不能误伤；codeBase、越界 probing 与
    /// appDomainManager 是能把加载/启动劫持到发布目录之外的配置项。元素名/属性名按忽略大小写匹配，
    /// 避免大小写变体绕过。
    /// </para>
    /// <para>
    /// 【失败策略】fail-closed：配置文件缺失、无法解析、过大同样拒绝（官方发布包必带 exe.config）。
    /// </para>
    /// <para>
    /// 【已知边界】&lt;appDomainManagerAssembly&gt; 由 CLR 在进入 Main 之前实例化，若同时放置了对应的
    /// 恶意程序集，Main 内的检查拦不住它在 Main 前执行（.NET Framework exe.config 机制限制；能写发布目录
    /// 的攻击者亦可直接替换 exe）。这里仍检测并拒绝，是防静默篡改配置的纵深一层。
    /// </para>
    /// </summary>
    internal static class ConfigGuard
    {
        /// <summary>官方发布包的 exe.config 不到 1KB；设上限防超大 XML 拖慢启动/内存耗尽。</summary>
        private const long MaxConfigBytes = 1024 * 1024;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        private const uint MB_OK = 0x0;
        private const uint MB_ICONERROR = 0x10;

        public static bool Check(out string reason)
        {
            reason = null;
            string configPath;
            try
            {
                configPath = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
            }
            catch (Exception ex)
            {
                reason = "无法读取进程配置路径：" + ex.Message + " / Cannot read process config path";
                return false;
            }
            if (string.IsNullOrEmpty(configPath))
            {
                reason = "进程配置文件路径为空 / Process config path is empty";
                return false;
            }
            if (!File.Exists(configPath))
            {
                // 官方发布包一定带 RFIDPostPro.exe.config（含 System.Runtime.CompilerServices.Unsafe 的
                // bindingRedirect，缺了程序本身也起不来）；缺失视为被删改，fail-closed。
                reason = "进程配置文件缺失：" + configPath + " / Process config file is missing";
                return false;
            }

            try
            {
                long length = new FileInfo(configPath).Length;
                if (length > MaxConfigBytes)
                {
                    reason = "配置文件过大（" + length + " 字节）/ Process config file is too large";
                    return false;
                }
            }
            catch (Exception ex)
            {
                reason = "无法读取配置文件信息：" + ex.Message + " / Cannot read process config file info";
                return false;
            }

            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;   // 禁止解析外部实体/DTD
            try
            {
                XmlReaderSettings settings = new XmlReaderSettings();
                settings.DtdProcessing = DtdProcessing.Prohibit;
                settings.XmlResolver = null;
                using (XmlReader reader = XmlReader.Create(configPath, settings))
                {
                    doc.Load(reader);
                }
            }
            catch (Exception ex)
            {
                reason = "配置文件无法解析：" + ex.Message + " / Process config file cannot be parsed";
                return false;
            }

            XmlNodeList all = doc.GetElementsByTagName("*");
            foreach (XmlNode node in all)
            {
                string name = node.LocalName;
                if (string.Equals(name, "codeBase", StringComparison.OrdinalIgnoreCase))
                {
                    string href = GetAttributeIgnoreCase(node, "href");
                    reason = "检测到 <codeBase> 程序集重定向："
                        + (string.IsNullOrEmpty(href) ? "(无 href)" : href)
                        + " / Assembly redirect via <codeBase> is not allowed";
                    return false;
                }
                if (string.Equals(name, "appDomainManagerAssembly", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "appDomainManagerType", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "检测到 <" + name + "> 自定义 AppDomain 管理器 / Custom AppDomain manager is not allowed";
                    return false;
                }
                if (string.Equals(name, "probing", StringComparison.OrdinalIgnoreCase))
                {
                    string privatePath = GetAttributeIgnoreCase(node, "privatePath");
                    if (string.IsNullOrEmpty(privatePath)) continue;
                    foreach (string raw in privatePath.Split(';'))
                    {
                        string seg = raw.Trim();
                        if (seg.Length == 0) continue;
                        if (seg.Contains("..") || seg.Contains(":") ||
                            seg.StartsWith("\\", StringComparison.Ordinal) ||
                            seg.StartsWith("/", StringComparison.Ordinal) ||
                            Path.IsPathRooted(seg))
                        {
                            reason = "检测到越界 <probing privatePath>：" + privatePath
                                + " / Private probing path escapes the application directory";
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        /// <summary>按忽略大小写取 XML 属性值（找不到返回 null）。</summary>
        private static string GetAttributeIgnoreCase(XmlNode node, string name)
        {
            if (node.Attributes == null) return null;
            foreach (XmlAttribute attr in node.Attributes)
            {
                if (string.Equals(attr.LocalName, name, StringComparison.OrdinalIgnoreCase))
                    return attr.Value;
            }
            return null;
        }

        /// <summary>
        /// 拒绝启动：先写日志（目录与格式与 DailyFileLogger 一致：data\logs\yyyy-MM-ddRunLog.txt，
        /// UTF-8 无 BOM），再弹系统错误框，然后由 Main 返回退出码 1。
        /// </summary>
        public static void Reject(string reason)
        {
            string text = "检测到不安全的程序集加载配置，已拒绝启动：\r\n\r\n" + reason
                + "\r\n\r\n请使用官方发布包中的 RFIDPostPro.exe.config，不要添加 <codeBase> 或越界 <probing> 配置。\r\n"
                + "Unsafe assembly loading configuration detected. Startup refused.";
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "logs");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + "RunLog.txt");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " +
                    "启动守卫拒绝 / Startup guard refused: " + reason + Environment.NewLine;
                File.AppendAllText(file, line, new UTF8Encoding(false));
            }
            catch { }
            try
            {
                MessageBoxW(IntPtr.Zero, text, "启动错误 / Startup error", MB_OK | MB_ICONERROR);
            }
            catch { }
        }
    }
}
