using System;
using System.Text.RegularExpressions;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// EPC → 载体号 解析器（Docs/05 §2.2 的 <c>business.epcParseRegex</c>）。
    ///
    /// <para>
    /// 【旧版怎么做的】旧版把解析规则<b>硬编码在 LabVIEW 图里</b>（Docs/05 §2.2 注：
    /// "无（硬编码）"）。现场一旦换标签编码规则就必须改程序重新发布，
    /// 而 EPC 编码规则是客户/标签供应商定的，改版很常见（Docs/02 Q6 待确认）。
    /// </para>
    ///
    /// <para>
    /// 【新版做法】规则是配置项：默认
    /// <c>^(?&lt;prefix&gt;[A-Za-z0-9]{0,4})(?&lt;carrier&gt;\d{4})$</c>，
    /// 取 <c>carrier</c> 命名组作为载体号。现场改正则即可，不改代码。
    /// </para>
    ///
    /// <para>
    /// 【为什么默认只认"末尾 4 位数字"】<br/>
    /// 旧版日志里载体号全是 4 位（<c>0241</c>~<c>8653</c>），且报文格式要求 4 位定长。
    /// 这是唯一有实测证据的规则（26.8 万条），作为默认值最稳；
    /// 其他规则（如取 EPC 中间段、BCD 解码）等现场给出真实 EPC 样本再配。
    /// </para>
    /// </summary>
    public class EpcParser
    {
        /// <summary>默认解析规则（Docs/05 §2.2）。</summary>
        public const string DefaultPattern = @"^(?<prefix>[A-Za-z0-9]{0,4})(?<carrier>\d{4})$";

        private readonly Regex _regex;

        /// <summary>用默认规则构造。</summary>
        public EpcParser() : this(DefaultPattern) { }

        /// <summary>
        /// 用指定正则构造。正则非法或缺少 carrier 组时<b>不抛异常</b>，
        /// 退化为默认规则并把原因写进 <see cref="LastError"/>。
        /// </summary>
        /// <param name="pattern">含 <c>carrier</c> 命名组的正则</param>
        public EpcParser(string pattern)
        {
            Pattern = string.IsNullOrWhiteSpace(pattern) ? DefaultPattern : pattern;
            try
            {
                Regex rx = new Regex(Pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
                if (!HasCarrierGroup(rx))
                    throw new ArgumentException("正则缺少 carrier 命名组");

                _regex = rx;
                LastError = null;
            }
            catch (Exception ex)
            {
                _regex = new Regex(DefaultPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
                Pattern = DefaultPattern;
                LastError = "EPC 解析正则无效，已回退默认规则：" + ex.Message;
            }
        }

        /// <summary>构造时的错误（null = 正常）。界面配置页应把它显示给工程师。</summary>
        public string LastError { get; private set; }

        /// <summary>当前<b>实际生效</b>的规则文本（回退时与配置值不同，配置页要能看出来）。</summary>
        public string Pattern { get; private set; }

        /// <summary>
        /// 解析 EPC，取 <c>carrier</c> 组。
        /// </summary>
        /// <param name="epc">原始 EPC 文本（十六进制字符串或纯数字）</param>
        /// <param name="carrierId">输出的载体号</param>
        /// <returns>成功 true</returns>
        public bool TryParse(string epc, out string carrierId)
        {
            carrierId = null;
            if (string.IsNullOrWhiteSpace(epc)) return false;

            Match m = _regex.Match(epc.Trim());
            if (!m.Success) return false;

            Group g = m.Groups["carrier"];
            if (g == null || !g.Success || string.IsNullOrEmpty(g.Value)) return false;

            carrierId = g.Value;
            return true;
        }

        /// <summary>判断正则是否含 carrier 命名组（缺了就没法取载体号）。</summary>
        private static bool HasCarrierGroup(Regex rx)
        {
            string[] names = rx.GetGroupNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], "carrier", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
