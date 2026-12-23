using System.Windows.Controls;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 天线感应灯墙页面（逻辑全在 <see cref="ViewModels.AntennaSenseViewModel"/>，
    /// 这里只负责把 XAML 装起来；灯格刷新由 VM 的 200ms 定时器驱动，纯绑定更新）。
    /// </summary>
    public partial class AntennaSenseView : UserControl
    {
        public AntennaSenseView()
        {
            InitializeComponent();
        }
    }
}
