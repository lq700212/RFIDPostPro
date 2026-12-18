using System;
using System.Windows;
using Kaleidoscope.UI.Views;

namespace RFIDPostPro.App.Views
{
    /// <summary>MES 自测弹窗（参数、执行与报告都在 MesSelfTestViewModel / MesSelfTest 里）。</summary>
    public partial class MesSelfTestDialog : ChromeDialogWindow
    {
        public MesSelfTestDialog()
        {
            InitializeComponent();

            // 现场工控机常见 1024x768 / 1366x768：窗口高度不能超过工作区，
            // 否则底栏「关闭 / 开始自测」会被任务栏或屏幕下沿挡住。
            // 设计上限仍是 XAML 里的 MaxHeight（1080p 上取到它）；小屏向下收，内容区自动出滚动条。
            double limit = SystemParameters.WorkArea.Height - 24;
            if (limit > 0 && MaxHeight > limit)
                MaxHeight = Math.Max(MinHeight, limit);
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
