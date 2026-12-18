using System;
using System.Windows;
using System.Windows.Media;
using RFIDPostPro.App.Services.Localization;

namespace RFIDPostPro.App.Services
{
    /// <summary>
    /// 界面方向与语言切换的接线（RTL 镜像 + 全局刷新）。
    ///
    /// <para>
    /// 【为什么要单独一个类】<br/>
    /// 维吾尔文要求整界面镜像（导航、卡片、表格列序全部翻转），而本项目有 1 个主窗
    /// + 15 个弹窗，逐个写 <c>FlowDirection</c> 绑定必然漏。这里统一挂一次：
    /// ① 已打开的窗口：遍历 <c>Application.Windows</c> 逐个改；
    /// ② 之后新开的窗口：订阅 <c>Window.Loaded</c> 兜底设置（弹窗都是新建的）。
    /// </para>
    ///
    /// <para>
    /// 【为什么不用 Application.Resources 里的 Style 统一设 FlowDirection】<br/>
    /// <c>Window</c> 的隐式样式在 WPF 里不生效（Window 不是 Control，不走隐式样式查找），
    /// 只能代码设置或逐个 XAML 写绑定。代码统一设置最可靠。
    /// </para>
    /// </summary>
    public static class UiDirection
    {
        private static bool _wired;

        /// <summary>
        /// 按当前语言应用界面方向，并接管之后新开窗口的方向设置。
        /// <para>App.OnStartup 里调一次（主题应用之后、主窗构造之前）。</para>
        /// </summary>
        public static void Initialize()
        {
            if (!_wired)
            {
                _wired = true;

                // 之后新开的弹窗：Loaded 时按当前语言设方向
                // （弹窗构造时 InitializeComponent 已完成，Loaded 早于首次渲染，不会闪）
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(OnWindowLoaded));
            }

            ApplyToOpenWindows();
        }

        /// <summary>语言切换后调用：把所有已打开窗口重设方向。</summary>
        public static void ApplyToOpenWindows()
        {
            Application app = Application.Current;
            if (app == null) return;

            FlowDirection direction = Loc.FlowDirection;

            for (int i = 0; i < app.Windows.Count; i++)
            {
                Window window = app.Windows[i];
                if (window == null) continue;

                try { window.FlowDirection = direction; }
                catch { }
            }
        }

        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            Window window = sender as Window;
            if (window == null) return;

            try { window.FlowDirection = Loc.FlowDirection; }
            catch { }
        }
    }
}
