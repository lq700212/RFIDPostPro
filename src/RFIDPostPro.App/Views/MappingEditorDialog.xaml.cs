using System;
using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>添加工位映射弹窗（骨架见 XAML 头注释）。</summary>
    public partial class MappingEditorDialog : ChromeDialogWindow
    {
        public MappingEditorDialog()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            MappingEditorViewModel oldVm = e.OldValue as MappingEditorViewModel;
            if (oldVm != null) oldVm.CloseRequested -= OnVmCloseRequested;

            MappingEditorViewModel newVm = e.NewValue as MappingEditorViewModel;
            if (newVm != null) newVm.CloseRequested += OnVmCloseRequested;
        }

        private void OnVmCloseRequested(object sender, EventArgs e)
        {
            MappingEditorViewModel vm = sender as MappingEditorViewModel;
            DialogResult = vm != null && vm.DialogResult == true;
            Close();
        }
    }
}
