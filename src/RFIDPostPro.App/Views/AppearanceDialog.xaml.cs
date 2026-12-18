using System.Windows;
using Kaleidoscope.UI.Views;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 界面与语言设置弹窗（显示语言 + 主题）。
    ///
    /// <para>
    /// 【为什么没有"保存"按钮】语言与主题都是即时生效项：
    /// 点选立刻换界面，值直接写回配置对象，退出时随 SaveConfigOnly 落盘。
    /// 加一个"保存"反而让人以为"不点不生效"，与主题开关的口径也不一致。
    /// </para>
    /// </summary>
    public partial class AppearanceDialog : ChromeDialogWindow
    {
        public AppearanceDialog()
        {
            InitializeComponent();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }
    }
}
