using System;
using System.Collections.Generic;
using System.Text;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// MES 报文的分行、拼装与应答判定（规则来自 <c>mes</c> 段配置）。
    ///
    /// <para>
    /// 【上行报文】由模板 <see cref="MesSettings.MessageTemplate"/> 拼出来，默认
    /// <c>@X{carrier}&amp;{station}:OK</c>（例 <c>@X0028&amp;0006_1:OK</c>：盘子号 + 工位号 + 固定 OK）。
    /// 换一套 MES 只改模板，占位符见 <see cref="BuildVariables"/>。
    /// </para>
    ///
    /// <para>
    /// 【下行应答】不假定任何格式：用"成功关键字 / 失败关键字"判定结果，用
    /// "回显校验"确认这条应答是在回答哪条记录。默认配置（REC / ERR + 回显校验）
    /// 等价于旧版逻辑，但同样适用于 <c>{"code":0}</c> 这类应答。
    /// </para>
    ///
    /// <para>
    /// 【为什么按行切而不是定长读】旧版用定长 17 字节读回复，遇到 19 字节的
    /// <c>_1</c> 出工位报文就报错断连（1,524 次）。本类按行结束符流式分帧，不假定长度；
    /// 一次收到多行也能连续吐出（粘包安全）。
    /// </para>
    /// </summary>
    public static class MesMessageCodec
    {
        /// <summary>默认行结束符。</summary>
        public const string DefaultLineEnding = "\r\n";

        /// <summary>
        /// 默认上行模板：盘子号 + 工位号 + 固定 <c>OK</c>（2026-12-17 客户确认，例
        /// <c>@X0028&amp;0006_1:OK</c>：<c>0028</c> 是盘子号、<c>0006_1</c> 是出工位号，
        /// 读取成功上报就写 <c>OK</c>）。重发报文与首发相同，没有重发标记。
        /// </summary>
        public const string DefaultTemplate = "@X{carrier}&{station}:OK";

        /// <summary>下行 REC 判定关键字（默认值）。</summary>
        public const string DefaultSuccessKeywords = "REC";

        /// <summary>下行 ERR 判定关键字（默认值）。</summary>
        public const string DefaultFailureKeywords = "ERR";

        /// <summary>
        /// 从字节缓冲里切出所有完整行（就地移除已消费字节）。
        /// </summary>
        /// <param name="buffer">累积缓冲（会被修改）</param>
        /// <param name="lineEnding">行结束符（已解析成真实字符）。空 = 不切行，直接返回空列表</param>
        /// <returns>切出的行（已 Trim，空行已剔除）</returns>
        public static List<string> ExtractLines(List<byte> buffer, string lineEnding)
        {
            return ExtractLines(buffer, lineEnding, Encoding.ASCII);
        }

        /// <summary>
        /// 从字节缓冲里切出所有完整行（按指定文本编码解码）。
        /// </summary>
        /// <param name="buffer">累积缓冲（会被修改）</param>
        /// <param name="lineEnding">行结束符（已解析成真实字符）。空 = 不切行</param>
        /// <param name="encoding">行内容的文本编码（GBK 服务器必须传 GBK，否则中文应答乱码）</param>
        public static List<string> ExtractLines(List<byte> buffer, string lineEnding, Encoding encoding)
        {
            List<string> lines = new List<string>();
            if (buffer == null || buffer.Count == 0 || string.IsNullOrEmpty(lineEnding)) return lines;

            Encoding encoder = encoding ?? Encoding.ASCII;
            bool loose = lineEnding.IndexOf('\n') >= 0 || lineEnding.IndexOf('\r') >= 0;

            // 防御：长时间收不到行结束符时不要无限攒内存
            if (buffer.Count > 65536) buffer.Clear();

            while (true)
            {
                int cut;
                int skip;

                if (loose)
                {
                    // CR / LF / CRLF 全认（同时兼容只发 \n、只发 \r 的服务器），不要求与配置完全一致
                    if (!FindCrOrLf(buffer, out cut, out skip)) break;
                }
                else
                {
                    byte[] terminator = encoder.GetBytes(lineEnding);
                    cut = IndexOfBytes(buffer, terminator);
                    if (cut < 0) break;
                    skip = terminator.Length;
                }

                string line = encoder.GetString(buffer.GetRange(0, cut).ToArray()).Trim();
                buffer.RemoveRange(0, cut + skip);
                if (line.Length > 0) lines.Add(line);
            }

            return lines;
        }

        /// <summary>
        /// 组一条上行报文（不含行结束符）。
        /// </summary>
        /// <param name="record">要上报的记录</param>
        /// <param name="settings">MES 配置（模板）</param>
        /// <param name="sequence">本条报文的流水号（<c>{seq}</c> 占位符）</param>
        public static string BuildUpText(ReadRecord record, MesSettings settings, long sequence)
        {
            if (record == null || settings == null) return string.Empty;

            string template = string.IsNullOrWhiteSpace(settings.MessageTemplate)
                ? DefaultTemplate
                : settings.MessageTemplate;

            return TextTemplate.Render(template, BuildVariables(record, settings, sequence));
        }

        /// <summary>
        /// 给一行上行报文补上配置的行结束符（TCP / 串口发送用）。
        /// <para>
        /// 配置留空（<c>LineEnding=""</c>）= 不补；正文已经带同一个结束符时不重复追加。
        /// 记录里的 <c>MessageText</c>、界面试算和诊断显示的仍是
        /// <see cref="BuildUpText"/> 的不带结束符正文。
        /// </para>
        /// </summary>
        public static string WithLineEnding(string line, MesSettings settings)
        {
            if (string.IsNullOrEmpty(line)) return line ?? string.Empty;

            string ending = ResolveLineEnding(settings);
            if (ending.Length == 0 || line.EndsWith(ending, StringComparison.Ordinal)) return line;

            return line + ending;
        }

        /// <summary>
        /// 上行模板可用的占位符表。
        /// <list type="bullet">
        /// <item><c>{carrier}</c> 载体号、<c>{station}</c> 工位号、<c>{stationName}</c> 工位名</item>
        /// <item><c>{epc}</c> 原始标签数据、<c>{rssi}</c> 信号强度</item>
        /// <item><c>{ant}</c> 天线口（0 基）、<c>{ant1}</c> 天线口（1 基）</item>
        /// <item><c>{reader}</c> 读写器 Id、<c>{readerName}</c> 读写器名</item>
        /// <item><c>{direction}</c> IN / OUT（进出事件模式）</item>
        /// <item><c>{date}</c> <c>{time}</c> <c>{ms}</c> <c>{datetime}</c> 读取时刻的各种格式</item>
        /// <item><c>{seq}</c> 六位流水号、<c>{id}</c> 记录号</item>
        /// </list>
        /// </summary>
        public static Dictionary<string, string> BuildVariables(ReadRecord record, MesSettings settings, long sequence)
        {
            Dictionary<string, string> vars = new Dictionary<string, string>(24);
            DateTime t = record.ReadAt;

            vars["carrier"] = record.CarrierId ?? "";
            vars["station"] = record.StationId ?? "";
            vars["stationName"] = record.StationName ?? "";
            vars["epc"] = record.RawEpc ?? "";
            vars["rssi"] = record.RssiDbm.HasValue ? record.RssiDbm.Value.ToString() : "";
            vars["ant"] = record.Antenna.ToString();
            vars["ant1"] = (record.Antenna + 1).ToString();
            vars["reader"] = record.ReaderId ?? "";
            vars["readerName"] = record.ReaderName ?? "";
            vars["direction"] = record.Direction == ReadDirection.Out ? "OUT" : "IN";
            vars["date"] = t.ToString("yyyy-MM-dd");
            vars["time"] = t.ToString("HH:mm:ss");
            vars["ms"] = t.ToString("HH:mm:ss.fff");
            vars["datetime"] = t.ToString("yyyy-MM-dd HH:mm:ss");
            vars["seq"] = sequence.ToString("D6");
            vars["id"] = record.Id.ToString();

            return vars;
        }

        /// <summary>解析后的行结束符（空 = 不带）。</summary>
        public static string ResolveLineEnding(MesSettings settings)
        {
            if (settings == null) return DefaultLineEnding;
            return TextTemplate.ResolveLineEnding(settings.LineEnding, DefaultLineEnding);
        }

        /// <summary>解析后的文本编码。</summary>
        public static Encoding ResolveEncoding(MesSettings settings)
        {
            TextEncodingName name = settings == null
                ? TextEncodingName.ASCII
                : settings.EncodingValue;

            switch (name)
            {
                case TextEncodingName.UTF8: return new UTF8Encoding(false);
                case TextEncodingName.GBK: return Encoding.GetEncoding(936);
                default: return Encoding.ASCII;
            }
        }

        /// <summary>
        /// 判定一条下行应答：是成功还是失败，是不是在回答 <paramref name="inFlight"/> 这条记录。
        ///
        /// <para>
        /// 判定顺序：先看失败关键字（宁可把歧义应答当失败，让人去看），再看成功关键字；
        /// 两个关键字都没配时"有应答即成功"。然后按 <see cref="MesSettings.EchoMode"/>
        /// 核对这行应答确实是在回答 <paramref name="inFlight"/>，对不上就视为"别人的应答"返回 null。
        /// </para>
        /// </summary>
        /// <param name="line">一行应答（未 Trim 也可以）</param>
        /// <param name="settings">MES 配置</param>
        /// <param name="inFlight">正在等待应答的记录（null = 不做回显校验）</param>
        /// <returns>判定结果；认不出或与在途记录无关时为 null</returns>
        public static MesReply ClassifyReply(string line, MesSettings settings, ReadRecord inFlight)
        {
            MesReply reply = ClassifyKeywords(line, settings);
            if (reply == null) return null;

            // 回显校验：确认这行应答是在回答当前这条记录
            switch (settings.EchoModeValue)
            {
                case Domain.Configuration.EchoMode.Sequence:
                    if (inFlight == null) return null;
                    if (reply.RawText.IndexOf(inFlight.Sequence.ToString("D6"), StringComparison.OrdinalIgnoreCase) < 0) return null;
                    break;

                case Domain.Configuration.EchoMode.CarrierStation:
                    if (inFlight == null) return null;

                    // 旧格式回显（REC@X…&…:OK）优先按结构精确核对：
                    // 工位号可能互为前缀（4107 与出工位 4107_1），子串包含会把 4107_1 的应答误认成 4107 的。
                    MesReply structured = ParseEcho(reply.RawText);
                    if (structured != null && !string.IsNullOrEmpty(structured.CarrierId) && !string.IsNullOrEmpty(structured.StationId))
                    {
                        if (!string.Equals(structured.CarrierId, inFlight.CarrierId ?? "", StringComparison.OrdinalIgnoreCase)) return null;
                        if (!string.Equals(structured.StationId, inFlight.StationId ?? "", StringComparison.OrdinalIgnoreCase)) return null;
                    }
                    else
                    {
                        // 非旧格式（自定义模板 / 自定义关键字）只能按子串核对
                        if (reply.RawText.IndexOf(inFlight.CarrierId ?? "", StringComparison.OrdinalIgnoreCase) < 0) return null;
                        if (reply.RawText.IndexOf(inFlight.StationId ?? "", StringComparison.OrdinalIgnoreCase) < 0) return null;
                    }
                    break;
            }

            if (inFlight != null)
            {
                reply.CarrierId = inFlight.CarrierId;
                reply.StationId = inFlight.StationId;
            }
            else
            {
                // 不带在途记录（诊断粗判）：尽力从旧格式里读出载体号与工位号
                MesReply echo = ParseEcho(reply.RawText);
                if (echo != null)
                {
                    reply.CarrierId = echo.CarrierId;
                    reply.StationId = echo.StationId;
                }
            }

            return reply;
        }

        /// <summary>
        /// 仅按关键字粗判一行应答（不做回显校验）。通讯层收到一行时用它给诊断页一个
        /// 可读的结果标记；真正的业务判定走 <see cref="ClassifyReply"/>。
        /// 旧格式 <c>REC@X…</c> / <c>ERR@X…</c> 优先按旧格式解析（能带出载体号与工位号）。
        /// </summary>
        public static MesReply PeekReply(string line, MesSettings settings)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            MesReply echo = ParseEcho(line.Trim());
            return echo != null
                ? echo
                : ClassifyKeywords(line, settings);
        }

        /// <summary>
        /// 只按关键字判定：先看失败关键字（宁可把歧义应答当失败，让人去看），再看成功关键字；
        /// 成功关键字没配时"有应答即成功"。两个都没命中返回 null（不猜测）。
        /// </summary>
        private static MesReply ClassifyKeywords(string line, MesSettings settings)
        {
            if (string.IsNullOrWhiteSpace(line) || settings == null) return null;

            string s = line.Trim();

            MesResult result;
            if (ContainsAny(s, settings.FailureKeywords))
                result = MesResult.Err;
            else if (string.IsNullOrWhiteSpace(settings.SuccessKeywords) || ContainsAny(s, settings.SuccessKeywords))
                result = MesResult.Rec;
            else
                return null;

            MesReply reply = new MesReply();
            reply.Result = result;
            reply.RawText = s;
            return reply;
        }

        /// <summary>
        /// 解析旧格式下行报文 <c>REC@X1351&amp;0003:OK</c> / <c>ERR@X1351&amp;4107_1:OK</c>，
        /// 前缀大小写不敏感。前缀认不出时返回 null。
        /// 工位号原样返回（<c>_1</c> 是出工位号后缀，不是重发后缀，不能裁掉）。
        /// </summary>
        public static MesReply ParseEcho(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            string s = line.Trim();

            MesResult result;
            int bodyStart;
            if (s.StartsWith(DefaultSuccessKeywords, StringComparison.OrdinalIgnoreCase))
            {
                result = MesResult.Rec;
                bodyStart = DefaultSuccessKeywords.Length;
            }
            else if (s.StartsWith(DefaultFailureKeywords, StringComparison.OrdinalIgnoreCase))
            {
                result = MesResult.Err;
                bodyStart = DefaultFailureKeywords.Length;
            }
            else
            {
                return null;
            }

            if (bodyStart < s.Length && s[bodyStart] == '@') bodyStart++;
            if (bodyStart < s.Length && (s[bodyStart] == 'X' || s[bodyStart] == 'x')) bodyStart++;

            string body = s.Substring(bodyStart);

            MesReply reply = new MesReply();
            reply.Result = result;
            reply.RawText = s;

            // body 形如 "1351&0003:OK" 或 "1351&4107_1:OK"（_1 是出工位号的一部分，保留）
            int amp = body.IndexOf('&');
            if (amp <= 0) return reply;

            string rest = body.Substring(amp + 1);
            int colon = rest.IndexOf(':');
            string stationPart = colon >= 0 ? rest.Substring(0, colon) : rest;

            reply.CarrierId = body.Substring(0, amp).Trim();
            reply.StationId = stationPart.Trim();
            return reply;
        }

        /// <summary>文本里是否包含任一关键字（分号/逗号分隔，大小写不敏感）。</summary>
        private static bool ContainsAny(string text, string keywords)
        {
            if (string.IsNullOrEmpty(keywords)) return false;

            string[] parts = SettingEnums.ParseList(keywords);
            for (int i = 0; i < parts.Length; i++)
            {
                if (text.IndexOf(parts[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>找第一个 CR 或 LF；CRLF 时把 LF 一起算进去。</summary>
        private static bool FindCrOrLf(List<byte> buffer, out int cut, out int skip)
        {
            cut = -1;
            skip = 1;

            for (int i = 0; i < buffer.Count; i++)
            {
                byte b = buffer[i];
                if (b == (byte)'\n')
                {
                    cut = i;
                    return true;
                }
                if (b == (byte)'\r')
                {
                    cut = i;
                    skip = (i + 1 < buffer.Count && buffer[i + 1] == (byte)'\n') ? 2 : 1;
                    return true;
                }
            }
            return false;
        }

        /// <summary>字节序列查找（任意行结束符用）。</summary>
        private static int IndexOfBytes(List<byte> buffer, byte[] pattern)
        {
            if (pattern == null || pattern.Length == 0 || buffer.Count < pattern.Length) return -1;

            for (int i = 0; i <= buffer.Count - pattern.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < pattern.Length; j++)
                {
                    if (buffer[i + j] != pattern[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }
    }

    /// <summary>下行应答的判定结果。</summary>
    public class MesReply
    {
        /// <summary>REC / ERR。</summary>
        public MesResult Result { get; set; }

        /// <summary>应答里回显的载体号（可能为空——应答结构不符或没开回显校验时）。</summary>
        public string CarrierId { get; set; }

        /// <summary>应答里回显的工位号。</summary>
        public string StationId { get; set; }

        /// <summary>原始应答文本（诊断页展示）。</summary>
        public string RawText { get; set; }

        public override string ToString()
        {
            return RawText ?? (Result + " " + CarrierId + "&" + StationId);
        }
    }
}
