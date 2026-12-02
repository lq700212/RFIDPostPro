using System.Windows;
using System.Windows.Controls;

namespace RFIDPostPro.App.Controls
{
    /// <summary>
    /// 通用状态胶囊（视觉模板见 ChipPresenter.xaml）。
    ///
    /// <para>
    /// 【为什么做成 UserControl 而不是 Style】胶囊的内容是"圆点 + 文字"两段，
    /// 纯 Style + ControlTemplate 只能套在某个控件上（Button/ContentControl），
    /// 用起来要记 TargetType 与模板内部绑定名；UserControl 暴露依赖属性后，
    /// XAML 里一行 <c>&lt;ctrl:ChipPresenter Text="在线" Tone="Ok" /&gt;</c> 即可，
    /// 圆点显隐、语义色、尺寸都有人管，新页面不会再手抄 Border+Ellipse+TextBlock。
    /// </para>
    ///
    /// <para>
    /// 【Tone 为什么用 string 而不是枚举】语义色最终映射到主题键，而调用方
    /// 常见的数据源（如日志行、设备状态）本来就是字符串 Tag；用 string 可以直接
    /// <c>Tone="{Binding StatusTag}"</c>，不必在每个 VM 里再加一层枚举转换。
    /// 取值仅四档：Info（默认）/ Ok / Warn / Ng / Plain。
    /// </para>
    /// </summary>
    public partial class ChipPresenter : UserControl
    {
        public ChipPresenter()
        {
            InitializeComponent();
        }

        /// <summary>胶囊内文字（单行，超出省略号）。</summary>
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(nameof(Text), typeof(string), typeof(ChipPresenter),
                new PropertyMetadata(string.Empty));

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        /// <summary>语义色：Info（默认，品牌紫）/ Ok / Warn / Ng / Plain（中性灰）。</summary>
        public static readonly DependencyProperty ToneProperty =
            DependencyProperty.Register(nameof(Tone), typeof(string), typeof(ChipPresenter),
                new PropertyMetadata("Info"));

        public string Tone
        {
            get { return (string)GetValue(ToneProperty); }
            set { SetValue(ToneProperty, value); }
        }

        /// <summary>是否显示左侧状态圆点（默认显示；纯文字标签设 False）。</summary>
        public static readonly DependencyProperty ShowDotProperty =
            DependencyProperty.Register(nameof(ShowDot), typeof(bool), typeof(ChipPresenter),
                new PropertyMetadata(true));

        public bool ShowDot
        {
            get { return (bool)GetValue(ShowDotProperty); }
            set { SetValue(ShowDotProperty, value); }
        }

        /// <summary>是否画 1px 语义色描边（默认不画；授权状态等强提示用）。</summary>
        public static readonly DependencyProperty ShowBorderProperty =
            DependencyProperty.Register(nameof(ShowBorder), typeof(bool), typeof(ChipPresenter),
                new PropertyMetadata(false));

        public bool ShowBorder
        {
            get { return (bool)GetValue(ShowBorderProperty); }
            set { SetValue(ShowBorderProperty, value); }
        }

        /// <summary>
        /// 是否画底色（默认画；设 False 只留 1px 描边 + 文字）。
        /// 用于设置菜单里"页面 / 弹窗"这类轻量标签——它们不该有实底色块。
        /// </summary>
        public static readonly DependencyProperty ShowBackgroundProperty =
            DependencyProperty.Register(nameof(ShowBackground), typeof(bool), typeof(ChipPresenter),
                new PropertyMetadata(true));

        public bool ShowBackground
        {
            get { return (bool)GetValue(ShowBackgroundProperty); }
            set { SetValue(ShowBackgroundProperty, value); }
        }

        /// <summary>文字字重（默认 SemiBold；菜单里的轻量标签可设 Normal）。</summary>
        public static readonly DependencyProperty ChipFontWeightProperty =
            DependencyProperty.Register(nameof(ChipFontWeight), typeof(FontWeight), typeof(ChipPresenter),
                new PropertyMetadata(FontWeights.SemiBold));

        public FontWeight ChipFontWeight
        {
            get { return (FontWeight)GetValue(ChipFontWeightProperty); }
            set { SetValue(ChipFontWeightProperty, value); }
        }

        /// <summary>胶囊高度（默认 24，与设计稿小胶囊一致）。</summary>
        public static readonly DependencyProperty ChipHeightProperty =
            DependencyProperty.Register(nameof(ChipHeight), typeof(double), typeof(ChipPresenter),
                new PropertyMetadata(24d));

        public double ChipHeight
        {
            get { return (double)GetValue(ChipHeightProperty); }
            set { SetValue(ChipHeightProperty, value); }
        }

        /// <summary>胶囊内边距（默认 9,0；高度撑开后由 KxCapsuleBorder 自身居中）。</summary>
        public static readonly DependencyProperty ChipPaddingProperty =
            DependencyProperty.Register(nameof(ChipPadding), typeof(Thickness), typeof(ChipPresenter),
                new PropertyMetadata(new Thickness(9, 0, 9, 0)));

        public Thickness ChipPadding
        {
            get { return (Thickness)GetValue(ChipPaddingProperty); }
            set { SetValue(ChipPaddingProperty, value); }
        }

        /// <summary>文字字号（默认 12，与设计稿小胶囊一致）。</summary>
        public static readonly DependencyProperty ChipFontSizeProperty =
            DependencyProperty.Register(nameof(ChipFontSize), typeof(double), typeof(ChipPresenter),
                new PropertyMetadata(12d));

        public double ChipFontSize
        {
            get { return (double)GetValue(ChipFontSizeProperty); }
            set { SetValue(ChipFontSizeProperty, value); }
        }

        /// <summary>状态圆点直径（默认 6）。</summary>
        public static readonly DependencyProperty DotSizeProperty =
            DependencyProperty.Register(nameof(DotSize), typeof(double), typeof(ChipPresenter),
                new PropertyMetadata(6d));

        public double DotSize
        {
            get { return (double)GetValue(DotSizeProperty); }
            set { SetValue(DotSizeProperty, value); }
        }
    }
}
