using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 文本报文模板的渲染器（MES 上行报文用它拼）。
    ///
    /// <para>
    /// 【模板长什么样】普通文本里嵌 <c>{占位符}</c>，例如本项目现场的
    /// <c>@X{carrier}&amp;{station}:OK</c>。反斜杠转义
    /// （<c>\r</c> <c>\n</c> <c>\t</c>）会被还原成真正的控制字符，
    /// 所以在 JSON 里写 <c>"...:OK\\r\\n"</c> 就能直接带上行结束符。
    /// </para>
    ///
    /// <para>
    /// 【容错】不认识的占位符原样保留（不抛异常）：报文格式是对外契约，
    /// 与其因为一个拼错的占位符让整条上报失败，不如让它在诊断页里原样可见。
    /// </para>
    /// </summary>
    public static class TextTemplate
    {
        /// <summary>
        /// 渲染模板。变量表里没有的占位符原样保留。
        /// </summary>
        public static string Render(string template, IDictionary<string, string> variables)
        {
            if (string.IsNullOrEmpty(template)) return string.Empty;

            StringBuilder sb = new StringBuilder(template.Length + 32);
            for (int i = 0; i < template.Length; i++)
            {
                char c = template[i];

                if (c == '\\' && i + 1 < template.Length)
                {
                    char next = template[i + 1];
                    if (next == 'r') { sb.Append('\r'); i++; continue; }
                    if (next == 'n') { sb.Append('\n'); i++; continue; }
                    if (next == 't') { sb.Append('\t'); i++; continue; }
                    if (next == '\\') { sb.Append('\\'); i++; continue; }

                    // \xHH：任意一个字节，用来写起止符（如 \x02 报文 \x03 = STX … ETX）
                    if (next == 'x' && i + 3 < template.Length
                        && Uri.IsHexDigit(template[i + 2]) && Uri.IsHexDigit(template[i + 3]))
                    {
                        sb.Append((char)(Uri.FromHex(template[i + 2]) * 16 + Uri.FromHex(template[i + 3])));
                        i += 3;
                        continue;
                    }
                }

                if (c != '{')
                {
                    sb.Append(c);
                    continue;
                }

                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    sb.Append(template, i, template.Length - i);
                    break;
                }

                string name = template.Substring(i + 1, close - i - 1);
                string value;
                if (name.Length > 0 && variables != null && variables.TryGetValue(name, out value) && value != null)
                    sb.Append(value);
                else
                    sb.Append(template, i, close - i + 1);

                i = close;
            }

            return sb.ToString();
        }

        /// <summary>
        /// 解析行结束符配置。支持三种写法，解析不出来的按 <paramref name="fallback"/> 处理：
        /// <c>\r\n</c> / <c>\n</c> / <c>\r</c>（字面反斜杠）、<c>HEX:03</c>（任意字节序列）、
        /// 以及直接写在字符串里的真实控制字符（旧配置的写法）。
        /// 空字符串表示"不带行结束符"，原样返回空。
        /// </summary>
        public static string ResolveLineEnding(string text, string fallback)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            // 旧配置把真实控制字符直接存进字符串（默认值就是 "\r\n"）——必须原样返回。
            // 不能先 Trim：CR/LF 本身就是空白字符，会被截成空串，导致收发都不认行结束符。
            if (text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0) return text;

            string trimmed = text.Trim();
            if (trimmed.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
            {
                byte[] bytes;
                return HexTemplate.TryParseBytes(trimmed.Substring(4), out bytes)
                    ? new string(Encoding.ASCII.GetChars(bytes))
                    : (fallback ?? string.Empty);
            }

            // 字面转义：\r\n / \n / \r
            return Render(trimmed, null);
        }

        /// <summary>
        /// 把行结束符转回可读文本（界面显示用）：<c>\r\n</c> 显示成字面的 <c>\r\n</c>。
        /// </summary>
        public static string LineEndingToDisplay(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            StringBuilder sb = new StringBuilder(text.Length * 4);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else if (c < ' ') sb.Append("\\x").Append(((int)c).ToString("X2"));   // ETX 之类不可见字符
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>把整数转成至少两位的十进制文本（天线号、工位序号之类）。</summary>
        public static string Pad2(int value)
        {
            return value.ToString("D2", CultureInfo.InvariantCulture);
        }
    }
}
