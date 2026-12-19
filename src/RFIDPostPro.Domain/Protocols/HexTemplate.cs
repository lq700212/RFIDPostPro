using System;
using System.Collections.Generic;
using System.Text;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 十六进制命令模板的渲染器。
    ///
    /// <para>
    /// 【模板长什么样】第一个字节是命令码，其余是数据区；每个字节写成两位十六进制，
    /// 或者写成 <c>{变量名}</c> 由运行期填值。例如 QBG985N 的设天线命令
    /// <c>74 {ant}</c>、盘存命令 <c>8B {session} {target} {repeat}</c>。
    /// </para>
    ///
    /// <para>
    /// 【为什么要模板化】不同厂家、不同型号的命令码与参数布局都不一样，
    /// 但"命令码 + 一串带占位符的参数字节"这个形态是共通的。把布局放进配置后，
    /// 换一种读写器只改模板，不用动代码。
    /// </para>
    ///
    /// <para>
    /// 【为什么不抛异常】模板来自配置文件，写错是常态。所有入口都通过
    /// <paramref name="error"/> 返回原因，由界面显示给工程师；只有模板合法才返回字节。
    /// </para>
    /// </summary>
    public static class HexTemplate
    {
        /// <summary>允许的最大字节数（防御：模板写成一长串时不要撑爆帧）。</summary>
        public const int MaxBytes = 512;

        /// <summary>
        /// 渲染模板。任何一处不合法（十六进制写错、变量不存在、值超出 0~255、结果为空）
        /// 都返回 false 并在 <paramref name="error"/> 里给出定位到第几个字节的原因。
        /// </summary>
        /// <param name="template">模板文本，如 <c>8B {session} {target} {repeat}</c></param>
        /// <param name="variables">变量表（找不到的变量算错误）</param>
        /// <param name="bytes">渲染结果</param>
        /// <param name="error">失败原因（成功时为 null）</param>
        public static bool TryRender(string template, IDictionary<string, int> variables,
            out byte[] bytes, out string error)
        {
            bytes = new byte[0];
            error = null;

            if (string.IsNullOrWhiteSpace(template))
            {
                error = LocCore.T("模板为空");
                return false;
            }

            string[] tokens = Tokenize(template);
            if (tokens.Length == 0)
            {
                error = LocCore.T("模板里没有任何字节");
                return false;
            }

            if (tokens.Length > MaxBytes)
            {
                error = LocCore.F("模板超过 {0} 个字节", MaxBytes);
                return false;
            }

            byte[] result = new byte[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];
                int value;

                if (token.Length > 1 && token[0] == '{' && token[token.Length - 1] == '}')
                {
                    string name = token.Substring(1, token.Length - 2);
                    int found;
                    if (variables == null || !variables.TryGetValue(name, out found))
                    {
                        error = LocCore.F("第 {0} 个字节：未知的变量 {{{1}}}", i + 1, name);
                        return false;
                    }
                    value = found;
                }
                else
                {
                    if (token.Length != 2 || !IsHexDigit(token[0]) || !IsHexDigit(token[1]))
                    {
                        error = LocCore.F("第 {0} 个字节「{1}」不是两位十六进制（变量要写成 {{名称}}）", i + 1, token);
                        return false;
                    }
                    value = (HexValue(token[0]) << 4) | HexValue(token[1]);
                }

                if (value < 0 || value > 255)
                {
                    error = LocCore.F("第 {0} 个字节：值 {1} 超出 0~255", i + 1, value);
                    return false;
                }

                result[i] = (byte)value;
            }

            bytes = result;
            return true;
        }

        /// <summary>
        /// 把任意十六进制文本（可带空格、逗号、<c>0x</c> 前缀、换行）解析成字节。
        /// 用于"粘贴一帧应答试算"这类入口。
        /// </summary>
        public static bool TryParseBytes(string text, out byte[] bytes)
        {
            bytes = new byte[0];
            if (string.IsNullOrWhiteSpace(text)) return false;

            // 先去掉 0x / 0X 前缀，否则 "0x74" 里的 0 会被当成一位数字
            string body = text.Replace("0x", string.Empty).Replace("0X", string.Empty);

            StringBuilder hex = new StringBuilder(body.Length);
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (IsHexDigit(c)) hex.Append(c);
            }

            if (hex.Length == 0 || hex.Length % 2 != 0) return false;

            byte[] result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)((HexValue(hex[i * 2]) << 4) | HexValue(hex[i * 2 + 1]));

            bytes = result;
            return true;
        }

        /// <summary>字节转十六进制文本（空格分隔、大写），如 <c>A0 04 01 74 00 E7</c>。</summary>
        public static string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;

            StringBuilder sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>字节转紧凑十六进制（无分隔），EPC 展示用。</summary>
        public static string ToCompactHex(byte[] bytes, int offset, int count)
        {
            if (bytes == null) return string.Empty;

            StringBuilder sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
                sb.Append(bytes[offset + i].ToString("X2"));
            return sb.ToString();
        }

        /// <summary>
        /// 切分模板：按空白切，同时把紧挨着的 <c>}</c> 与下一个 <c>{</c> 分开
        /// （允许写成 <c>{a}{b}</c> 不加空格）。
        /// </summary>
        private static string[] Tokenize(string template)
        {
            string normalized = template.Trim().Replace("}{", "} {");
            return normalized.Split(new[] { ' ', '\t', '\r', '\n', ',' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool IsHexDigit(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static int HexValue(char c)
        {
            if (c <= '9') return c - '0';
            return (c <= 'F' ? c - 'A' : c - 'a') + 10;
        }
    }
}
