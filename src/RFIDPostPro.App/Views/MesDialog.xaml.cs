using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>MES 服务器设置弹窗（设计稿 dlg-mes）。保存走 SettingsViewModel.SaveAll。</summary>
    public partial class MesDialog : ChromeDialogWindow
    {
        public MesDialog()
        {
            InitializeComponent();
        }

        private SettingsViewModel Vm { get { return DataContext as SettingsViewModel; } }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            SettingsViewModel vm = Vm;
            if (vm != null && !vm.SaveAll()) return;

            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
