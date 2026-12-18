using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using RFIDPostPro.App.Services;

namespace RFIDPostPro.App.Converters
{
    /// <summary>
    /// bool 取反 → 可见性（true 时折叠，false 时可见）。
    ///
    /// <para>
    /// 【为什么单独一个转换器】库的 <c>InverseBoolConverter</c> 返回的是 <c>bool</c>，
    /// 直接绑到 <c>Visibility</c> 会类型不匹配并<b>静默失败</b>（WPF 回落默认值 Visible，
    /// 于是"该隐藏的没隐藏"）。本项目已有这个血泪坑（见 AGENTS.md「已知 UI 坑位」），
    /// 所以显式提供一个返回 Visibility 的版本。
    /// </para>
    /// </summary>
    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool flag = value is bool && (bool)value;
            return flag ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 空字符串 / null → 可见性（true = 有内容时可见，parameter="empty" 反过来）。
    /// </summary>
    public class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool hasText = !string.IsNullOrWhiteSpace(value as string);
            bool wantEmpty = parameter as string == "empty";
            bool visible = wantEmpty ? !hasText : hasText;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 连接状态 → 状态点画刷（绿 = 已连接 / 红 = 断线）。
    /// 走主题键，换肤自动跟随。
    /// </summary>
    public class ConnectionToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // 【为什么要认 int】本转换器最初只服务 DevicesView 的 IsConnected（bool）。
            // 总览页 KPI「在线设备 6/6」直接绑 OnlineDevices（int），旧实现 `value is bool`
            // 恒为 false → 6/6 被画成红色（全断线色），看起来像一台都没连上。
            // 这里补上 int 分支：>0 视为有连接。三档（全在线/部分/全断）由
            // OnlineCountToBrushConverter 负责，这里只做"有/无"的兜底。
            bool connected;
            if (value is bool) connected = (bool)value;
            else if (value is int) connected = (int)value > 0;
            else connected = false;

            Brush b = ThemeService.GetBrush(connected ? "OkBrush" : "NgBrush");
            return b ?? Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 「在线设备数 / 设备总数」→ 三档画刷（全在线=绿 / 部分在线=琥珀 / 全断线=红）。
    ///
    /// <para>
    /// 【为什么不是两档】现场 6 台设备断 2 台时，KPI 显示 "4/6" 若仍是绿色，
    /// 操作员一眼扫过去会当成"一切正常"，掩盖了 2 台离线的事实。
    /// 设计稿的 KPI 本来就有 ok/warn/ng 三档语义（--ok/--warn/--ng），这里对齐它。
    /// </para>
    ///
    /// <para>
    /// 【用法】MultiBinding：第 1 个绑 OnlineDevices，第 2 个绑 TotalDevices。
    /// </para>
    /// </summary>
    public class OnlineCountToBrushConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            int online = ToInt(values, 0);
            int total = ToInt(values, 1);

            string key;
            if (total > 0 && online >= total) key = "OkBrush";
            else if (online > 0) key = "WarnBrush";
            else key = "NgBrush";

            Brush b = ThemeService.GetBrush(key);
            return b ?? Brushes.Gray;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static int ToInt(object[] values, int index)
        {
            if (values == null || index >= values.Length || values[index] == null) return 0;
            try { return System.Convert.ToInt32(values[index], CultureInfo.InvariantCulture); }
            catch { return 0; }
        }
    }

    /// <summary>
    /// 连接状态 → 状态胶囊底色（绿/红淡底）。
    /// </summary>
    public class ConnectionToDimBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool connected = value is bool && (bool)value;
            Brush b = ThemeService.GetBrush(connected ? "OkDimBrush" : "NgDimBrush");
            return b ?? Brushes.Transparent;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// MES 判定结果 → 画刷（REC 绿 / ERR 红 / 未定灰）。
    /// </summary>
    public class ResultToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string text = value as string;
            string key = "MutedBrush";
            if (string.Equals(text, "REC", StringComparison.OrdinalIgnoreCase)) key = "OkBrush";
            else if (string.Equals(text, "ERR", StringComparison.OrdinalIgnoreCase)) key = "NgBrush";

            Brush b = ThemeService.GetBrush(key);
            return b ?? Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 计数 → 是否为零（用于"有异常才显示"的提示）。
    /// </summary>
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            long n = 0;
            try
            {
                if (value != null) n = System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch { }

            bool showWhenZero = parameter as string == "zero";
            bool visible = showWhenZero ? n == 0 : n > 0;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 数字 → 千分位文本（12,483）。
    /// </summary>
    public class ThousandSeparatorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                if (value == null) return "0";
                long n = System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
                return n.ToString("N0", CultureInfo.InvariantCulture);
            }
            catch
            {
                return value == null ? "0" : value.ToString();
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// 比例（0~1）→ 百分比文本（98.7%）。
    /// </summary>
    public class RatioToPercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double ratio = 0;
            try
            {
                if (value != null) ratio = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch { }

            if (double.IsNaN(ratio) || double.IsInfinity(ratio)) ratio = 0;
            return (ratio * 100).ToString("0.0", CultureInfo.InvariantCulture);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
