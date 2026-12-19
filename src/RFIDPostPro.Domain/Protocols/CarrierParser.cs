using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 载体号解析器：标签数据 → 载体号（规则来自 <c>business</c> 段）。
    ///
    /// <para>
    /// 【两步管道】先"解码"再"提取"，两步都可配，组合起来能覆盖常见的编码方式：
    /// <list type="bullet">
    /// <item>EPC 里直接写了 ASCII 编码（如 <c>30 32 34 34</c> = "0244"）：
    ///   解码 = 十六进制转 ASCII，提取 = 整串</item>
    /// <item>EPC 末尾 4 位十六进制数字就是载体号：解码 = 不解码，提取 = 末 4 位</item>
    /// <item>EPC 是一个大整数、载体号是它的十进制值：解码 = 转十进制，提取 = 整串</item>
    /// <item>EPC 前段是序列号、后段是芯片 TID（本线）：解码 = 转十进制且只取前 12 字节，
    ///   提取 = 整串，<c>0x751</c> → <c>1873</c></item>
    /// <item>规则复杂：解码后用正则，取 <c>carrier</c> 命名组</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 【默认规则】2026-12-16 现场确认：EPC 前 12 字节大端转十进制就是盘子号
    /// （<c>0x751</c> → <c>1873</c>），后 12 字节是芯片 TID。2026-12-17 客户确认盘子号 4 位、
    /// 不足左补零（<c>@X0028&amp;0006_1:OK</c>）；解码 / 提取 / 补零全部可配，换线不改代码。
    /// </para>
    ///
    /// <para>
    /// 【构造不抛异常】正则非法或缺少 <c>carrier</c> 组时退回默认规则，并把原因写进
    /// <see cref="LastError"/>，由配置页显示给工程师。
    /// </para>
    /// </summary>
    public sealed class CarrierParser
    {
        /// <summary>默认规则：任何非空串都解析得出载体号（整串透传）。</summary>
        public const string DefaultPattern = @"^(?<carrier>.+)$";

        private readonly Regex _regex;
        private readonly EpcDecodeMode _decode;
        private readonly EpcExtractMode _extract;
        private readonly int _lastN;
        private readonly int _start;
        private readonly int _length;
        private readonly int _padWidth;
        private readonly int _decimalBytes;
        private readonly int _maxLength;

        public CarrierParser(BusinessSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            _decode = settings.DecodeMode;
            _extract = settings.ExtractMode;
            _lastN = Math.Max(1, settings.CarrierLastN);
            _start = Math.Max(0, settings.CarrierStart);
            _length = Math.Max(1, settings.CarrierLength);
            _padWidth = Math.Max(0, settings.CarrierPadWidth);
            _decimalBytes = Math.Max(0, settings.CarrierDecimalBytes);
            _maxLength = Math.Max(0, settings.CarrierMaxLength);
            // 补零后长度必然达到 padWidth：上限比它小的话连正常载体号都会被拦，按 padWidth 兜底
            if (_maxLength > 0 && _maxLength < _padWidth) _maxLength = _padWidth;

            string pattern = string.IsNullOrWhiteSpace(settings.EpcParseRegex)
                ? DefaultPattern
                : settings.EpcParseRegex;

            try
            {
                Regex rx = new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
                if (!HasCarrierGroup(rx))
                    throw new ArgumentException(LocCore.T("正则缺少 carrier 命名组"));

                _regex = rx;
                Pattern = pattern;
                LastError = null;
            }
            catch (Exception ex)
            {
                _regex = new Regex(DefaultPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
                Pattern = DefaultPattern;
                LastError = LocCore.F("EPC 解析正则无效，已回退为「整串透传」：{0}", ex.Message);
            }
        }

        /// <summary>构造时的错误（null = 正常）。配置页要把它显示给工程师。</summary>
        public string LastError { get; private set; }

        /// <summary>当前实际生效的正则文本（回退时与配置值不同）。</summary>
        public string Pattern { get; private set; }

        /// <summary>
        /// 把标签原始数据解析成载体号。
        /// </summary>
        /// <param name="rawTag">标签数据（十六进制文本）</param>
        /// <param name="carrierId">输出的载体号</param>
        public bool TryParse(string rawTag, out string carrierId)
        {
            string ignored;
            return TryParse(rawTag, out carrierId, out ignored);
        }

        /// <summary>
        /// 把标签原始数据解析成载体号，并在「解析得出但不像本线载体号」时给出原因。
        ///
        /// <para>
        /// 【rejectReason 与返回 false 的区别】<br/>
        /// 返回 false 且 <paramref name="rejectReason"/> 为 null = 按规则根本解析不出；<br/>
        /// 返回 false 且 <paramref name="rejectReason"/> 非 null = 解析出来了（<paramref name="carrierId"/>
        /// 仍有值，方便试算页显示），但超过 <see cref="BusinessSettings.CarrierMaxLength"/>，
        /// 判为「解码规则不适用于这张标签」，管道应丢弃并给出可读原因。
        /// </para>
        /// </summary>
        /// <param name="rawTag">标签数据（十六进制文本）</param>
        /// <param name="carrierId">输出的载体号（超限时也给出，便于显示）</param>
        /// <param name="rejectReason">超限原因（null = 没有超限）</param>
        public bool TryParse(string rawTag, out string carrierId, out string rejectReason)
        {
            carrierId = null;
            rejectReason = null;
            if (string.IsNullOrWhiteSpace(rawTag)) return false;

            string decoded;
            if (!TryDecode(rawTag.Trim(), out decoded) || string.IsNullOrEmpty(decoded)) return false;

            string extracted;
            switch (_extract)
            {
                case EpcExtractMode.LastN:
                    extracted = decoded.Length <= _lastN ? decoded : decoded.Substring(decoded.Length - _lastN);
                    break;

                case EpcExtractMode.Substring:
                    if (_start >= decoded.Length) return false;
                    extracted = decoded.Substring(_start, Math.Min(_length, decoded.Length - _start));
                    break;

                case EpcExtractMode.Whole:
                    extracted = decoded;
                    break;

                default:
                    Match m = _regex.Match(decoded);
                    if (!m.Success) return false;
                    Group g = m.Groups["carrier"];
                    if (g == null || !g.Success || string.IsNullOrEmpty(g.Value)) return false;
                    extracted = g.Value;
                    break;
            }

            if (string.IsNullOrEmpty(extracted)) return false;

            if (_padWidth > 0 && extracted.Length < _padWidth && IsDigits(extracted))
                extracted = extracted.PadLeft(_padWidth, '0');

            carrierId = extracted;

            // 长度上限：拦「解码规则不适用于这张标签」的情况（如 ASCII 文本标签被转成 29 位大数）。
            // 仍然输出 carrierId，让试算页能显示"解析出来是什么、为什么被丢"。
            if (_maxLength > 0 && extracted.Length > _maxLength)
            {
                rejectReason = LocCore.F("载体号 {0} 共 {1} 位，超过上限 {2} 位", extracted, extracted.Length, _maxLength);
                return false;
            }

            return true;
        }

        /// <summary>只做第一步解码（配置页试算用：让人看到解码后的文本再决定怎么提取）。</summary>
        public bool TryDecode(string rawTag, out string decoded)
        {
            decoded = null;
            if (string.IsNullOrWhiteSpace(rawTag)) return false;

            string hex = rawTag.Trim().Replace(" ", string.Empty).ToUpperInvariant();

            switch (_decode)
            {
                case EpcDecodeMode.HexToAscii:
                    {
                        if (!IsHex(hex) || (hex.Length & 1) != 0) return false;

                        StringBuilder sb = new StringBuilder(hex.Length / 2);
                        for (int i = 0; i < hex.Length; i += 2)
                        {
                            byte b = byte.Parse(hex.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            // 不可打印字符丢弃（标签里常以 0x00 / 0xFF 填充尾部）
                            if (b >= 0x20 && b <= 0x7E) sb.Append((char)b);
                        }
                        decoded = sb.ToString();
                        return true;
                    }

                case EpcDecodeMode.HexToDecimal:
                case EpcDecodeMode.ReverseHexToDecimal:
                    {
                        if (!IsHex(hex) || (hex.Length & 1) != 0) return false;

                        // 只取前 N 字节：本线 24 字节 EPC 的前 12 字节才是盘子序列号，
                        // 后 12 字节是芯片 TID；整串转十进制会得到一个 33 位大数。
                        int byteCount = hex.Length / 2;
                        if (_decimalBytes > 0 && byteCount > _decimalBytes) byteCount = _decimalBytes;

                        byte[] bytes = new byte[byteCount];
                        for (int i = 0; i < bytes.Length; i++)
                            bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

                        if (_decode == EpcDecodeMode.ReverseHexToDecimal) Array.Reverse(bytes);

                        // 大端无符号整数 → 十进制文本（前导 0 字节不影响结果）。
                        // 不用 System.Numerics.BigInteger：那要额外引用程序集，
                        // 而这里的"字节数组反复除以 10"十几行就够，零依赖。
                        decoded = ToDecimal(bytes);
                        return true;
                    }

                default:
                    decoded = hex;
                    return true;
            }
        }

        /// <summary>大端无符号字节数组转十进制文本（手写长除法，逐位输出）。</summary>
        private static string ToDecimal(byte[] bytes)
        {
            // 每一步把整个数除以 10，余数就是从低位起的下一位数字
            List<byte> work = new List<byte>(bytes);
            StringBuilder sb = new StringBuilder(bytes.Length * 3 + 1);

            while (work.Count > 0)
            {
                int remainder = 0;
                int write = 0;
                for (int i = 0; i < work.Count; i++)
                {
                    int current = remainder * 256 + work[i];
                    int quotient = current / 10;
                    remainder = current % 10;

                    // 跳过结果的高位 0，让 work 始终保持最短
                    if (quotient != 0 || write != 0 || i == work.Count - 1)
                    {
                        work[write++] = (byte)quotient;
                    }
                }

                work.RemoveRange(write, work.Count - write);
                sb.Append((char)('0' + remainder));

                // 最高位已是 0 且长度为 1 时，下一轮除完就结束
                if (work.Count == 1 && work[0] == 0) break;
            }

            // 结果是从低位往高位追加的，反过来才是正确的十进制
            char[] chars = sb.ToString().ToCharArray();
            Array.Reverse(chars);
            return new string(chars);
        }

        private static bool IsHex(string text)
        {
            foreach (char c in text)
            {
                if (!Uri.IsHexDigit(c)) return false;
            }
            return true;
        }

        private static bool IsDigits(string text)
        {
            foreach (char c in text)
            {
                if (c < '0' || c > '9') return false;
            }
            return text.Length > 0;
        }

        private static bool HasCarrierGroup(Regex rx)
        {
            string[] names = rx.GetGroupNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], "carrier", StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
