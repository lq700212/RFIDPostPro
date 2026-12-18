using System;
using System.Globalization;
using System.Windows.Data;
using RFIDPostPro.App.Services.Localization;

namespace RFIDPostPro.App.Converters
{
    /// <summary>
    /// 筛选哨兵值 → 显示文本。
    ///
    /// <para>
    /// 【解决什么问题】<br/>
    /// 筛选下拉的值必须"既能显示给人看、又能作为稳定比较键"。如果直接用中文，
    /// 界面切英文后中文值被换掉，代码里 <c>if (value != "全部工位")</c> 就失效。
    /// 所以内部统一用不可翻译的哨兵值（如 <c>__all_stations__</c>），
    /// 显示时再经本转换器翻成当前语言。
    /// </para>
    ///
    /// <para>
    /// 【怎么用】<c>ItemTemplate</c> 里绑这个转换器，或者下拉用
    /// <c>ItemTemplate</c> + <c>SelectedItem</c> 直绑哨兵值。
    /// 转换器对"非哨兵值"原样返回（真实工位号 / 设备名不需要翻译）。
    /// </para>
    /// </summary>
    public class FilterValueConverter : IValueConverter
    {
        /// <summary>哨兵值 → 中文原文。</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> Map =
            new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string;
            if (string.IsNullOrEmpty(key)) return "";

            switch (key)
            {
                case "__all_stations__": return Loc.T("全部工位");
                case "__all_results__": return Loc.T("全部结果");
                case "__all_levels__": return Loc.T("全部级别");
            }

            // 非哨兵值（真实工位号、设备名）原样显示
            return key;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
