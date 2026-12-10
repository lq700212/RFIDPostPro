using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 读取明细弹窗（骨架与设计取舍见 XAML 头注释）。
    ///
    /// <para>
    /// 【关闭路径】VM 不持有 Window，点「关闭」时抛 <see cref="ReadDetailDialogViewModel.CloseRequested"/>，
    /// 这里订阅并 Close——与设备详情弹窗同一模式，保证 MVVM 分层不被打破。
    /// </para>
    ///
    /// <para>
    /// 【为什么用 DataContextChanged 订阅】弹窗由 DialogService 先 new、再赋 DataContext，
    /// 构造时还拿不到 VM；DataContextChanged 时会同时退订旧 VM、订阅新 VM，
    /// 避免重复打开时残留事件引用。
    /// </para>
    /// </summary>
    public partial class ReadDetailDialog : ChromeDialogWindow
    {
        public ReadDetailDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ReadDetailDialogViewModel oldVm = e.OldValue as ReadDetailDialogViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            ReadDetailDialogViewModel newVm = e.NewValue as ReadDetailDialogViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
