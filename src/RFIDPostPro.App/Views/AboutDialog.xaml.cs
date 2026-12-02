using System.Windows;
using Kaleidoscope.UI.Views;

namespace RFIDPostPro.App.Views
{
    /// <summary>关于软件弹窗（设计稿 dlg-about）：只读信息，关闭即退出。</summary>
    public partial class AboutDialog : ChromeDialogWindow
    {
        public AboutDialog()
        {
            InitializeComponent();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
