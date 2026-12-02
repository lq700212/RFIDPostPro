using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>设备详情弹窗（骨架见 XAML 头注释）。</summary>
    public partial class DeviceDetailDialog : ChromeDialogWindow
    {
        public DeviceDetailDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DeviceDetailViewModel oldVm = e.OldValue as DeviceDetailViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            DeviceDetailViewModel newVm = e.NewValue as DeviceDetailViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            DeviceDetailViewModel vm = sender as DeviceDetailViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
