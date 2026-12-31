using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Kaleidoscope.Security;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.App.ViewModels;
using RFIDPostPro.App.Views;
using RFIDPostPro.Business;

namespace RFIDPostPro.App
{
    /// <summary>
    /// 应用启动链（splash 无 → 直接主窗；配置装配 → 宿主初始化 → 主窗）。
    ///
    /// <para>
    /// 【启动顺序为什么是这个顺序】<br/>
    /// ⓪ 进程配置守卫在 <see cref="Program.Main"/> 里先跑（纯 BCL 检查 exe.config 的
    ///    &lt;codeBase&gt;/越界 &lt;probing&gt;/appDomainManager，早于 App 构造与 App.xaml 资源加载）<br/>
    /// ① 异常兜底先装（后面任何一步出错都要能弹框而不是静默退出）<br/>
    /// ② 授权身份先定（产品 ID + 授权文件路径，晚于第一次 LicenseGate 调用就晚了）<br/>
    /// ③ AppHost 初始化（读配置 + 建日志器 + 装配设备）<br/>
    /// ④ 主题先应用（主窗构造时就会解析 DynamicResource，晚了会闪一帧错误色）<br/>
    /// ⑤ 主窗构造（VM 从 AppHost 拉数据）<br/>
    /// ⑥ 显示后再 Start（避免"窗口还没画完就开始轮询"导致的启动卡顿）
    /// </para>
    ///
    /// <para>
    /// 【为什么 Start 放在 Loaded 而不是构造后】<br/>
    /// Start 会连 6 台设备（每台最多 3 秒超时），虽然都在后台线程，
    /// 但构造期启动会让"窗口出现"和"设备连接"竞争 CPU/日志 IO，
    /// 现场表现是启动瞬间界面发白。放到 Loaded 之后，先让界面画出来。
    /// </para>
    /// </summary>
    public partial class App : System.Windows.Application
    {
        /// <summary>全局宿主（整个进程一份）。</summary>
        public static AppHost Host { get; private set; }

        /// <summary>主窗 VM（退出时保存配置用）。</summary>
        public static MainViewModel MainVm { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // ① 全局异常兜底：任何未处理异常都要留下痕迹（现场排障的唯一线索）
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            // ⓪ 按 Alt 不弹键盘焦点框：WPF 把单独的 Alt 当作「显示键盘线索」的切换信号
            //    （系统默认的黑色虚线框/访问键下划线），会让当前焦点元素/窗口挂上虚线框
            //    且一直不消失（本程序没有菜单栏，Alt 没有导航用途，反而干扰现场）。
            //    在输入管道最前端的 PreProcessInput 直接吞掉单独的 LeftAlt/RightAlt 输入；
            //    Tab 键盘导航的紫色焦点框（AppFocusVisual）保留原样。
            //    组合键（Alt+F4 / Alt+Tab 等）的 SystemKey 是目标键码，不受影响。
            InputManager.Current.PreProcessInput += OnGlobalPreProcessInput;

            // ⓪ 进程配置守卫（P0）在 Program.Main 里已先执行（早于 App 构造与 App.xaml 加载）。

            // ② 授权产品身份（必须在任何 LicenseGate 调用之前）
            //    · HostProductId 决定设备码前缀与验签时的产品比对，默认是 HJVision(0xFFFF)，
            //      不改的话本机设备码会印成 HUAJI-，签出来的码也会被当成别的产品。
            //    · 授权记录落到 data\LicenseState.ini（与设计稿文案一致），
            //      随 00_ExeBuild\data 一起备份；该目录已在 .gitignore 里，不会误提交。
            LicenseGate.HostProductId = LicenseCodec.ProductRfid;
            LicenseGate.StateIniPathOverride = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "data", "LicenseState.ini");
            //    回拨水位单独一个注册表根：多产品装同一台机器时互不干扰
            //    （库默认 Software\HuaJiVision\License，与 HJVision 共享会把别人的时间戳当自己的）。
            LicenseGate.RegRootOverride = @"Software\RFIDPostPro\License";

            // ③ 宿主初始化（内部读配置，配置坏了会回退默认值并给 ConfigWarning）
            //    【为什么语言要先读一次】Host.Initialize 内部会建日志器、装配设备，
            //    期间会写"设备重连失败"这类日志。如果等 Host 初始化完再装语言，
            //    这批启动日志就固定成了中文——切英文后现场看到日志还是中文。
            //    这里先用一个轻量读取只取 ui.language，把语言装好再初始化宿主。
            Loc.Initialize(PeekConfiguredLanguage());

            Host = new AppHost();
            try
            {
                Host.Initialize("appsettings.json");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Services.Localization.Loc.F("程序初始化失败：\n\n{0}\n\n{1}", ex.Message, ex.StackTrace),
                    Services.Localization.Loc.T("启动错误"), MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            // ③之二 弹窗壳参数（库 KxShellDefaults，宿主级常量设一次，全部弹窗生效）
            //   · UseContentClip=true：**弹窗四角全圆的关键开关**。
            //     WPF 的 Border.CornerRadius 只裁自身背景、不裁子元素——本项目弹窗
            //     内容根是实底 Grid（Background=PanelBrush），不开这个开关就会把
            //     卡片下两角的圆弧填成方角，弹窗变成"上圆下方"（库文件头
            //     【血泪随迁】记的原案例）。开启后库给内容挂 RectangleGeometry
            //     圆角 Clip，半径=外弧−1px 边框内缘弧：角部既透空又不盖住 1px 边框，
            //     最大化自动归零、还原自动恢复。
            //   · ShadowMargin 保持库默认 14：卡片与窗边留 14px 给浮层投影
            //     （Fx.WinShadow）。不能靠加大留白换"更柔的阴影"——留白由
            //     窗口矩形内缩，加大会直接压缩弹窗内容区（实测 18px 时
            //     关于软件弹出竖向滚动条）。14px 内的正确做法是让阴影
            //     尾部收敛：Blur ≤16、Depth ≤3（键值见 DialogShell*.xaml）。
            KxShellDefaults.UseContentClip = true;

            // ③之三 语言（配置里的 ui.language）——必须早于主题与主窗：
            //   · 语言包会按语种覆盖 Fn.UiFont（泰语/藏语/维吾尔文需要各自字体），
            //     晚于主窗构造会先画一帧雅黑再跳字体；
            //   · 维吾尔文要整界面 RTL，FlowDirection 必须在首次渲染前设好，
            //     否则会看到"先从左到右画一遍、再整体翻过来"的抖动。
            //   · 这里再装一次是"以宿主规范化后的配置为准"：PeekConfiguredLanguage
            //     只是轻量预读（可能读到拼错的语种代码），Host 会把它规范成合法值。
            Loc.Initialize(Host.Settings != null && Host.Settings.Ui != null
                ? Host.Settings.Ui.Language
                : null);
            UiDirection.Initialize();

            // ④ 主题（配置里的 ui.theme）
            ThemeService.Apply(Host.Settings.Ui);

            // ④之二 首次授权重算（UI 线程，必须在主窗 VM 构造前）：
            //   主窗构造时顶栏就会读 LicenseGate.CurrentState 画授权胶囊，不先算会误显示"未激活"；
            //   后续在开始采集 / 用户切换采集 / 激活成功后 / 每小时巡检再调 Refresh。
            LicenseGate.Refresh();

            // ⑤ 主窗
            MainWindow window;
            try
            {
                MainVm = new MainViewModel(Host);
                window = new MainWindow();
                window.DataContext = MainVm;
                MainWindow = window;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Services.Localization.Loc.F("主界面加载失败：\n\n{0}\n\n{1}", ex.Message, ex.StackTrace),
                    Services.Localization.Loc.T("启动错误"), MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            window.Show();

            // ⑥ 界面画出来之后再启动采集
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    MainVm.StartCollecting();
                }
                catch (Exception ex)
                {
                    Host.Logger?.Write(Services.Localization.Loc.T("启动采集失败"), ex);
                }
            }), DispatcherPriority.ApplicationIdle);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (MainVm != null) MainVm.SaveOnExit();
            }
            catch { }

            try
            {
                if (Host != null) Host.Dispose();
            }
            catch { }

            base.OnExit(e);
        }

        /// <summary>
        /// 轻量预读配置里的语言代码（只读 ui.language，不做任何校验/装配）。
        /// <para>
        /// 【为什么单独一个方法】语言必须在 <see cref="AppHost.Initialize"/> 之前装好，
        /// 否则宿主初始化期间写的日志会固定成中文。但此时 Host 还没建，
        /// 拿不到 Settings，只能直接读一次 JSON。
        /// </para>
        /// <para>
        /// 读失败（文件不存在 / JSON 坏 / 字段缺失）一律返回 null，
        /// 由 <see cref="Loc"/> 回落简体中文——启动链绝不因为预读失败而中断。
        /// </para>
        /// </summary>
        private static string PeekConfiguredLanguage()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                if (!File.Exists(path)) return null;

                using (System.Text.Json.JsonDocument doc =
                    System.Text.Json.JsonDocument.Parse(
                        File.ReadAllText(path, Encoding.UTF8),
                        new System.Text.Json.JsonDocumentOptions
                        {
                            CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                            AllowTrailingCommas = true
                        }))
                {
                    System.Text.Json.JsonElement root = doc.RootElement;
                    System.Text.Json.JsonElement ui;
                    if (!root.TryGetProperty("Ui", out ui)) return null;

                    System.Text.Json.JsonElement lang;
                    if (!ui.TryGetProperty("Language", out lang)) return null;
                    if (lang.ValueKind != System.Text.Json.JsonValueKind.String) return null;

                    return lang.GetString();
                }
            }
            catch
            {
                return null;
            }
        }

        // ================= 异常兜底 =================

        /// <summary>
        /// 输入管道入口拦截：吞掉单独的 Alt 键输入，避免 WPF 进入「显示键盘线索」状态
        /// 后给当前焦点元素/窗口画系统虚线焦点框且一直不消失（本程序没有菜单栏，
        /// Alt 没有导航用途）。Tab 键导航不受影响（拿到的是 Key.Tab，不是 LeftAlt/RightAlt）。
        /// </summary>
        private static void OnGlobalPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            KeyEventArgs ke = e.StagingItem.Input as KeyEventArgs;
            if (ke == null) return;

            if (ke.Key == Key.System
                && (ke.SystemKey == Key.LeftAlt || ke.SystemKey == Key.RightAlt))
            {
                // 只把路由事件标记已处理，不 e.Cancel()：
                // 取消整条输入会让 WPF 内部的 Alt 修饰键状态收不到抬起、残留成「仍按下」，
                // 紧接着的第一次 Tab 就会被当成 Alt+Tab 而不生效。
                ke.Handled = true;
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // UI 线程异常：记日志 + 弹一次框 + 标记已处理（不让程序直接死）
            try
            {
                Host?.Logger?.Write(Services.Localization.Loc.T("UI 线程未处理异常"), e.Exception);
            }
            catch { }

            MessageBox.Show(
                Services.Localization.Loc.F("程序遇到一个错误，但已阻止崩溃：\n\n{0}\n\n详细信息已写入日志。如反复出现请联系设备工程师。", e.Exception.Message),
                Services.Localization.Loc.T("运行错误"), MessageBoxButton.OK, MessageBoxImage.Warning);

            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            // 后台线程未处理异常：.NET 这里已经无法阻止进程退出，只能留下痕迹
            try
            {
                Exception ex = e.ExceptionObject as Exception;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(Loc.T("========== 后台线程未处理异常，进程即将退出 =========="));
                sb.AppendLine(ex == null ? e.ExceptionObject?.ToString() : ex.ToString());

                Host?.Logger?.Write(sb.ToString());
            }
            catch { }
        }

        private void OnUnobservedTaskException(object sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            // Task 的异常没人 await：记日志并标记已观察（否则会累积）
            try
            {
                Host?.Logger?.Write(Services.Localization.Loc.T("未观察的 Task 异常"), e.Exception);
            }
            catch { }

            e.SetObserved();
        }
    }
}
