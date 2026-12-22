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
    /// <c>@X{carrier}&amp;{station}:OK</c>（例 <c>@X0028&amp;4106_1:OK</c>：盘子号 + 工位号 + 固定 OK）。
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
    /// 【为什么同时支持有换行 / 无换行】旧线抓包实测（2026-12-21）：
    /// 旧版程序发出的业务帧与 <c>ALIVE</c> 都不带 <c>\r\n</c>，服务端回的 19 字节应答
    /// 用空格填充到定长、也不带换行。配置 <see cref="MesSettings.LineEnding"/> 留空时
    /// 走无换行分帧：按 <c>REC</c> / <c>ERR</c> 应答头、19 字节空填充边界与下一条起始切帧，
    /// 残缺尾帧由调用方静默冲刷；配置了换行符时仍按 CR/LF 流式分帧兼容按行读的服务器。
    /// </para>
    /// </summary>
    public static class MesMessageCodec
    {
        /// <summary>默认行结束符（留空 = 不追加换行，与旧线现场程序实测字节一致）。</summary>
        public const string DefaultLineEnding = "";

        /// <summary>默认保活报文（旧线抓包实测：每秒一条 5 字节 <c>ALIVE</c>，不带换行）。</summary>
        public const string DefaultAliveText = "ALIVE";

        /// <summary>服务端建连欢迎语（旧线抓包实测为 16 字节裸文本，可能与首条应答粘连）。</summary>
        public const string ConnectSuccessBanner = "Connect Success!";

        /// <summary>旧线服务端应答定长（末尾空格补齐到 19 字节，无换行）。</summary>
        public const int LegacyReplyWidth = 19;

        /// <summary>
        /// 默认上行模板：盘子号 + 工位号 + 固定 <c>OK</c>（客户确认口径，例
        /// <c>@X0028&amp;4106_1:OK</c>：<c>0028</c> 是盘子号、<c>4106_1</c> 是 6 号站出站读点，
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
        /// <param name="lineEnding">行结束符（已解析成真实字符）。空 = 按无换行应答结构分帧</param>
        /// <returns>切出的行（已剥欢迎语并 Trim，空行已剔除）</returns>
        public static List<string> ExtractLines(List<byte> buffer, string lineEnding)
        {
            return ExtractLines(buffer, lineEnding, Encoding.ASCII);
        }

        /// <summary>
        /// 从字节缓冲里切出所有完整行（按指定文本编码解码）。
        /// </summary>
        /// <param name="buffer">累积缓冲（会被修改）</param>
        /// <param name="lineEnding">行结束符（已解析成真实字符）。空 = 按无换行应答结构分帧</param>
        /// <param name="encoding">行内容的文本编码（GBK 服务器必须传 GBK，否则中文应答乱码）</param>
        public static List<string> ExtractLines(List<byte> buffer, string lineEnding, Encoding encoding)
        {
            List<string> lines = new List<string>();
            if (buffer == null || buffer.Count == 0) return lines;

            Encoding encoder = encoding ?? Encoding.ASCII;

            // 配置留空（现场旧线实测口径：业务帧 / ALIVE / 回包都不带换行）：
            // 走 REC/ERR 头 + 旧线 19 字节空填充 + 粘包边界分帧，兼容带换行的回包时段。
            if (string.IsNullOrEmpty(lineEnding))
                return ExtractLinesNoEnding(buffer, encoder, false);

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

                string line = StripBanner(encoder.GetString(buffer.GetRange(0, cut).ToArray())).Trim();
                buffer.RemoveRange(0, cut + skip);
                if (line.Length > 0) lines.Add(line);
            }

            return lines;
        }

        /// <summary>
        /// 静默 / 断开时冲刷无换行缓冲里的残帧（旧线无换行的短应答、被截断的一条）。
        /// 正常有完整边界的数据由 <see cref="ExtractLines"/> 切走，这里只处理剩下的最后一段。
        /// </summary>
        public static List<string> FlushPending(List<byte> buffer, Encoding encoding)
        {
            if (buffer == null || buffer.Count == 0) return new List<string>();
            return ExtractLinesNoEnding(buffer, encoding ?? Encoding.ASCII, true);
        }

        /// <summary>
        /// 剥离服务端建连欢迎语 <c>Connect Success!</c>（可重复出现，大小写不敏感）。
        /// 12-21 现场日志实测欢迎语会与首条 ERR 应答粘成
        /// <c>Connect Success!ERR@X1872&amp;0016:OK</c>，不剥离会污染应答原文与回显解析。
        /// </summary>
        public static string StripBanner(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

            string s = text.Trim();
            while (s.StartsWith(ConnectSuccessBanner, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(ConnectSuccessBanner.Length).TrimStart();
            return s;
        }

        /// <summary>无行结束符分帧：REC/ERR 起点、下一条起点、19 字节空格填充定长、静默冲刷。</summary>
        private static List<string> ExtractLinesNoEnding(List<byte> buffer, Encoding encoding, bool flush)
        {
            List<string> lines = new List<string>();
            if (buffer == null || buffer.Count == 0) return lines;

            // 防御：长时间收不到可识别边界时不要无限攒内存
            if (buffer.Count > 65536) buffer.Clear();

            while (buffer.Count > 0)
            {
                // 1. 去掉前导空白（旧线应答以空格补齐到 19 字节，连续记录之间会夹空格/换行）
                int lead = 0;
                while (lead < buffer.Count && IsAsciiSpace(buffer[lead])) lead++;
                if (lead > 0) buffer.RemoveRange(0, lead);
                if (buffer.Count == 0) break;

                // 2. 剥离欢迎语（可能单独到达，也可能与首条应答粘连）
                int banner = MatchConnectBanner(buffer);
                if (banner == 2)
                {
                    buffer.RemoveRange(0, ConnectSuccessBanner.Length);
                    continue;
                }
                if (banner == 1)
                {
                    // 只收到欢迎语前几个字节：等后续；静默冲刷时说明没有可读应答，丢弃
                    if (flush) buffer.Clear();
                    break;
                }

                // 3. 回包带 CR/LF（服务端某些时段 / 配置兼容）：按行切一行
                int crlfSkip;
                int crlfCut = FindCrLf(buffer, out crlfSkip);
                if (crlfCut >= 0)
                {
                    AddDecodedLine(lines, encoding, buffer.GetRange(0, crlfCut).ToArray());
                    buffer.RemoveRange(0, crlfCut + crlfSkip);
                    continue;
                }

                // 4. 找 REC / ERR 应答头；前面是残片或噪声就丢掉
                int start = FindReplyStart(buffer, 0);
                if (start < 0)
                {
                    // 没有关键字头（自定义格式整段文本）：静默时整段吐一行，否则等后续
                    if (flush)
                    {
                        AddDecodedLine(lines, encoding, buffer.ToArray());
                        buffer.Clear();
                    }
                    break;
                }
                if (start > 0)
                {
                    buffer.RemoveRange(0, start);
                }

                // 5. 粘包：下一条 REC/ERR 头之前的字节就是当前这条完整应答
                int next = FindReplyStart(buffer, 3);
                if (next > 0)
                {
                    AddDecodedLine(lines, encoding, buffer.GetRange(0, next).ToArray());
                    buffer.RemoveRange(0, next);
                    continue;
                }

                // 6. 旧线服务端固定补空格到 19 字节（ERR@X1871&0013:OK␠␠）：
                //    到第 19 字节且是空格填充就能立刻切出，不必等下一条或静默
                if (buffer.Count >= LegacyReplyWidth && buffer[LegacyReplyWidth - 1] == (byte)' ')
                {
                    AddDecodedLine(lines, encoding, buffer.GetRange(0, LegacyReplyWidth).ToArray());
                    buffer.RemoveRange(0, LegacyReplyWidth);
                    continue;
                }

                // 7. 无填充短应答 / 长工位号：等后续字节；静默/断开时冲刷整段
                if (flush)
                {
                    AddDecodedLine(lines, encoding, buffer.ToArray());
                    buffer.Clear();
                }
                break;
            }

            return lines;
        }

        private static void AddDecodedLine(List<string> lines, Encoding encoding, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            string line = StripBanner(encoding.GetString(bytes)).Trim();
            if (line.Length > 0) lines.Add(line);
        }

        private static bool IsAsciiSpace(byte b)
        {
            return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';
        }

        /// <summary>找第一个 CR 或 LF；CRLF 时把 LF 一起算进去。</summary>
        private static int FindCrLf(List<byte> buffer, out int skip)
        {
            skip = 1;
            for (int i = 0; i < buffer.Count; i++)
            {
                byte b = buffer[i];
                if (b == (byte)'\n') return i;
                if (b == (byte)'\r')
                {
                    skip = (i + 1 < buffer.Count && buffer[i + 1] == (byte)'\n') ? 2 : 1;
                    return i;
                }
            }
            return -1;
        }

        /// <summary>找下一个 REC / ERR 应答头位置；找不到返回 -1。</summary>
        private static int FindReplyStart(List<byte> buffer, int from)
        {
            if (buffer == null) return -1;
            int start = Math.Max(0, from);
            for (int i = start; i + 2 < buffer.Count; i++)
            {
                if (MatchAscii(buffer, i, "REC") || MatchAscii(buffer, i, "ERR")) return i;
            }
            return -1;
        }

        /// <summary>缓冲开头是否匹配欢迎语：0 = 不匹配，1 = 只到了前缀一半（等后续），2 = 完整匹配。</summary>
        private static int MatchConnectBanner(List<byte> buffer)
        {
            string banner = ConnectSuccessBanner;
            int count = Math.Min(buffer.Count, banner.Length);
            for (int i = 0; i < count; i++)
            {
                byte b = buffer[i];
                if (b >= (byte)'a' && b <= (byte)'z') b = (byte)(b - 32);
                byte want = (byte)banner[i];
                if (want >= (byte)'a' && want <= (byte)'z') want = (byte)(want - 32);
                if (b != want) return 0;
            }
            return buffer.Count >= banner.Length ? 2 : 1;
        }

        private static bool MatchAscii(List<byte> buffer, int offset, string text)
        {
            if (offset < 0 || offset + text.Length > buffer.Count) return false;
            for (int i = 0; i < text.Length; i++)
            {
                byte b = buffer[offset + i];
                if (b >= (byte)'a' && b <= (byte)'z') b = (byte)(b - 32);
                byte want = (byte)text[i];
                if (want >= (byte)'a' && want <= (byte)'z') want = (byte)(want - 32);
                if (b != want) return false;
            }
            return true;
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
            line = StripBanner(line ?? "");
            if (line.Length == 0) return null;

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
                    // 工位号可能互为前缀（4101 与出站 4101_1），子串包含会把 4101_1 的应答误认成 4101 的。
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

            // 先剥服务端欢迎语（旧线 / 12-21 日志实测会与首条 ERR 粘连），再按老格式 / 关键字粗判。
            string s = StripBanner(line);
            if (string.IsNullOrEmpty(s)) return null;

            MesReply echo = ParseEcho(s.TrimEnd());
            return echo != null
                ? echo
                : ClassifyKeywords(s, settings);
        }

        /// <summary>
        /// 只按关键字判定：先看失败关键字（宁可把歧义应答当失败，让人去看），再看成功关键字；
        /// 成功关键字没配时"有应答即成功"。两个都没命中返回 null（不猜测）。
        /// </summary>
        private static MesReply ClassifyKeywords(string line, MesSettings settings)
        {
            if (string.IsNullOrWhiteSpace(line) || settings == null) return null;

            string s = StripBanner(line).Trim();
            if (s.Length == 0) return null;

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
        /// 解析下行报文 <c>REC@X1351&amp;4101:OK</c> / <c>ERR@X1351&amp;4106_1:OK</c>（工位号可带 <c>_1</c> 出站后缀），
        /// 前缀大小写不敏感。前缀认不出时返回 null。
        /// 工位号原样返回（<c>_1</c> 是出工位号后缀，不是重发后缀，不能裁掉）。
        /// </summary>
        public static MesReply ParseEcho(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            string s = StripBanner(line).TrimEnd();
            if (s.Length == 0) return null;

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

            // body 形如 "1351&4101:OK" 或 "1351&4106_1:OK"（_1 是出站工位号的一部分，保留）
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
