using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>导出数据弹窗（骨架见 XAML 头注释）。</summary>
    public partial class ExportDialog : ChromeDialogWindow
    {
        public ExportDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ExportDialogViewModel oldVm = e.OldValue as ExportDialogViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            ExportDialogViewModel newVm = e.NewValue as ExportDialogViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            ExportDialogViewModel vm = sender as ExportDialogViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
