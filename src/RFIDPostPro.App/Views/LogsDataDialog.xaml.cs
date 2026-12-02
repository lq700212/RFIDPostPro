using System.Windows;
using Kaleidoscope.UI.Views;
using RFIDPostPro.App.ViewModels;

namespace RFIDPostPro.App.Views
{
    /// <summary>日志与数据设置弹窗（设计稿 dlg-logsdata）。</summary>
    public partial class LogsDataDialog : ChromeDialogWindow
    {
        public LogsDataDialog()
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
