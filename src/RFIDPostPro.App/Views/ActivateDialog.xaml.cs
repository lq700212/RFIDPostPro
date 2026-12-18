using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>软件激活弹窗（骨架见 XAML 头注释）。</summary>
    public partial class ActivateDialog : ChromeDialogWindow
    {
        public ActivateDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ActivateViewModel oldVm = e.OldValue as ActivateViewModel;
            if (oldVm != null)
            {
                oldVm.CloseRequested -= OnVmCloseRequested;
                oldVm.SelectDeviceCodeRequested -= OnVmSelectDeviceCodeRequested;
            }

            ActivateViewModel newVm = e.NewValue as ActivateViewModel;
            if (newVm != null)
            {
                newVm.CloseRequested += OnVmCloseRequested;
                newVm.SelectDeviceCodeRequested += OnVmSelectDeviceCodeRequested;
            }
        }

        /// <summary>剪贴板被占用复制失败时，把设备码全选好，用户按 Ctrl+C 即可带走。</summary>
        private void OnVmSelectDeviceCodeRequested(object sender, EventArgs e)
        {
            if (DeviceCodeBox == null) return;
            DeviceCodeBox.Focus();
            DeviceCodeBox.SelectAll();
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            ActivateViewModel vm = sender as ActivateViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
