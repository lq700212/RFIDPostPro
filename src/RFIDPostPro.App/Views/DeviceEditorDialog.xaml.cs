using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 添加/编辑读写器弹窗（骨架见 XAML 头注释）。
    ///
    /// <para>
    /// 【天线方块为什么在 code-behind 里处理点击】<br/>
    /// 8 个天线方块是"纯 UI 状态位"（开/关），没有对应命令，
    /// 用 PreviewMouseLeftButtonUp 统一处理比给每个方块挂一个命令更轻。
    /// 切换后直接改 VM 的 IsOn，由 VM 通知画刷更新。
    /// </para>
    /// </summary>
    public partial class DeviceEditorDialog : ChromeDialogWindow
    {
        public DeviceEditorDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;

            // 天线方块点击（冒泡到容器统一处理）
            AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                new MouseButtonEventHandler(OnAntennaClick), true);
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DeviceEditorViewModel oldVm = e.OldValue as DeviceEditorViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            DeviceEditorViewModel newVm = e.NewValue as DeviceEditorViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            DeviceEditorViewModel vm = sender as DeviceEditorViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }

        /// <summary>
        /// 点天线方块 → 切换该口开关。
        /// 通过 DataContext 反查被点的方块属于哪个 VM。
        /// </summary>
        private void OnAntennaClick(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement el = e.OriginalSource as FrameworkElement;
            if (el == null) return;

            AntennaToggleViewModel antenna = el.DataContext as AntennaToggleViewModel;
            if (antenna == null) return;

            antenna.IsOn = !antenna.IsOn;
            e.Handled = true;
        }
    }
}
