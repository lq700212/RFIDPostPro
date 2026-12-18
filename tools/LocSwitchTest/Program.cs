using System;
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

namespace LocSwitchTest
{
    /// <summary>
    /// 语言切换「即时生效」验证工具。
    ///
    /// <para>
    /// 【为什么必须单独验证】<br/>
    /// "切换后立即生效、不用重启"是本项目的硬需求。静态截图只能证明"某种语言渲染正确"，
    /// 证明不了"同一个窗口对象在切语言后自己变了"。这个工具：
    /// ① 打开主窗（简体中文）→ 截图；
    /// ② 在<b>同一个窗口对象</b>上调 Loc.SetLanguage("en-US") → 再截图；
    /// ③ 再切到 ug-CN（RTL）→ 再截图，并检查 FlowDirection 是否真的变成 RightToLeft。
    /// 三张图能直接看出：文案变了、布局方向变了、窗口没重建。
    /// </para>
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string root = FindRepoRoot();
            string outDir = args != null && args.Length > 0
                ? args[0]
                : Path.Combine(root, "docs", "images", "i18n");
            Directory.CreateDirectory(outDir);

            int failures = 0;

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

                // ① 简体中文起步
                Loc.Initialize("zh-CN");
                UiDirection.Initialize();

                MainViewModel vm = new MainViewModel(host);
                MainWindow window = new MainWindow
                {
                    DataContext = vm,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Left = -20000,
                    Top = -20000
                };
                window.Show();
                Pump(window);

                Shot(window, outDir, "switch_1_zh-CN.png");
                Console.WriteLine("STEP1 zh-CN  FlowDirection=" + window.FlowDirection);

                // ② 同一个窗口对象切英文（关键：不重建窗口）
                if (!Loc.SetLanguage("en-US"))
                {
                    Console.WriteLine("FAIL: 切 en-US 失败");
                    failures++;
                }
                UiDirection.ApplyToOpenWindows();
                vm.OnLanguageChanged();
                Pump(window);

                Shot(window, outDir, "switch_2_en-US.png");
                Console.WriteLine("STEP2 en-US  FlowDirection=" + window.FlowDirection
                                  + "  IsRtl=" + Loc.IsRtl);

                if (Loc.CurrentLanguage != "en-US") { Console.WriteLine("FAIL: 当前语言不是 en-US"); failures++; }
                if (Loc.IsRtl) { Console.WriteLine("FAIL: en-US 不应是 RTL"); failures++; }

                // ③ 同一个窗口对象切维吾尔文（RTL 镜像）
                if (!Loc.SetLanguage("ug-CN"))
                {
                    Console.WriteLine("FAIL: 切 ug-CN 失败");
                    failures++;
                }
                UiDirection.ApplyToOpenWindows();
                vm.OnLanguageChanged();
                Pump(window);

                Shot(window, outDir, "switch_3_ug-CN.png");
                Console.WriteLine("STEP3 ug-CN  FlowDirection=" + window.FlowDirection
                                  + "  IsRtl=" + Loc.IsRtl);

                if (Loc.CurrentLanguage != "ug-CN") { Console.WriteLine("FAIL: 当前语言不是 ug-CN"); failures++; }
                if (!Loc.IsRtl) { Console.WriteLine("FAIL: ug-CN 必须是 RTL"); failures++; }
                if (window.FlowDirection != FlowDirection.RightToLeft)
                {
                    Console.WriteLine("FAIL: 窗口 FlowDirection 未变成 RightToLeft");
                    failures++;
                }

                // ④ 切回简体中文，确认能回去且方向恢复
                Loc.SetLanguage("zh-CN");
                UiDirection.ApplyToOpenWindows();
                vm.OnLanguageChanged();
                Pump(window);

                Shot(window, outDir, "switch_4_back_zh-CN.png");
                Console.WriteLine("STEP4 zh-CN  FlowDirection=" + window.FlowDirection);

                if (window.FlowDirection != FlowDirection.LeftToRight)
                {
                    Console.WriteLine("FAIL: 切回中文后 FlowDirection 未恢复 LeftToRight");
                    failures++;
                }

                window.Close();
                host.Dispose();

                Console.WriteLine(failures == 0 ? "ALL PASS" : ("FAILURES: " + failures));
                return failures == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("EXCEPTION: " + ex);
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
            // 【为什么要多轮】语言切换后 WPF 的 DynamicResource 重新解析是分多批完成的：
            // 第 1 轮只更新直接绑定的元素，嵌套模板（DataTemplate / ControlTemplate 里的
            // 内容）要到后续布局轮次才重建。轮次太少会截到"一半中文一半译文"的中间态。
            for (int i = 0; i < rounds; i++)
            {
                win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle);
                win.UpdateLayout();
                win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Loaded);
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
