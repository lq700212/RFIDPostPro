using System;
using System.Windows;
using System.Windows.Media;
using Kaleidoscope.UI.Views;

namespace RFIDPostPro.App.Views
{
    /// <summary>
    /// 统一消息弹窗（骨架见 XAML 头注释）。
    ///
    /// <para>
    /// 【为什么自绘而不调 MessageBox】<br/>
    /// 系统 MessageBox 是纯白原生框，在深色主题下与方案 E 完全割裂。
    /// 本窗复用 <see cref="ChromeDialogWindow"/> 基类，圆角/标题栏/主题色全跟着走。
    /// </para>
    ///
    /// <para>
    /// 【唯一按钮的关闭路径】<br/>
    /// 只有一个"确定"按钮，点击即关窗（DialogResult 恒为 true）。
    /// 不用 VM 事件回调这么重的机制——单按钮窗没有"确认/取消"之分。
    /// </para>
    /// </summary>
    public partial class MessageDialog : ChromeDialogWindow
    {
        public MessageDialog()
        {
            InitializeComponent();
        }

        /// <summary>直接以"标题 + 正文"构造并显示（供 DialogService 调用）。</summary>
        public static void Show(string title, string message, MessageBoxImage icon, Window owner)
        {
            MessageDialog dialog = new MessageDialog();
            dialog.DataContext = new ViewModels.MessageDialogViewModel(
                title, message, icon, () => dialog.Close());

            if (owner != null) dialog.Owner = owner;

            dialog.ShowDialog();
        }
    }
}
