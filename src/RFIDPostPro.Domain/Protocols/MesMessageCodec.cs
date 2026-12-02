using System;
using System.Collections.Generic;
using System.Text;
using RFIDPostPro.Domain.Entities;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// MES 服务器报文的流式分帧 + 编解码（TCP 6001，纯 ASCII 文本）。
    ///
    /// <para>
    /// 【报文契约】（Docs/04 §3.1，26.8 万条实测）<br/>
    /// 上行：<c>@X{载体4位}&amp;{工位4位}[_1]:OK</c>，长度 14 字节（无 _1）/ 16 字节（有 _1）<br/>
    /// 下行：<c>REC@X{载体}&amp;{工位}[_1]:OK</c>（17 字节）/ <c>ERR@...</c>（19 字节带 _1）<br/>
    /// 行结束符 <c>\r\n</c>。
    /// </para>
    ///
    /// <para>
    /// 【旧版致命缺陷与本类对策】<br/>
    /// 旧版用**定长 17 字节**读回复，遇到 19 字节的 <c>_1</c> 报文就报
    /// "17字节消息接收错误"并断开连接（1,524 次，Docs/01 §5）。
    /// 本类按 <c>\r\n</c>（同时兼容裸 <c>\r</c> / 裸 <c>\n</c>）流式分帧，
    /// **不假定任何长度**；一次收到多行也能连续吐出（粘包安全）。
    /// </para>
    ///
    /// <para>
    /// 【为什么解析要这么宽松】<br/>
    /// 服务器是第三方系统，旧版能跑说明它**大体**守约，但不能保证不出现：
    /// 多余空格、只发 <c>\n</c>、一次连发多行、极少数大小写不同。
    /// 解析器对这些全部容忍，但**不猜测内容**——认不出的行原样作为"未识别"返回，
    /// 由上层记诊断日志，绝不静默丢弃（现场排障时"少了一条"最难查）。
    /// </para>
    /// </summary>
    public static class MesMessageCodec
    {
        /// <summary>默认行结束符（配置可改，但现场实测就是 CRLF）。</summary>
        public const string DefaultLineEnding = "\r\n";

        /// <summary>下行 REC 判定。</summary>
        public const string RecKeyword = "REC";

        /// <summary>下行 ERR 判定。</summary>
        public const string ErrKeyword = "ERR";

        /// <summary>
        /// 从字节缓冲里切出所有完整行（就地移除已消费字节）。
        /// </summary>
        /// <param name="buffer">累积缓冲（会被修改）</param>
        /// <returns>切出的行（已 Trim，空行已剔除）</returns>
        public static List<string> ExtractLines(List<byte> buffer)
        {
            List<string> lines = new List<string>();
            if (buffer == null || buffer.Count == 0) return lines;

            while (true)
            {
                int cut = -1;
                int skip = 1;

                for (int i = 0; i < buffer.Count; i++)
                {
                    byte b = buffer[i];
                    if (b == (byte)'\n')
                    {
                        cut = i;
                        skip = 1;
                        break;
                    }
                    if (b == (byte)'\r')
                    {
                        cut = i;
                        // CRLF：把紧随的 LF 一起吃掉，避免留下空行
                        skip = (i + 1 < buffer.Count && buffer[i + 1] == (byte)'\n') ? 2 : 1;
                        break;
                    }
                }

                if (cut < 0) break;     // 没有行结束符，等下次

                string line = Encoding.ASCII.GetString(buffer.GetRange(0, cut).ToArray()).Trim();
                buffer.RemoveRange(0, cut + skip);
                if (line.Length > 0) lines.Add(line);
            }

            // 防御：长时间收不到行结束符（对端不发 CRLF）时不要无限攒内存
            if (buffer.Count > 8192)
                buffer.Clear();

            return lines;
        }

        /// <summary>
        /// 解析服务器回包。<paramref name="line"/> 是已 Trim 的一行。
        /// 返回 null 表示"不是可识别的回包"（上层记诊断，不当错误处理）。
        /// </summary>
        public static MesReply ParseReply(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            string s = line.Trim();

            // 前缀判定（大小写不敏感：第三方系统偶尔会改大小写，容忍它）
            MesResult result;
            int bodyStart;
            if (s.StartsWith(RecKeyword, StringComparison.OrdinalIgnoreCase))
            {
                result = MesResult.Rec;
                bodyStart = RecKeyword.Length;
            }
            else if (s.StartsWith(ErrKeyword, StringComparison.OrdinalIgnoreCase))
            {
                result = MesResult.Err;
                bodyStart = ErrKeyword.Length;
            }
            else
            {
                // 既不是 REC 也不是 ERR：可能是心跳、空行、或服务器的新报文。
                // 不猜测——返回 null，由上层原样记进诊断日志。
                return null;
            }

            // 跳过前缀后可能的 '@'
            if (bodyStart < s.Length && s[bodyStart] == '@') bodyStart++;
            // 兼容 '@X' 形式（REC@X1351&0003:OK）
            if (bodyStart < s.Length && (s[bodyStart] == 'X' || s[bodyStart] == 'x')) bodyStart++;

            string body = s.Substring(bodyStart);
            MesReply reply = new MesReply();
            reply.Result = result;
            reply.RawText = s;

            // body 形如 "1351&0003:OK" 或 "1351&0003_1:OK"
            int amp = body.IndexOf('&');
            if (amp <= 0) return reply;      // 结构不符，但前缀已认出，仍按结果返回

            string carrier = body.Substring(0, amp).Trim();

            string rest = body.Substring(amp + 1);
            int colon = rest.IndexOf(':');
            string stationPart = colon >= 0 ? rest.Substring(0, colon) : rest;
            stationPart = stationPart.Trim();

            bool resend = false;
            int us = stationPart.IndexOf('_');
            if (us >= 0)
            {
                resend = true;
                stationPart = stationPart.Substring(0, us).Trim();
            }

            reply.CarrierId = carrier;
            reply.StationId = stationPart;
            reply.IsResend = resend;
            return reply;
        }

        /// <summary>拼上行报文（含行结束符），这是真正发出去的字节内容。</summary>
        public static string BuildUpLine(string carrierId, string stationId, bool resend, string lineEnding)
        {
            string ending = string.IsNullOrEmpty(lineEnding) ? DefaultLineEnding : lineEnding;
            return MesMessageText.Build(carrierId, stationId, resend) + ending;
        }

        /// <summary>
        /// 拼扩展协议上行报文（<c>protocol = extended</c> 时用，默认关闭）。
        /// 格式见 Docs/04 §3.3：在 <c>:OK</c> 后追加 <c>|T=...|R=...|A=...|SEQ=...</c>。
        ///
        /// <para>
        /// 【为什么不默认开】服务器端未升级前收到扩展字段可能整条判错。
        /// Docs/04 §3.3 明确：默认 legacy，扩展仅在服务器端升级后开启。
        /// </para>
        /// </summary>
        public static string BuildExtendedUpLine(string carrierId, string stationId, bool resend,
            DateTime timestamp, string readerId, int antenna, long sequence, string lineEnding)
        {
            string ending = string.IsNullOrEmpty(lineEnding) ? DefaultLineEnding : lineEnding;
            StringBuilder sb = new StringBuilder();
            sb.Append(MesMessageText.Build(carrierId, stationId, resend));
            sb.Append("|T=").Append(timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fff"));
            sb.Append("|R=").Append(readerId ?? "");
            sb.Append("|A=").Append(antenna.ToString());
            sb.Append("|SEQ=").Append(sequence.ToString("D6"));
            sb.Append(ending);
            return sb.ToString();
        }
    }

    /// <summary>服务器回包的解析结果。</summary>
    public class MesReply
    {
        /// <summary>REC / ERR。</summary>
        public MesResult Result { get; set; }

        /// <summary>回包里的载体号（可能为空——回包结构不符时）。</summary>
        public string CarrierId { get; set; }

        /// <summary>回包里的工位号。</summary>
        public string StationId { get; set; }

        /// <summary>回包是否带 <c>_1</c> 后缀。</summary>
        public bool IsResend { get; set; }

        /// <summary>原始回包文本（诊断页展示）。</summary>
        public string RawText { get; set; }

        /// <summary>
        /// 判断这个回包是否对应某条上报（载体 + 工位 + 重发标记三者全等）。
        ///
        /// <para>
        /// 【为什么要严格比三要素】服务器是异步回包的，重发场景下同一条记录
        /// 可能收到"迟到的首发 REC"和"本次重发 REC"两个回包。
        /// 只比载体+工位会把迟到的旧回包误认成新回包的确认，
        /// 导致界面显示已确认但实际服务器判的是 ERR。
        /// </para>
        /// </summary>
        public bool Matches(string carrierId, string stationId, bool resend)
        {
            return string.Equals(CarrierId, carrierId, StringComparison.Ordinal)
                && string.Equals(StationId, stationId, StringComparison.Ordinal)
                && IsResend == resend;
        }

        public override string ToString()
        {
            return RawText ?? (Result + " " + CarrierId + "&" + StationId);
        }
    }
}
