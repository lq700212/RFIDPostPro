using System;
using System.Windows;
using System.Windows.Markup;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.Services.Localization
{
    /// <summary>
    /// XAML 文案标记扩展：<c>Text="{loc:Loc '运行总览'}"</c>。
    ///
    /// <para>
    /// 【它做了什么】把「中文原文」转成 <see cref="DynamicResourceExtension"/>，
    /// 键就是中文原文本身。于是 WPF 会像查主题色一样去 Application.Resources 里查这个键，
    /// 语言包字典（键=中文原文、值=译文）一换，全树自动重新取值——即时生效、不用重启。
    /// </para>
    ///
    /// <para>
    /// 【为什么不用 StaticResource】<br/>
    /// StaticResource 在 XAML 解析时就把值固化进控件，之后换语言完全不生效。
    /// 这与本项目「主题键必须 DynamicResource」是同一条铁律（见 AGENTS.md 铁律 3）。
    /// </para>
    ///
    /// <para>
    /// 【为什么键是中文原文而不是 key001】<br/>
    /// 见 <see cref="Loc"/> 的类注释：中文原文本身就是最准确的语义描述，
    /// 翻译人员能直接看懂，新增文案忘翻时自动回落中文，不会出现空白。
    /// </para>
    ///
    /// <para>
    /// 【注意：不要用在 DataTrigger 的 Value 上】<br/>
    /// <c>&lt;DataTrigger Value="中文"&gt;</c> 里的值是<b>比较条件</b>，不是显示文本，
    /// 翻译它会导致比较永远不成立。这类地方要比较 VM 给的语义枚举（如 Tone="Ok"）。
    /// </para>
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class LocExtension : MarkupExtension
    {
        /// <summary>中文原文（同时是资源键）。</summary>
        public string Key { get; set; }

        public LocExtension() { }

        public LocExtension(string key)
        {
            Key = key;
        }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            // 空键直接给空串，避免界面出现字面量 "{loc:Loc}"
            if (string.IsNullOrEmpty(Key)) return string.Empty;

            // 转成 DynamicResource：资源字典一换，绑定自动重算（这就是"即时生效"的全部原理）
            DynamicResourceExtension resource = new DynamicResourceExtension(Key);

            try
            {
                return resource.ProvideValue(serviceProvider);
            }
            catch
            {
                // 极少数目标属性不支持 DynamicResource（如非依赖属性）时，
                // 退化成"当前语言的一次性取值"——至少不会崩，也不会显示标记语法本身
                return Loc.T(Key);
            }
        }
    }
}
