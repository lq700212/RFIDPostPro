using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kaleidoscope.UI.Converters;
using RFIDPostPro.App.Converters;
using RFIDPostPro.App.Services;
using RFIDPostPro.App.Services.Localization;
using RFIDPostPro.App.ViewModels;
using RFIDPostPro.App.Views;
using RFIDPostPro.Business;

namespace LocShot
{
    /// <summary>
    /// 多语言界面离屏渲染工具（验证 8 种语言的排版、字体、RTL 镜像）。
    ///
    /// <para>
    /// 【为什么单独一个工具】README 截图工具 UiShot 只渲染简体中文；
    /// 国际化改造必须逐个语言目检"字有没有变方框、RTL 有没有翻对、长词有没有被裁"，
    /// 人工开程序逐个切太慢且不可重复。这里离屏渲染成 PNG，便于逐张核对。
    /// </para>
    ///
    /// <para>
    /// 【不启动 App.xaml.cs】与 UiShot 同口径：手动装配资源字典（绝对 pack URI），
    /// 不用 Application.Run，避免真的去连 6 台设备。
    /// </para>
    /// </summary>
    internal static class Program
    {
        private const int Width = 1440;
        private const int Height = 900;

        [STAThread]
        private static int Main(string[] args)
        {
            string root = FindRepoRoot();
            string outDir = args != null && args.Length > 0
                ? args[0]
                : Path.Combine(root, "docs", "images", "i18n");
            // 可选：args[1] 窗口宽、args[2] 窗口高（窄屏目检用，1440 是最初设计基准）
            double shotWidth = Width, shotHeight = Height;
            if (args != null && args.Length > 1) double.TryParse(args[1], out shotWidth);
            if (args != null && args.Length > 2) double.TryParse(args[2], out shotHeight);
            if (shotWidth <= 0) shotWidth = Width;
            if (shotHeight <= 0) shotHeight = Height;
            bool allPages = args != null && args.Length > 3 && args[3] == "allpages";
            Directory.CreateDirectory(outDir);

            try
            {
                Directory.SetCurrentDirectory(Path.Combine(root, "00_ExeBuild"));

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                app.Resources.MergedDictionaries.Add(LoadDict("Themes/ThemeLight.xaml"));
                app.Resources.MergedDictionaries.Add(LoadDict("Themes/Controls.xaml"));
                app.Resources.MergedDictionaries.Add(LoadDict("Themes/DialogShellLight.xaml"));

                app.Resources["BoolToVis"] = new TrueToVisibilityConverter();
                app.Resources["InverseBool"] = new InverseBoolConverter();
                app.Resources["InverseBoolToVis"] = new InverseBoolToVisibilityConverter();
                app.Resources["FilterValue"] = new FilterValueConverter();
                app.Resources["StringToVis"] = new StringToVisibilityConverter();
                app.Resources["ConnToBrush"] = new ConnectionToBrushConverter();
                app.Resources["ConnToDimBrush"] = new ConnectionToDimBrushConverter();
                app.Resources["OnlineToBrush"] = new OnlineCountToBrushConverter();
                app.Resources["ResultToBrush"] = new ResultToBrushConverter();
                app.Resources["CountToVis"] = new CountToVisibilityConverter();
                app.Resources["Thousand"] = new ThousandSeparatorConverter();
                app.Resources["RatioToPercent"] = new RatioToPercentConverter();

                AppHost host = new AppHost();
                host.Initialize(Path.Combine(root, "00_ExeBuild", "appsettings.json"));
                ThemeService.Apply(false);

                // 逐个语言渲染：主窗 + 「界面与语言」弹窗
                for (int i = 0; i < LanguageCatalog.All.Count; i++)
                {
                    LanguageOption option = LanguageCatalog.All[i];

                    if (!Loc.SetLanguage(option.Code))
                    {
                        Console.WriteLine("SKIP (语言包不可用): " + option.Code);
                        continue;
                    }

                    UiDirection.ApplyToOpenWindows();

                    MainViewModel vm = new MainViewModel(host);
                    MainWindow window = new MainWindow
                    {
                        DataContext = vm,
                        Width = shotWidth,
                        Height = shotHeight,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                        Left = -20000,
                        Top = -20000
                    };
                    window.Show();
                    Pump(window);
                    Shot(window, outDir, "main_" + option.Code + ".png");

                    // 可选分页目检：以 dev 登录后逐页渲染（长语言最容易在这里暴露重叠/裁切）
                    if (allPages)
                    {
                        var verify = host.Accounts == null ? null : host.Accounts.Verify("dev", "dev123");
                        if (verify != null)
                        {
                            var setUser = typeof(MainViewModel).GetMethod("SetCurrentUser",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            if (setUser != null) setUser.Invoke(vm, new object[] { verify });
                        }
                        vm.IsDevicesPageSelected = true; Pump(window);
                        Shot(window, outDir, "page_devices_" + option.Code + ".png");
                        vm.IsStationsPageSelected = true; Pump(window);
                        Shot(window, outDir, "page_stations_" + option.Code + ".png");
                        vm.IsRecordsPageSelected = true; Pump(window);
                        Shot(window, outDir, "page_records_" + option.Code + ".png");
                        vm.IsDiagnosticsPageSelected = true; Pump(window);
                        Shot(window, outDir, "page_diagnostics_" + option.Code + ".png");
                        vm.IsProtocolPageSelected = true; Pump(window);
                        Shot(window, outDir, "page_protocol_" + option.Code + ".png");
                    }
                    window.Close();

                    // 弹窗：语言选择器本身也要看（下拉里的语言自称要能显示）
                    SettingsViewModel settingsVm = new SettingsViewModel(host, new MainViewModel(host));
                    AppearanceDialog dialog = new AppearanceDialog
                    {
                        DataContext = settingsVm,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                        Left = -20000,
                        Top = -20000
                    };
                    dialog.FlowDirection = Loc.FlowDirection;
                    dialog.Show();
                    Pump(dialog);
                    Shot(dialog, outDir, "appearance_" + option.Code + ".png");
                    dialog.Close();

                    Console.WriteLine("OK " + option.Code);
                }

                host.Dispose();
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: " + ex);
                try
                {
                    File.WriteAllText(Path.Combine(outDir, "locshot_error.txt"), ex.ToString());
                }
                catch { }
                return 1;
            }
        }

        private static ResourceDictionary LoadDict(string relativePath)
        {
            return new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/RFIDPostPro;component/" + relativePath,
                    UriKind.Absolute)
            };
        }

        private static void Pump(Window win, int rounds = 8)
        {
            for (int i = 0; i < rounds; i++)
            {
                win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle);
                win.UpdateLayout();
            }
        }

        private static void Shot(Window win, string dir, string fileName)
        {
            win.UpdateLayout();

            int w = (int)Math.Ceiling(win.ActualWidth);
            int h = (int)Math.Ceiling(win.ActualHeight);
            if (w <= 0) w = (int)win.Width;
            if (h <= 0) h = (int)win.Height;

            RenderTargetBitmap bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(win);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));

            using (FileStream fs = new FileStream(Path.Combine(dir, fileName), FileMode.Create))
                encoder.Save(fs);
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (Directory.Exists(Path.Combine(dir, "src")) &&
                    Directory.Exists(Path.Combine(dir, "00_ExeBuild")))
                    return dir;
                DirectoryInfo parent = Directory.GetParent(dir);
                dir = parent == null ? null : parent.FullName;
            }
            return Directory.GetCurrentDirectory();
        }
    }
}
