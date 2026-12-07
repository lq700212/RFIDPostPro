using System.Windows.Controls;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 通用配置页（仅最高权限账号可进）。
    /// <para>
    /// 全部交互都在 VM 里，后台代码只负责"进页面时从宿主配置重读一次"：
    /// 这个页面会长期挂着（切走再切回不重建），别的页面改过配置后回来要看到最新的值。
    /// </para>
    /// </summary>
    public partial class ProtocolView : UserControl
    {
        public ProtocolView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
        {
            ViewModels.ProtocolViewModel vm = DataContext as ViewModels.ProtocolViewModel;
            if (vm != null) vm.Refresh();
        }
    }
}
