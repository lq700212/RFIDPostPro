using System;
using System.Windows;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 主窗（骨架见 MainWindow.xaml 头注释）。
    ///
    /// <para>
    /// 【快捷键】Ctrl+1~5 切页面、Ctrl+D 切主题。
    /// 写在 code-behind 是因为这是纯 View 层关注点（键盘路由），
    /// 放进 VM 反而要引 InputBinding 依赖。
    /// </para>
    /// </summary>
    public partial class MainWindow : Kaleidoscope.UI.Views.ChromeBorderlessWindow
    {
        public MainWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        /// <summary>
        /// 窗口关闭时结束可能仍在播放的主题揭示动画，避免静态引用留住已关闭的视觉树。
        /// </summary>
        private void OnClosed(object sender, EventArgs e)
        {
            Kaleidoscope.UI.Views.KxThemeRevealTransition.CancelCurrent();
        }

        /// <summary>
        /// 启动尺寸/位置适配（L1）。XAML 设计尺寸 1440×900 是"大屏 100% 缩放"口径：
        /// 在 1366×768（工作区 1366×728）或 1920×1080@125%（工作区 1536×824 DIP）上，
        /// 窗口比工作区高，CenterScreen 会把顶栏/窗口按钮顶到屏幕外（2026-12-23 实机目检）。
        /// 句柄已建、ShowWindow 之前按所在屏工作区一次性夹紧：只缩不放、超出才缩到工作区大小，
        /// 再把左上角夹回工作区内；大屏维持设计尺寸 1:1。
        /// 复用库内 <see cref="Kaleidoscope.UI.Views.KxScreenFit.ClampToScreen"/>，不自己写几何；
        /// 不调 FitDialog——那是给弹窗的等比缩放，会把主窗按 0.8 缩到 1152 宽，1440 宽排版会挤。
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                Kaleidoscope.UI.Views.KxScreenFit.ClampToScreen(
                    this, Kaleidoscope.UI.Views.KxScreenFit.WorkingArea(this));
            }
            catch
            {
                // 夹屏失败不阻断启动，退回系统默认位置（与库内弹窗适配同一兜底口径）。
            }
        }

        /// <summary>
        /// 顶栏窄屏适配：窗口太窄时收起品牌文字（图标保留），把宽度让给导航、状态胶囊和右侧按钮组，
        /// 避免右侧的账号/主题/设置/窗口按钮被长文案（外语通常更长）挤出窗口而被裁掉。
        /// </summary>
        private void OnTopBarSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (BrandTitle == null) return;
            BrandTitle.Visibility = e.NewSize.Width >= 1160 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 快捷键
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(1)),
                System.Windows.Input.Key.D1, System.Windows.Input.ModifierKeys.Control));
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(2)),
                System.Windows.Input.Key.D2, System.Windows.Input.ModifierKeys.Control));
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(3)),
                System.Windows.Input.Key.D3, System.Windows.Input.ModifierKeys.Control));
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(4)),
                System.Windows.Input.Key.D4, System.Windows.Input.ModifierKeys.Control));
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(5)),
                System.Windows.Input.Key.D5, System.Windows.Input.ModifierKeys.Control));
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new ViewModels.RelayCommand(() => SelectPage(0)),
                System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control));
        }

        /// <summary>按数字切页面（0 = 切主题）。</summary>
        private void SelectPage(int index)
        {
            ViewModels.MainViewModel vm = DataContext as ViewModels.MainViewModel;
            if (vm == null) return;

            switch (index)
            {
                case 1: vm.IsMainPageSelected = true; break;
                case 2: vm.IsDevicesPageSelected = true; break;
                case 3: vm.IsStationsPageSelected = true; break;
                case 4: vm.IsRecordsPageSelected = true; break;
                case 5: vm.IsDiagnosticsPageSelected = true; break;
                case 0:
                    if (vm.ToggleThemeCommand.CanExecute(null))
                        vm.ToggleThemeCommand.Execute(null);
                    break;
            }
        }

        // ================= 账号菜单（人物按钮下拉） =================

        /// <summary>
        /// 人物按钮：未登录直接开登录框；已登录展开账号菜单
        /// （修改密码 / 用户管理 / 切换账号 / 退出登录）。
        /// </summary>
        private void OnAccountClick(object sender, RoutedEventArgs e)
        {
            ViewModels.MainViewModel vm = DataContext as ViewModels.MainViewModel;
            if (vm == null) return;

            // 两个顶栏下拉互斥：开着设置菜单时点账号，先把设置菜单收掉，避免两卡片重叠。
            SettingsPopup.IsOpen = false;

            if (!vm.IsLoggedIn)
            {
                if (vm.LoginCommand.CanExecute(null)) vm.LoginCommand.Execute(null);
                return;
            }

            AccountPopup.IsOpen = !AccountPopup.IsOpen;
        }

        /// <summary>菜单项执行完命令后收起账号菜单（Popup 自己不会因为点击内容而关闭）。</summary>
        private void OnAccountMenuActionClick(object sender, RoutedEventArgs e)
        {
            AccountPopup.IsOpen = false;
        }

        // ================= 设置菜单（齿轮下拉） =================

        /// <summary>齿轮：切换设置菜单的展开状态。</summary>
        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            // 两个顶栏下拉互斥：开着账号菜单时点齿轮，先收掉账号菜单。
            AccountPopup.IsOpen = false;
            SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
        }

        /// <summary>菜单项执行完命令后收起菜单（Popup 自己不会因为点击内容而关闭）。</summary>
        private void OnSetMenuActionClick(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
        }

        // ================= 窗口控制（无边框窗自绘三钮） =================
        //
        // 【为什么放 code-behind 而不是 Command】最小化/最大化/关闭是纯 View 层的
        // 窗口行为，VM 不该知道 Window 的存在（本项目红线：VM 不 new Window）。
        // 这三个处理器只做 WindowState/Close 调用，没有任何业务状态。

        /// <summary>最小化。</summary>
        private void OnMinimizeClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        /// <summary>最大化 / 还原（同一个按钮切换）。</summary>
        private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        /// <summary>关闭（走正常关闭流程，AppHost 的释放逻辑在 Window.Closing 里）。</summary>
        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
