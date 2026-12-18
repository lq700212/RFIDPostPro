using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace RFIDPostPro.App.Services.Localization
{
    /// <summary>
    /// 本地化下拉选项：<b>比较值与显示文本分离</b>。
    ///
    /// <para>
    /// 【为什么必须有这个类】<br/>
    /// 本项目多处筛选器原来直接用中文字符串当"既显示又比较"的值，例如：<br/>
    /// <code>
    /// DeviceOptions = { "全部设备", "设备一", … };
    /// if (_deviceFilter != "全部设备") …   // ← 中文被当成业务比较值
    /// </code>
    /// 一旦把显示文本翻译成英文，<c>_deviceFilter</c> 就变成 "All devices"，
    /// 而代码里还在跟 <c>"全部设备"</c> 比，<b>筛选会静默失效</b>（永远不过滤）。
    /// </para>
    ///
    /// <para>
    /// 【解法】把两件事拆开：<br/>
    /// · <see cref="Key"/>：稳定的内部标识（英文/中文常量均可，<b>永不翻译</b>），只用于比较；<br/>
    /// · <see cref="Display"/>：给人看的文本，跟随语言切换并通知界面刷新。
    /// </para>
    ///
    /// <para>
    /// 【语言切换为什么能自动刷新】<see cref="Display"/> 是计算属性，
    /// 语言切换时 VM 基类会对所有公开属性发通知；本类自己实现
    /// <see cref="INotifyPropertyChanged"/>，由持有它的 VM 在语言切换时调
    /// <see cref="RefreshDisplay"/> 逐个通知，下拉立即显示新语言。
    /// </para>
    /// </summary>
    public sealed class LocalizedOption : INotifyPropertyChanged
    {
        private readonly string _source;

        /// <param name="key">稳定比较值（永不翻译）。</param>
        /// <param name="source">显示文本的中文原文（作为翻译键）。</param>
        public LocalizedOption(string key, string source)
        {
            Key = key ?? "";
            _source = source ?? key ?? "";
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>稳定比较值（用于 <c>if (Selected.Key == XxxKey)</c>，绝不翻译）。</summary>
        public string Key { get; private set; }

        /// <summary>显示文本（当前语言译文；未翻译回落中文原文）。</summary>
        public string Display
        {
            get { return Loc.T(_source); }
        }

        /// <summary>中文原文（导出/排障时用，不随语言变）。</summary>
        public string Source { get { return _source; } }

        /// <summary>语言切换后调用，通知界面重新读取 <see cref="Display"/>。</summary>
        public void RefreshDisplay()
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;
            try { handler(this, new PropertyChangedEventArgs("Display")); }
            catch { }
        }

        public override string ToString()
        {
            return Display;
        }
    }

    /// <summary>本地化选项集合的辅助方法。</summary>
    public static class LocalizedOptions
    {
        /// <summary>批量刷新显示文本（语言切换时由 VM 调用）。</summary>
        public static void RefreshAll(IEnumerable<LocalizedOption> options)
        {
            if (options == null) return;
            foreach (LocalizedOption option in options)
            {
                if (option != null) option.RefreshDisplay();
            }
        }
    }
}
