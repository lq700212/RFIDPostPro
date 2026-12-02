using System.Windows;
using System.Windows.Controls;

namespace RFIDPostPro.App.Controls
{
    /// <summary>
    /// 复刻 CSS flex 的 <c>justify-content: space-between</c>：首元素贴左、末元素贴右、中间等距均分。
    ///
    /// <para>
    /// 【为什么需要这个 Panel】
    /// 产线轨道在设计稿里是 <c>display:flex; justify-content:space-between</c>，
    /// 首尾节点直接骑在输送带两端（见 Docs/ui_design_mockups.html 的 .track / .tnode）。
    /// WPF 的 UniformGrid 会把每个节点均分到固定格子，首节点圆心离轨道端点还差半个格子
    /// ——1200px 宽下实测偏 55px，肉眼一看就不是设计稿那个"两端压边"的样子。
    /// </para>
    /// <para>
    /// 【对齐规则】首元素 ContentPresenter 设 Left、末元素设 Right、其余 Center。
    /// 这与设计稿 <c>.tnode:first-child{align-items:flex-start}</c> /
    /// <c>:last-child{align-items:flex-end}</c> 一致；DataTemplate 内部只要把
    /// HorizontalAlignment 绑到 ContentPresenter 就能跟着对齐。
    /// </para>
    /// <para>
    /// 【怎么写】当作 ItemsControl.ItemsPanel 用即可。所有槽位统一取子元素最大宽度，
    /// 保证 9 个节点视觉宽度一致（宽度各不相同时 space-between 的间距会看起来忽宽忽窄）。
    /// </para>
    /// </summary>
    public class SpaceBetweenPanel : Panel
    {
        /// <summary>
        /// 量算：每个子元素按无限宽度量一次，取最大宽高作为统一槽位尺寸。
        /// <para>
        /// 为什么给无限宽度：节点里有"X1351"这类不定长载体胶囊，宽度由内容决定；
        /// 若按父宽均分量算，节点会被压成等宽，文字反而被裁。
        /// </para>
        /// </summary>
        protected override Size MeasureOverride(Size availableSize)
        {
            double maxWidth = 0;
            double maxHeight = 0;
            UIElementCollection children = InternalChildren;

            for (int i = 0; i < children.Count; i++)
            {
                children[i].Measure(new Size(double.PositiveInfinity, availableSize.Height));
                Size desired = children[i].DesiredSize;
                if (desired.Width > maxWidth) maxWidth = desired.Width;
                if (desired.Height > maxHeight) maxHeight = desired.Height;
            }

            // 父容器给了确定宽度就照单全收（轨道要占满整行），否则按内容撑开。
            double width = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width)
                ? maxWidth * children.Count
                : availableSize.Width;

            return new Size(width, maxHeight);
        }

        /// <summary>
        /// 排布：首格从 0 开始，末格右边缘正好落在 finalSize.Width，中间按剩余空间均分间距。
        /// </summary>
        protected override Size ArrangeOverride(Size finalSize)
        {
            UIElementCollection children = InternalChildren;
            int count = children.Count;
            if (count == 0) return finalSize;

            double slotWidth = 0;
            for (int i = 0; i < count; i++)
            {
                if (children[i].DesiredSize.Width > slotWidth) slotWidth = children[i].DesiredSize.Width;
            }

            double gap = count > 1 ? (finalSize.Width - slotWidth * count) / (count - 1) : 0;

            // 窗口窄到放不下时退化成等分铺满：宁可节点挤一点，也不能出现负间距把节点叠在一起。
            if (gap < 0)
            {
                slotWidth = finalSize.Width / count;
                gap = 0;
            }

            double x = 0;
            for (int i = 0; i < count; i++)
            {
                // 只在值变化时写：Arrange 里改子元素布局属性会排队一次重新排布，
                // 无脑重复赋值会让轨道在窗口拖动时来回抖。
                if (children[i] is FrameworkElement element)
                {
                    HorizontalAlignment align = i == 0
                        ? HorizontalAlignment.Left
                        : (i == count - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center);

                    if (element.HorizontalAlignment != align) element.HorizontalAlignment = align;
                }

                children[i].Arrange(new Rect(x, 0, slotWidth, finalSize.Height));
                x += slotWidth + gap;
            }

            return finalSize;
        }
    }
}
