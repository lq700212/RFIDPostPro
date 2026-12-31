using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kaleidoscope.UI.Converters;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.Converters;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.App.ViewModels;
using RFIDPostPro.App.Views;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Infrastructure.Security;

namespace UiShot
{
    /// <summary>
    /// README 截图入口：离屏创建主窗，喂演示数据，逐页渲染 PNG。
    ///
    /// <para>
    /// 【后台安静四件套】ShowActivated=false / ShowInTaskbar=false /
    /// Left=Top=-20000 / 渲染走 RenderTargetBitmap 而不是屏幕抓取。
    /// 截图过程中不会抢占用户正在操作的窗口，也不会进任务栏。
    /// </para>
    /// </summary>
    internal static class Program
    {
        private const int Width = 1440;
        private const int Height = 900;

        [STAThread]
        private static int Main(string[] args)
        {
            // --live：不截图，把演示数据塞进真实主窗并停在屏幕上，供人工/自动化
            // 验证交互（典型场景：DataGrid 列宽拖动这种"静态截图看不出来"的改动）。
            // --live-diag：同上但停在通讯调试助手页（验证导出报文等交互）。
            // 离屏截图路径（不带参数）行为完全不变。
            bool live = args != null && Array.IndexOf(args, "--live") >= 0;
            bool liveDiag = args != null && Array.IndexOf(args, "--live-diag") >= 0;
            // --selftest-dialog：离屏渲染「MES 自测」弹窗（初始态 + 回环跑完态 + 深色态），
            // 用于目检本弹窗深浅色与结果行样式；输出到临时目录，不写仓库文档图片。
            bool selftestDialog = args != null && Array.IndexOf(args, "--selftest-dialog") >= 0;
            // --login-dialog：离屏渲染登录弹窗（浅色 / 深色）并校验记住密码回填、切换账号联动、dev 不记住；
            // 输出到临时目录，用 UiShot 自己 bin 下的 data（不碰 00_ExeBuild）。
            // --login-live：同 --login-dialog，但把弹窗停在前台并展开历史下拉 12 秒，供真机目检（Popups 需整屏截图）；
            // --login-live-dark：同上，但用深色主题（夜间现场目检）。
            bool loginLiveDark = args != null && Array.IndexOf(args, "--login-live-dark") >= 0;
            bool loginLive = loginLiveDark || (args != null && Array.IndexOf(args, "--login-live") >= 0);
            bool loginDialog = loginLive || (args != null && Array.IndexOf(args, "--login-dialog") >= 0);
            live = live || liveDiag || loginLive;

            string root = FindRepoRoot();
            string errorPath = Path.Combine(root, "tools", "UiShot", "uishot_error.txt");

            try
            {
                // 配置、data、日志都以运行目录为基准（只读配置，不写回）
                Directory.SetCurrentDirectory(Path.Combine(root, "00_ExeBuild"));
                string outDir = Path.Combine(root, "docs", "images", "desktop");
                Directory.CreateDirectory(outDir);

                // 不使用 App.xaml.cs 的启动链（它会连接设备并 Show 窗口），
                // 这里手动装配与 App.xaml 完全一致的资源：
                //   3 个字典（主题 / 控件样式 / 弹窗外壳）+ App.xaml 里的转换器资源。
                // 绝对 pack URI 显式带 RFIDPostPro 程序集名，避免 WPF 去 UiShot.exe 里找。
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                app.Resources.MergedDictionaries.Add(LoadDict("Themes/ThemeLight.xaml"));
                app.Resources.MergedDictionaries.Add(LoadDict("Themes/Controls.xaml"));
                app.Resources.MergedDictionaries.Add(LoadDict("Themes/DialogShellLight.xaml"));

                app.Resources["BoolToVis"] = new TrueToVisibilityConverter();
                app.Resources["InverseBool"] = new InverseBoolConverter();
                app.Resources["StringToVis"] = new StringToVisibilityConverter();
                app.Resources["ConnToBrush"] = new ConnectionToBrushConverter();
                app.Resources["ConnToDimBrush"] = new ConnectionToDimBrushConverter();
                app.Resources["OnlineToBrush"] = new OnlineCountToBrushConverter();
                app.Resources["ResultToBrush"] = new ResultToBrushConverter();
                app.Resources["CountToVis"] = new CountToVisibilityConverter();
                app.Resources["Thousand"] = new ThousandSeparatorConverter();
                app.Resources["RatioToPercent"] = new RatioToPercentConverter();

                AppHost host = new AppHost();
                // UiShot 自己的 data\read-records.db（在 harness bin 目录，不碰 00_ExeBuild）：
                // 每次截图前删旧库，保证数据查询页的演示数据固定为 280 条、不逐次累积。
                try
                {
                    string demoDb = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "read-records.db");
                    if (File.Exists(demoDb)) File.Delete(demoDb);
                    string demoJournal = demoDb + "-journal";
                    if (File.Exists(demoJournal)) File.Delete(demoJournal);
                }
                catch { }
                // 用绝对路径读运行目录的配置：JsonConfigRepository 的相对路径按
                // 程序集目录解析（UiShot.exe 的 bin），会和现场实际配置脱节，
                // 截图里出现几年前的旧工位口径。
                host.Initialize(Path.Combine(root, "00_ExeBuild", "appsettings.json"));
                ThemeService.Apply(true);           // 先截深色图（交付默认是浅色，见下）

                // 语言包必须装：所有界面文案都是 {loc:Loc '原文'}（内部转 DynamicResource），
                // 不 Initialize 的话资源键不存在，DynamicResource 找不到键会变空值
                // （不是回落原文）——截出来的图整片空白，看不出排版问题。
                Loc.Initialize(host.Settings != null && host.Settings.Ui != null
                    ? host.Settings.Ui.Language
                    : "zh-CN");

                if (loginDialog)
                {
                    string shotDir = Path.Combine(Path.GetTempPath(), "rfidpostpro-uishot-login");
                    Directory.CreateDirectory(shotDir);

                    // 清掉 harness 旧的登录历史与记住密码，播种典型现场状态：
                    // 历史有 operator1 / admin，admin 勾了记住密码（DPAPI 加密）
                    string dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                    Directory.CreateDirectory(dataDir);
                    string histPath = Path.Combine(dataDir, "login-history.json");
                    try
                    {
                        if (File.Exists(histPath)) File.Delete(histPath);
                        foreach (string f in Directory.GetFiles(dataDir, LoginHistoryStore.RememberedFilePrefix + "*.dat"))
                            File.Delete(f);
                    }
                    catch { }

                    // 让 harness 的 admin 密码确定下来（只改 UiShot 自己 bin 下的 users.json）
                    string pwdError;
                    host.Accounts.SetPassword("admin", "admin123", out pwdError);

                    LoginHistoryStore seed = new LoginHistoryStore(histPath);
                    seed.Remember("operator1");
                    seed.Remember("admin");
                    seed.SavePassword("admin", "admin123");
                    seed.SavePassword("dev", "stale");
                    if (File.Exists(Path.Combine(dataDir, "remembered_dev.dat")))
                        Console.WriteLine("FAIL: dev 不应生成记住密码文件");

                    LoginViewModel loginVm = new LoginViewModel(host.Accounts, seed);
                    if (loginLive) ThemeService.Apply(loginLiveDark);
                    LoginDialog dialog = new LoginDialog
                    {
                        DataContext = loginVm,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        ShowActivated = loginLive,
                        ShowInTaskbar = loginLive,
                        Left = loginLive ? 160 : -20000,
                        Top = loginLive ? 120 : -20000
                    };
                    dialog.Show();
                    Pump(dialog);

                    if (loginLive)
                    {
                        // 真机目检：展开历史下拉（Popup 是独立 HWND，离屏 RenderTargetBitmap 拍不到），停留 12 秒
                        System.Windows.Controls.Primitives.Popup historyPopup =
                            dialog.FindName("HistoryPopup") as System.Windows.Controls.Primitives.Popup;
                        if (historyPopup != null)
                        {
                            // 目检期间屏蔽失焦自动收起：截图切换窗口会让弹窗失活，
                            // StaysOpen=False 的 Popup 会被系统立刻收掉，深色目检就拍不到下拉。
                            historyPopup.StaysOpen = true;
                            historyPopup.IsOpen = true;
                        }
                        DateTime liveEnd = DateTime.UtcNow.AddSeconds(12);
                        while (DateTime.UtcNow < liveEnd)
                        {
                            DoEvents(dialog, 2);
                            System.Threading.Thread.Sleep(30);
                        }
                        dialog.Close();
                        host.Dispose();
                        Environment.Exit(0);
                        return 0;
                    }

                    PasswordBox pwdInput = dialog.FindName("PasswordInput") as PasswordBox;
                    Console.WriteLine("登录弹窗：初始账号=" + loginVm.UserName
                        + " 勾选=" + loginVm.RememberPassword
                        + " 回填=" + (pwdInput != null && pwdInput.Password == "admin123" ? "OK" : "FAIL"));
                    if (pwdInput == null || pwdInput.Password != "admin123" || !loginVm.RememberPassword)
                        Console.WriteLine("FAIL: 初始账号记住密码回填或勾选不对");

                    ThemeService.Apply(false);
                    Pump(dialog);
                    ShotWindow(dialog, shotDir, "login_light.png");
                    ThemeService.Apply(true);
                    Pump(dialog);
                    ShotWindow(dialog, shotDir, "login_dark.png");

                    // 切换账号：无记住密码 → 清空 + 取消勾选；切回 → 回填 + 勾选
                    loginVm.UserName = "operator1";
                    Pump(dialog);
                    Console.WriteLine("切 operator1：勾选=" + loginVm.RememberPassword
                        + " 密码空=" + (pwdInput != null && pwdInput.Password.Length == 0));
                    if (loginVm.RememberPassword || pwdInput == null || pwdInput.Password.Length != 0)
                        Console.WriteLine("FAIL: 切到无记住密码账号未清空/取消勾选");

                    loginVm.UserName = "admin";
                    Pump(dialog);
                    Console.WriteLine("切回 admin：勾选=" + loginVm.RememberPassword
                        + " 回填=" + (pwdInput != null && pwdInput.Password == "admin123" ? "OK" : "FAIL"));
                    if (!loginVm.RememberPassword || pwdInput == null || pwdInput.Password != "admin123")
                        Console.WriteLine("FAIL: 切回 admin 未回填记住密码");

                    // 勾选登录 → 保留记住密码；取消勾选登录 → 清掉记住密码
                    Console.WriteLine("勾选登录=" + loginVm.TryLogin("admin123"));
                    string loaded;
                    Console.WriteLine("登录后仍记住密码=" + seed.TryLoadPassword("admin", out loaded));

                    LoginViewModel vm2 = new LoginViewModel(host.Accounts, seed);
                    vm2.RememberPassword = false;
                    bool ok2 = vm2.TryLogin("admin123");
                    Console.WriteLine("取消勾选登录=" + ok2
                        + " 已清掉记住密码=" + !seed.TryLoadPassword("admin", out loaded));

                    // dev：不进历史、不写上次账号、不保存密码
                    seed.SavePassword("dev", "stale");
                    LoginViewModel vm3 = new LoginViewModel(host.Accounts, seed);
                    vm3.UserName = "dev";
                    bool devOk = vm3.TryLogin("dev123");
                    string dummy;
                    Console.WriteLine("dev 登录=" + devOk
                        + " 历史不含 dev=" + !ContainsIgnoreCase(seed.UserNames, "dev")
                        + " 上次账号非 dev=" + !LoginHistoryStore.IsDevUser(seed.LastUserName)
                        + " 无 dev 密码=" + !seed.TryLoadPassword("dev", out dummy));

                    dialog.Close();
                    host.Dispose();
                    Environment.Exit(0);
                    return 0;
                }

                if (selftestDialog)
                {
                    string shotDir = Path.Combine(Path.GetTempPath(), "rfidpostpro-uishot-selftest");
                    Directory.CreateDirectory(shotDir);

                    ThemeService.Apply(false);

                    MainViewModel shotVm = new MainViewModel(host);
                    RFIDPostPro.Domain.Entities.UserAccount dev =
                        host.Accounts == null ? null : host.Accounts.Verify("dev", "dev123");
                    if (dev != null) Reflect.Call(shotVm, "SetCurrentUser", dev);

                    MainWindow shotWin = new MainWindow
                    {
                        DataContext = shotVm,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                        Left = -20000,
                        Top = -20000,
                        Width = Width,
                        Height = Height,
                        WindowState = WindowState.Normal
                    };
                    shotWin.Show();
                    Pump(shotWin);

                    // 手动跑 Main 时 WPF 还没装 DispatcherSynchronizationContext；
                    // 补上后 await 续体才会像真实程序一样回到 UI 线程，async void 命令才能驱动界面。
                    System.Threading.SynchronizationContext.SetSynchronizationContext(
                        new DispatcherSynchronizationContext(shotWin.Dispatcher));

                    // 切到调试助手的 MES 分段（初始态）
                    // 必须先切页面再切分段：只设 IsMesMode 不会离开总览页
                    shotVm.IsDiagnosticsPageSelected = true;
                    shotVm.Diagnostics.IsMesMode = true;
                    Pump(shotWin);
                    Shot(shotWin, shotDir, "mes_probe_light_before.png");

                    // 本机起一个假 MES：接受连接、读一帧、立刻关闭且不回包。
                    // 用来复现现场「一上报就断开」，同时验证 7 组对照里
                    // 「0 对照组能保持、1~6 全被断」这个关键判据是否显示正确。
                    System.Net.Sockets.TcpListener fakeMes =
                        new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                    fakeMes.Start();
                    int fakePort = ((System.Net.IPEndPoint)fakeMes.LocalEndpoint).Port;
                    System.Threading.Thread fakeThread = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            while (true)
                            {
                                using (System.Net.Sockets.TcpClient client = fakeMes.AcceptTcpClient())
                                {
                                    System.Net.Sockets.NetworkStream s = client.GetStream();
                                    byte[] buf = new byte[256];
                                    int got = 0;
                                    try { s.ReadTimeout = 1200; got = s.Read(buf, 0, buf.Length); } catch { }

                                    // 只有真的收到数据才关（模拟"解析失败主动 close"）；
                                    // 对照组不发数据 → 保持连接，这样 0 组才能显示"超时无回"，
                                    // 才验证得出"链路通、报文不被接受"这个关键判据。
                                    if (got > 0)
                                    {
                                        try { client.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send); } catch { }
                                        System.Threading.Thread.Sleep(30);
                                    }
                                    else
                                    {
                                        System.Threading.Thread.Sleep(1500);
                                    }
                                }
                            }
                        }
                        catch { }
                        finally { try { fakeMes.Stop(); } catch { } }
                    });
                    fakeThread.IsBackground = true;
                    fakeThread.Start();

                    shotVm.Diagnostics.MesHostText = "127.0.0.1";
                    shotVm.Diagnostics.MesPortText = fakePort.ToString();
                    shotVm.Diagnostics.RunMesProbeCommand.Execute(null);

                    DateTime deadline = DateTime.UtcNow.AddSeconds(40);
                    while (shotVm.Diagnostics.IsMesProbing && DateTime.UtcNow < deadline)
                    {
                        DoEvents(shotWin);
                        System.Threading.Thread.Sleep(30);
                    }
                    DoEvents(shotWin);
                    DoEvents(shotWin);
                    Shot(shotWin, shotDir, "mes_probe_light_after.png");

                    // ---- 手动上报（v0.0.68）：真跑一次 VM 命令 + 假 MES 回 REC ----
                    // 验证的是「界面填两个号 → 组生产报文 → 拿回包 → 显示在结果卡」整条链，
                    // 光看对照诊断覆盖不到这条（它是独立连接 + 一次性发送）。
                    System.Net.Sockets.TcpListener manualMes =
                        new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                    manualMes.Start();
                    int manualPort = ((System.Net.IPEndPoint)manualMes.LocalEndpoint).Port;
                    System.Threading.Thread manualThread = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            using (System.Net.Sockets.TcpClient client = manualMes.AcceptTcpClient())
                            {
                                System.Net.Sockets.NetworkStream s = client.GetStream();
                                byte[] buf = new byte[256];
                                try { s.ReadTimeout = 2000; s.Read(buf, 0, buf.Length); } catch { }
                                byte[] reply = System.Text.Encoding.ASCII.GetBytes("REC@X0028&4101:OK");
                                s.Write(reply, 0, reply.Length);
                                s.Flush();
                                System.Threading.Thread.Sleep(80);
                            }
                        }
                        catch { }
                        finally { try { manualMes.Stop(); } catch { } }
                    });
                    manualThread.IsBackground = true;
                    manualThread.Start();

                    shotVm.Diagnostics.MesHostText = "127.0.0.1";
                    shotVm.Diagnostics.MesPortText = manualPort.ToString();
                    shotVm.Diagnostics.MesCarrierText = "0028";
                    shotVm.Diagnostics.MesStationText = "4101";
                    shotVm.Diagnostics.RunManualReportCommand.Execute(null);

                    DateTime manualDeadline = DateTime.UtcNow.AddSeconds(20);
                    while (shotVm.Diagnostics.IsManualReporting && DateTime.UtcNow < manualDeadline)
                    {
                        DoEvents(shotWin);
                        System.Threading.Thread.Sleep(30);
                    }
                    DoEvents(shotWin);
                    DoEvents(shotWin);

                    string manualReply = shotVm.Diagnostics.ManualReportReplyText ?? "";
                    Console.WriteLine("手动上报回包：" + manualReply.Replace("\r", "\\r").Replace("\n", "\\n"));
                    if (manualReply.IndexOf("REC@X0028&4101:OK", StringComparison.Ordinal) < 0)
                    {
                        Console.WriteLine("FAIL: 手动上报未拿到 REC 回包");
                    }
                    Shot(shotWin, shotDir, "mes_manual_light.png");

                    ThemeService.Apply(true);
                    DoEvents(shotWin);
                    Shot(shotWin, shotDir, "mes_probe_dark_after.png");

                    shotWin.Close();
                    host.Dispose();
                    Environment.Exit(0);
                    return 0;
                }

                // 设备地址不脱敏：截图直接用配置里的真实设备 IP，不再覆盖成示例段
                // 天线映射不铺演示数据：出厂默认已按《天线逐口确认表》配好 48 口，
                // 截图直接用真实映射，才能反映现场打开时的样子。

                MainViewModel vm = new MainViewModel(host);

                // 调试助手只对 dev 可见（MainViewModel.SelectedPage 会拦截非 dev 跳转），
                // 截图工具必须真实登录 dev，否则 05_diagnostics.png 会静默截成上一页。
                // 走它自己的 SetCurrentUser 处理链，不改生产代码。
                RFIDPostPro.Domain.Entities.UserAccount devAccount =
                    host.Accounts == null ? null : host.Accounts.Verify("dev", "dev123");
                if (devAccount == null)
                    throw new InvalidOperationException("截图需要 dev 账号（用于进入仅开发者可见的调试助手页）");
                Reflect.Call(vm, "SetCurrentUser", devAccount);

                MainWindow win = new MainWindow
                {
                    DataContext = vm,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = live,
                    ShowInTaskbar = live,
                    Left = live ? 40 : -20000,
                    Top = live ? 40 : -20000,
                    Width = Width,
                    Height = Height,
                    WindowState = WindowState.Normal
                };

                win.Show();
                Pump(win);

                // 手动上报命令是 async void：手动 PushFrame 的截图循环默认没有
                // DispatcherSynchronizationContext，await 续体会落到线程池线程改绑定属性；
                // 按真实主程序补上，续体才能像现场一样回到 UI 线程。
                System.Threading.SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(win.Dispatcher));

                DemoSeeder.Seed(host, vm);
                Pump(win);

                DumpCatalogDiff(vm, host.Settings);

                if (live)
                {
                    // 与现场一致用浅色主题；默认停在数据查询页方便拖动列头验证。
                    ThemeService.Apply(false);
                    if (liveDiag)
                        vm.IsDiagnosticsPageSelected = true;
                    else
                        vm.IsRecordsPageSelected = true;
                    Pump(win);
                    win.Activate();
                    app.Run(win);          // 阻塞到窗口关闭
                    host.Dispose();
                    return 0;
                }

                // 1~5：深色主题下逐页渲染（日志已并入首屏，不再有独立日志页）
                vm.IsMainPageSelected = true;
                Pump(win);
                Shot(win, outDir, "01_overview.png");

                vm.IsDevicesPageSelected = true;
                Pump(win);
                // 展开"通讯参数"，让设备页展示低频配置项（真实点击，不是直接改 Visibility）
                ToggleCommParams(win);
                Pump(win);
                Shot(win, outDir, "02_devices.png");
                ToggleCommParams(win);   // 收起，保持其他页的默认状态

                vm.IsStationsPageSelected = true;
                Pump(win);
                Shot(win, outDir, "03_stations.png");

                vm.IsRecordsPageSelected = true;
                Pump(win);
                Shot(win, outDir, "04_records.png");

                vm.IsDiagnosticsPageSelected = true;
                Pump(win);
                Shot(win, outDir, "05_diagnostics.png");

                // 5b：调试助手 › MES 上报分段（v0.0.68 手动上报）：实跑一次本机回环上报再拍，
                // 图里能看到「填载体号 + 工位号 → 生产模板组帧 → MES 回复」的完成后状态。
                RunManualReportShot(vm, win);
                Shot(win, outDir, "05b_diagnostics_mes.png");

                // 天线感应灯墙（所有角色可用；不依赖抓包）
                vm.IsSensePageSelected = true;
                Pump(win);
                DemoSeeder.SeedSense(vm, DateTime.Now);
                Pump(win);
                Shot(win, outDir, "10_sense.png");

                // 通用配置页（dev 专属；同样靠上面真实登录 dev 才进得去）
                vm.IsProtocolPageSelected = true;
                Pump(win);
                Shot(win, outDir, "06_protocol.png");

                // 同一页的"试算工具"分组（左侧导航最后一项）
                foreach (GroupViewModel g in vm.Protocol.Groups)
                {
                    if (!g.IsTools) continue;
                    g.IsSelected = true;
                    break;
                }
                Pump(win);
                Shot(win, outDir, "06b_protocol_tools.png");

                // 7：浅色主题对照（与 Ctrl+D 走同一个 ThemeService）
                ThemeService.Apply(false);
                vm.IsMainPageSelected = true;
                Pump(win);
                Shot(win, outDir, "07_overview_light.png");

                // 7b：浅色主题 + 单设备筛选的灯墙（灯格更大，便于现场贴着工位看）
                vm.IsSensePageSelected = true;
                Pump(win);
                if (vm.Sense.DeviceOptions.Count > 1)
                    vm.Sense.SelectedDeviceFilter = vm.Sense.DeviceOptions[1];
                DemoSeeder.SeedSense(vm, DateTime.Now);
                Pump(win);
                Shot(win, outDir, "10b_sense_light.png");

                host.Dispose();
                Environment.Exit(0);
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(errorPath));
                    File.WriteAllText(errorPath, ex.ToString());
                }
                catch { }
                return 1;
            }
        }

        /// <summary>
        /// 打印"通用配置页里与出厂默认不同"的项。
        /// <para>
        /// 正常情况下全新配置应该一项都不差；截图里出现差异说明默认值有漂移
        /// （目录里的默认值与配置工厂不一致），先在这里看见比在截图里猜快。
        /// </para>
        /// </summary>
        private static void DumpCatalogDiff(MainViewModel vm, AppSettings settings)
        {
            if (vm.Protocol == null || settings == null) return;

            foreach (GroupViewModel group in vm.Protocol.Groups)
            {
                foreach (FieldViewModel field in group.Fields)
                {
                    string current = field.Def.Get(settings);
                    if (!string.Equals(current ?? "", field.Def.DefaultValue ?? "", StringComparison.Ordinal))
                        Console.WriteLine("catalog-diff " + field.Path + " current=[" + current + "] default=["
                            + field.Def.DefaultValue + "]");
                }
            }
        }

        /// <summary>按主程序程序集加载资源字典（绝对 pack URI，不依赖入口程序集）。</summary>
        private static ResourceDictionary LoadDict(string relativePath)
        {
            return new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/RFIDPostPro;component/" + relativePath,
                    UriKind.Absolute)
            };
        }

        /// <summary>处理一轮 Dispatcher 待办（async continuation / 数据绑定 / 布局）。</summary>
        private static void DoEvents(Window win, int rounds = 4)
        {
            for (int i = 0; i < rounds; i++)
            {
                DispatcherFrame frame = new DispatcherFrame();
                win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                win.UpdateLayout();
            }
        }

        /// <summary>等布局 / 绑定 / ContentControl 模板实例化跑完（不睡固定时长）。</summary>
        private static void Pump(Window win, int rounds = 6)
        {
            for (int i = 0; i < rounds; i++)
            {
                win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle);
                win.UpdateLayout();
            }
        }

        /// <summary>
        /// 为 README 的 MES 上报截图实跑一次手动上报：
        /// 本机临时 TCP 假 MES 收到一帧后回 `REC@X0028&4101:OK`（与现场同格式），
        /// 走生产同一个 RunManualReportCommand（不写记录/不进队列）。
        /// </summary>
        private static void RunManualReportShot(MainViewModel vm, Window win)
        {
            System.Net.Sockets.TcpListener listener =
                new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

            System.Threading.Thread server = new System.Threading.Thread(() =>
            {
                try
                {
                    using (System.Net.Sockets.TcpClient client = listener.AcceptTcpClient())
                    {
                        System.Net.Sockets.NetworkStream s = client.GetStream();
                        byte[] buf = new byte[256];
                        try { s.ReadTimeout = 2000; s.Read(buf, 0, buf.Length); } catch { }
                        byte[] reply = System.Text.Encoding.ASCII.GetBytes("REC@X0028&4101:OK");
                        s.Write(reply, 0, reply.Length);
                        s.Flush();
                        System.Threading.Thread.Sleep(80);
                    }
                }
                catch { }
                finally { try { listener.Stop(); } catch { } }
            });
            server.IsBackground = true;
            server.Start();

            vm.Diagnostics.IsMesMode = true;
            DoEvents(win);
            vm.Diagnostics.MesHostText = "127.0.0.1";
            vm.Diagnostics.MesPortText = port.ToString();
            vm.Diagnostics.MesCarrierText = "0028";
            vm.Diagnostics.MesStationText = "4101";
            vm.Diagnostics.RunManualReportCommand.Execute(null);

            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            while (vm.Diagnostics.IsManualReporting && DateTime.UtcNow < deadline)
            {
                DoEvents(win);
                System.Threading.Thread.Sleep(30);
            }
            DoEvents(win);
            DoEvents(win);

            string replyText = vm.Diagnostics.ManualReportReplyText ?? "";
            Console.WriteLine("手动上报回包（05b）："
                + replyText.Replace("\r", "\\r").Replace("\n", "\\n"));
            if (replyText.IndexOf("REC@X0028&4101:OK", StringComparison.Ordinal) < 0)
                Console.WriteLine("FAIL: 05b 手动上报未拿到 REC 回包");
        }

        /// <summary>点一下"通讯参数"折叠头（真实点击，走 View 的 Click handler）。</summary>
        private static void ToggleCommParams(Window win)
        {
            Button button = FindByName<Button>(win, "CommHeaderButton");
            if (button != null)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        private static T FindByName<T>(DependencyObject root, string name)
            where T : FrameworkElement
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                T element = child as T;
                if (element != null && element.Name == name) return element;

                T found = FindByName<T>(child, name);
                if (found != null) return found;
            }
            return null;
        }

        private static void Shot(Window win, string dir, string fileName)
        {
            // 主题揭示过渡会在主窗最上层盖旧主题快照 + 光晕，离屏截图必须先把过渡取消，
            // 否则 RenderTargetBitmap 会把半截动画拍进文档图片（--live 不经过这里，保留动画）。
            CancelThemeReveal();
            win.UpdateLayout();

            FrameworkElement root = win.Content as FrameworkElement;
            if (root == null) throw new InvalidOperationException("主窗没有内容根");
            RenderAndSave(root, dir, fileName);
        }

        /// <summary>离屏渲染弹窗内容区（ChromeDialogWindow 的模板根在离屏 RenderTargetBitmap 下不出图，标题栏另用真机截图目检）。</summary>
        private static void ShotWindow(Window win, string dir, string fileName)
        {
            CancelThemeReveal();
            win.UpdateLayout();
            FrameworkElement root = win.Content as FrameworkElement;
            if (root == null) throw new InvalidOperationException("窗口没有可渲染的内容根");
            RenderAndSave(root, dir, fileName);
        }

        private static void RenderAndSave(FrameworkElement root, string dir, string fileName)
        {
            int w = (int)Math.Round(root.ActualWidth);
            int h = (int)Math.Round(root.ActualHeight);
            if (w <= 0 || h <= 0)
                throw new InvalidOperationException("界面尚未完成布局：" + w + "x" + h);

            DpiScale dpi = VisualTreeHelper.GetDpi(root);

            RenderTargetBitmap rtb = new RenderTargetBitmap(
                (int)Math.Round(w * dpi.DpiScaleX),
                (int)Math.Round(h * dpi.DpiScaleY),
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            rtb.Render(root);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));

            string path = Path.Combine(dir, fileName);
            using (FileStream fs = File.Create(path))
                encoder.Save(fs);

            Console.WriteLine("shot " + fileName + " " + w + "x" + h);
        }

        private static bool ContainsIgnoreCase(System.Collections.Generic.IReadOnlyList<string> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// 取消当前正在播放的主题揭示过渡（库内公开 API）。
        /// 离屏截图只关心最终静态画面，不需要过渡动画。
        /// </summary>
        private static void CancelThemeReveal()
        {
            try { KxThemeRevealTransition.CancelCurrent(); }
            catch { }
        }

        /// <summary>从 exe 所在目录向上找 RFIDPostPro.sln（不依赖调用者的当前目录）。</summary>
        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "RFIDPostPro.sln"))) return dir;
                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent == null ? null : parent.FullName;
            }
            throw new DirectoryNotFoundException("找不到 RFIDPostPro.sln，UiShot.exe 必须放在仓库目录内运行");
        }
    }
}
