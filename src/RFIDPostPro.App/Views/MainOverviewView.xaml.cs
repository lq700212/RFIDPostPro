using System.Windows.Controls;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 运行总览页（纯 View，业务逻辑全在 <see cref="ViewModels.MainOverviewViewModel"/>）。
    /// <para>
    /// v2 设计稿取消了产线轨道的循环流光（车间反馈"动效干扰读数据"），
    /// 本页不再需要 code-behind 动画，保留空类只为 InitializeComponent。
    /// </para>
    /// </summary>
    public partial class MainOverviewView : UserControl
    {
        public MainOverviewView()
        {
            InitializeComponent();
        }
    }
}
