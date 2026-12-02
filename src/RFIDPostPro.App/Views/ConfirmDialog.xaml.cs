using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 危险操作确认弹窗（骨架见 XAML 头注释）。
    ///
    /// <para>
    /// 【code-behind 为什么有代码】<br/>
    /// 这是 MVVM 允许的 glue：VM 不能直接 <c>Close()</c>（那会依赖 Window），
    /// 所以 VM 抛 <c>CloseRequested</c> 事件，View 在这里订阅并关窗 +
    /// 设置 <c>DialogResult</c>。这类"窗口生命周期"代码天然属于 View 层。
    /// </para>
    /// </summary>
    public partial class ConfirmDialog : ChromeDialogWindow
    {
        public ConfirmDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ConfirmDialogViewModel oldVm = e.OldValue as ConfirmDialogViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            ConfirmDialogViewModel newVm = e.NewValue as ConfirmDialogViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            ConfirmDialogViewModel vm = sender as ConfirmDialogViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
