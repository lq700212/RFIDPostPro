using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 批量建线弹窗（参数全部在 VM 里校验，View 只负责开关窗）。
    /// </summary>
    public partial class BatchBuildDialog : ChromeDialogWindow
    {
        public BatchBuildDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            BatchBuildViewModel oldVm = e.OldValue as BatchBuildViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            BatchBuildViewModel newVm = e.NewValue as BatchBuildViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            BatchBuildViewModel vm = sender as BatchBuildViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
