using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>一条探针变体的结局。</summary>
    public enum MesProbeOutcome
    {
        /// <summary>还没跑。</summary>
        Pending = 0,

        /// <summary>收到服务器回包（任何内容都算，判定由人看）。</summary>
        ReplyReceived,

        /// <summary>对端正常关闭（FIN，Read 返回 0），没有任何字节。</summary>
        ClosedFin,

        /// <summary>连接被重置（RST / 10054），没有任何字节。</summary>
        ClosedRst,

        /// <summary>读超时：连接还活着，只是一直没数据。</summary>
        Timeout,

        /// <summary>连接都没建立起来。</summary>
        ConnectFailed,

        /// <summary>其它异常。</summary>
        Error,

        /// <summary>本轮跳过（前面的对照已经证明链路不通，没必要再打）。</summary>
        Skipped
    }

    /// <summary>
    /// 一条探针变体：发什么、叫什么、为什么测它。
    /// </summary>
    public sealed class MesProbeVariant
    {
        /// <summary>稳定标识（界面按它更新行，永不翻译）。</summary>
        public string Key { get; set; }

        /// <summary>序号（"0"~"6"）。</summary>
        public string IndexText { get; set; }

        /// <summary>短名（表格第一列，如「生产实际」）。</summary>
        public string Title { get; set; }

        /// <summary>这一组想验证什么（表格里悬停看）。</summary>
        public string Purpose { get; set; }

        /// <summary>
        /// 实际发送的字节。<c>null</c> = 只连接不发送（对照组）。
        /// </summary>
        public byte[] Payload { get; set; }

        /// <summary>报文可读形式（换行显示成字面 \r\n）。</summary>
        public string PayloadText { get; set; }
    }

    /// <summary>一条探针变体的执行结果。</summary>
    public sealed class MesProbeResult
    {
        public string Key { get; set; }
        public MesProbeOutcome Outcome { get; set; }

        /// <summary>连接耗时（ms）。</summary>
        public long ConnectElapsedMs { get; set; }

        /// <summary>从发完到拿到结局的耗时（ms）；对照组是连接建立后等待的时长。</summary>
        public long ElapsedMs { get; set; }

        /// <summary>收到的文本（按 ASCII 解，够看 REC/ERR）。</summary>
        public string ReceivedText { get; set; }

        /// <summary>收到的原始字节。</summary>
        public byte[] ReceivedBytes { get; set; }

        /// <summary>
        /// 是否真的把 <see cref="MesProbeVariant.Payload"/> 写进了网络流。
        /// 对照组 / 连接失败 / 发送失败 / 被短路跳过的组一律为 false——
        /// 报文流只按这个标志记"发送"帧，避免把没发出去的报文画成已发送
        /// （2026-12-18 现场事故：Skipped 组也发布了假"发送"帧）。
        /// </summary>
        public bool Sent { get; set; }

        /// <summary>给人看的一句话说明（断开方式、异常文本等）。</summary>
        public string Detail { get; set; }
    }

    /// <summary>
    /// MES 上报报文「对照实验」探针。
    ///
    /// <para>
    /// 【它解决什么问题】现场「一上报就断开」时，光看结论分不清三种情况：
    /// ① 报文格式不被接受；② 6001 端口上根本不是 MES 应用；③ 本机连接被策略拒绝。
    /// 三者表现都是"没有回包"，但处置完全不同。这个探针用<b>只连接不发送</b>的对照组
    /// 把①和②③分开，再用几种候选报文格式轮着打，看哪种能拿到回包。
    /// </para>
    ///
    /// <para>
    /// 【为什么必须独立连接，不能复用生产 MesClient】探针会故意发送<b>不符合约定</b>的报文
    /// （试探格式边界）。这类字节一旦混进生产连接，会污染在途事务、可能让 MES 主动断开，
    /// 直接影响正在跑的产线采集。所以这里不遵守「优先复用生产连接」那条原则——
    /// 那条原则适用于"验证生产链路是否可用"，而这里做的是"故意打非法帧看反应"，性质相反。
    /// 组帧口径（编码、行结束符）仍走 <see cref="Domain.Protocols.MesMessageCodec"/>，
    /// 保证第 1 组发出去的字节与生产完全一致。
    /// </para>
    ///
    /// <para>
    /// 【结局为什么要分 FIN / RST】这是本探针最核心的判据：
    /// <list type="bullet">
    /// <item><b>FIN</b>（Read 返回 0）= 对端应用层主动 <c>close()</c>，
    /// 典型是"解析失败，不回包，关掉"——说明报文格式问题；</item>
    /// <item><b>RST</b>（10054）= 连接被重置，典型是进程崩溃、<c>SO_LINGER=0</c> 强制 abort、
    /// 或对端根本不是那个应用——说明链路/端口问题；</item>
    /// <item><b>超时</b> = 连接活着但对方不说话，典型是"要等更多数据"或协议不匹配。</item>
    /// </list>
    /// 三者混在一起报"无回包"就没法定位，所以必须分开。
    /// </para>
    ///
    /// <para>【线程】阻塞调用，界面放后台线程；不抛异常，所有失败都落到 <see cref="MesProbeResult"/>。</para>
    /// </summary>
    public static class MesProbeRunner
    {
        /// <summary>对照组 Key（只连接不发送）。</summary>
        public const string KeyControl = "control";

        /// <summary>
        /// 默认变体清单。
        ///
        /// <para>
        /// 【为什么是这 7 组】第 0 组是对照组，用来分开"链路问题"与"报文问题"；
        /// 第 1 组是生产<b>真正发出去的字节</b>（基准，用来复现现场现象）；
        /// 第 2/3/6 组验证「工位号要不要 <c>_1</c> 出站后缀」（同站次读点为 41XX_1）；
        /// 第 4/5 组验证行结束符。
        /// </para>
        /// <para>
        /// 【2026-12-22 新口径】产线前缀 41 + 站号：进站读点 4101，出站读点 4101_1；
        /// 单读点站（7/10 号站）直接 4107/4110 无后缀。第 2/6 组一律按基础站号拼 <c>_1</c>，
        /// 即使当前 station 本身已带后缀也不会拼出非法的 <c>4101_1_1</c>。
        /// </para>
        /// </summary>
        public static List<MesProbeVariant> BuildDefaultVariants(string carrier, string station, string lineEnding)
        {
            string c = string.IsNullOrWhiteSpace(carrier) ? "0028" : carrier.Trim();
            string s = string.IsNullOrWhiteSpace(station) ? "4101" : station.Trim();
            string baseStation = StationIdFormat.BaseOf(s);
            string ending = lineEnding ?? MesMessageCodec.DefaultLineEnding;

            List<MesProbeVariant> list = new List<MesProbeVariant>(8);

            // 0 —— 对照组
            list.Add(new MesProbeVariant
            {
                Key = KeyControl,
                IndexText = "0",
                Title = LocCore.T("只连接不发送"),
                Purpose = LocCore.T("对照组。若这一组也连不上或一连接就被重置，说明链路或服务端拒绝连接，与报文格式无关（查 IP/端口/端口映射/防火墙，并确认没有别的客户端占线）。"),
                Payload = null,
                PayloadText = LocCore.T("（不发送任何字节）")
            });

            // 1 —— 生产实际
            Add(list, "1", LocCore.T("生产实际报文"), c + "&" + s + ":OK", ending,
                LocCore.T("与程序当前真正发出去的字节完全一致（用来复现现场现象）。"));

            // 2 —— 工位号带 _1
            Add(list, "2", LocCore.T("工位号加 _1"), c + "&" + baseStation + "_1:OK", ending,
                LocCore.T("客户确认口径：_1 为出工位后缀（如 4101_1）。验证 MES 是否要求这个后缀。"));

            // 3 —— 客户确认原例
            Add(list, "3", LocCore.T("客户确认原例"), "0028&4106_1:OK", ending,
                LocCore.T("直接用客户确认的新口径原例字节（0028&4106_1），验证这一帧在别处能通。"));

            // 4 —— 只 LF
            Add(list, "4", LocCore.T("仅 LF 结尾"), c + "&" + s + ":OK", "\n",
                LocCore.T("行结束符若是 LF（0A）而非 CRLF（0D 0A），按行解析的服务会一直等不到完整行。"));

            // 5 —— 不带行结束符
            Add(list, "5", LocCore.T("不带行结束符"), c + "&" + s + ":OK", "",
                LocCore.T("验证服务是否要求必须带换行。不带换行时多数按行读的服务不会立刻处理。"));

            // 6 —— 4 位补零 + _1
            Add(list, "6", LocCore.T("4 位补零 + _1"), "0028&" + baseStation + "_1:OK", ending,
                LocCore.T("同时满足「盘子号 4 位」与「工位号带 _1」，覆盖两个口径差异。"));

            return list;
        }

        private static void Add(List<MesProbeVariant> list, string index, string title,
            string body, string ending, string purpose)
        {
            string text = "@X" + body + ending;
            list.Add(new MesProbeVariant
            {
                Key = "v" + index,
                IndexText = index,
                Title = title,
                Purpose = purpose,
                Payload = Encoding.ASCII.GetBytes(text),
                PayloadText = TextTemplateLineEnding(text)
            });
        }

        /// <summary>把换行显示成字面 <c>\r\n</c>，让人看得见尾部到底有没有换行。</summary>
        private static string TextTemplateLineEnding(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("\r", "\\r").Replace("\n", "\\n");
        }

        /// <summary>
        /// 跑完整个变体清单。
        ///
        /// <para>
        /// 【短路规则】对照组就失败（连不上 / 被 RST）时，后面全部标 <see cref="MesProbeOutcome.Skipped"/>：
        /// 链路都不通，再打 6 种报文只会让现场更难读，而且等于对着别人的服务刷包。
        /// </para>
        /// </summary>
        /// <param name="host">目标 IP 或主机名</param>
        /// <param name="port">目标端口</param>
        /// <param name="variants">变体清单</param>
        /// <param name="connectTimeoutMs">每次连接超时</param>
        /// <param name="replyTimeoutMs">每次等待回包超时</param>
        /// <param name="onStep">每跑完一组回调一次（可在后台线程触发，界面自行封送）</param>
        public static List<MesProbeResult> RunAll(string host, int port, IList<MesProbeVariant> variants,
            int connectTimeoutMs, int replyTimeoutMs, Action<MesProbeResult> onStep)
        {
            List<MesProbeResult> results = new List<MesProbeResult>();
            if (variants == null) return results;

            bool linkDead = false;

            for (int i = 0; i < variants.Count; i++)
            {
                MesProbeVariant v = variants[i];
                if (v == null) continue;

                MesProbeResult r;

                if (linkDead)
                {
                    r = new MesProbeResult
                    {
                        Key = v.Key,
                        Outcome = MesProbeOutcome.Skipped,
                        Detail = LocCore.T("对照组已证明链路不通，跳过（不必再打）")
                    };
                }
                else
                {
                    r = RunOne(host, port, v, connectTimeoutMs, replyTimeoutMs);

                    // 对照组：连不上 / 被重置 → 后面的没有意义
                    if (string.Equals(v.Key, KeyControl, StringComparison.Ordinal)
                        && (r.Outcome == MesProbeOutcome.ConnectFailed
                            || r.Outcome == MesProbeOutcome.ClosedRst))
                    {
                        linkDead = true;
                    }
                }

                results.Add(r);

                if (onStep != null)
                {
                    try { onStep(r); } catch { }
                }

                // 组间留间隔：避免被对端当成扫描，也让 MES 的日志能分辨。
                // 被短路跳过的组没有发出任何字节，不必再空等。
                if (r.Outcome != MesProbeOutcome.Skipped)
                {
                    try { Thread.Sleep(200); } catch { }
                }
            }

            return results;
        }

        /// <summary>
        /// 跑一条变体。不抛异常。
        /// </summary>
        public static MesProbeResult RunOne(string host, int port, MesProbeVariant variant,
            int connectTimeoutMs, int replyTimeoutMs)
        {
            MesProbeResult result = new MesProbeResult();
            if (variant == null) return result;

            result.Key = variant.Key;

            if (string.IsNullOrWhiteSpace(host))
            {
                result.Outcome = MesProbeOutcome.ConnectFailed;
                result.Detail = LocCore.T("目标 IP 为空");
                return result;
            }
            if (port < 1 || port > 65535)
            {
                result.Outcome = MesProbeOutcome.ConnectFailed;
                result.Detail = LocCore.T("端口不在 1~65535 范围内");
                return result;
            }

            TcpClient tcp = new TcpClient();
            try
            {
                tcp.NoDelay = true;

                // ---- 连接 ----
                Stopwatch swConnect = Stopwatch.StartNew();
                string connectError;
                bool connected = TimeoutConnector.TryConnect(tcp, host.Trim(), port,
                    Math.Max(300, connectTimeoutMs), out connectError);
                swConnect.Stop();
                result.ConnectElapsedMs = swConnect.ElapsedMilliseconds;

                if (!connected)
                {
                    result.Outcome = MesProbeOutcome.ConnectFailed;
                    result.Detail = LocCore.F("连接失败：{0}（{1} ms）",
                        connectError ?? LocCore.T("未知原因"), result.ConnectElapsedMs);
                    return result;
                }

                NetworkStream stream = tcp.GetStream();

                // ---- 发送（对照组跳过） ----
                if (variant.Payload != null && variant.Payload.Length > 0)
                {
                    try
                    {
                        stream.WriteTimeout = Math.Max(500, connectTimeoutMs);
                        stream.Write(variant.Payload, 0, variant.Payload.Length);
                        stream.Flush();
                        result.Sent = true;
                    }
                    catch (Exception ex)
                    {
                        result.Outcome = MesProbeOutcome.Error;
                        result.Detail = LocCore.F("发送失败：{0}", ex.Message);
                        return result;
                    }
                }

                // ---- 等结局 ----
                Stopwatch swReply = Stopwatch.StartNew();
                try { stream.ReadTimeout = 200; } catch { }

                byte[] chunk = new byte[4096];
                List<byte> received = new List<byte>();
                long firstByteMs = -1;

                while (true)
                {
                    long elapsed = swReply.ElapsedMilliseconds;

                    // 收到数据后 350ms 没有新字节视为回包结束（有些服务器不带换行）
                    if (received.Count > 0 && elapsed >= 350) break;
                    if (elapsed >= Math.Max(300, replyTimeoutMs)) break;

                    int n;
                    try
                    {
                        n = stream.Read(chunk, 0, chunk.Length);
                    }
                    catch (IOException ex)
                    {
                        if (LinkErrors.IsReadTimeout(ex)) continue;

                        SocketException se = ex.InnerException as SocketException;
                        if (se != null && se.SocketErrorCode == SocketError.ConnectionReset)
                        {
                            swReply.Stop();
                            result.Outcome = MesProbeOutcome.ClosedRst;
                            result.ElapsedMs = received.Count > 0 ? firstByteMs : swReply.ElapsedMilliseconds;
                            result.Detail = received.Count > 0
                                ? LocCore.F("连接被重置（RST / 10054），重置前收到 {0} 字节", received.Count)
                                : LocCore.T("连接被重置（RST / 10054），零字节");
                            result.ReceivedBytes = received.ToArray();
                            if (received.Count > 0) result.ReceivedText = Encoding.ASCII.GetString(result.ReceivedBytes);
                            return result;
                        }

                        swReply.Stop();
                        result.Outcome = MesProbeOutcome.Error;
                        result.ElapsedMs = swReply.ElapsedMilliseconds;
                        result.Detail = LocCore.F("接收失败：{0}", ex.Message);
                        result.ReceivedBytes = received.ToArray();
                        return result;
                    }
                    catch (Exception ex)
                    {
                        swReply.Stop();
                        result.Outcome = MesProbeOutcome.Error;
                        result.ElapsedMs = swReply.ElapsedMilliseconds;
                        result.Detail = LocCore.F("接收异常：{0}", ex.Message);
                        result.ReceivedBytes = received.ToArray();
                        return result;
                    }

                    if (n == 0)
                    {
                        // Read 返回 0 = 对端正常关闭（FIN）
                        swReply.Stop();
                        result.ElapsedMs = received.Count > 0 ? firstByteMs : swReply.ElapsedMilliseconds;
                        result.ReceivedBytes = received.ToArray();
                        if (received.Count > 0)
                        {
                            result.ReceivedText = Encoding.ASCII.GetString(result.ReceivedBytes);
                            result.Outcome = MesProbeOutcome.ReplyReceived;
                            result.Detail = LocCore.F("收到 {0} 字节后对端关闭（FIN）", received.Count);
                        }
                        else
                        {
                            result.Outcome = MesProbeOutcome.ClosedFin;
                            result.Detail = LocCore.T("对端正常关闭（FIN），零字节——典型是解析失败后主动 close()");
                        }
                        return result;
                    }

                    long now = swReply.ElapsedMilliseconds;
                    if (firstByteMs < 0) firstByteMs = now;
                    for (int i = 0; i < n; i++) received.Add(chunk[i]);
                    if (received.Count > 65536) break;
                }

                swReply.Stop();
                result.ElapsedMs = firstByteMs >= 0 ? firstByteMs : swReply.ElapsedMilliseconds;
                result.ReceivedBytes = received.ToArray();

                if (received.Count > 0)
                {
                    result.ReceivedText = Encoding.ASCII.GetString(result.ReceivedBytes);
                    result.Outcome = MesProbeOutcome.ReplyReceived;
                    result.Detail = LocCore.F("收到 {0} 字节", received.Count);
                }
                else
                {
                    result.Outcome = MesProbeOutcome.Timeout;
                    object waitMs = Math.Max(300, replyTimeoutMs);
                    result.Detail = variant.Payload == null
                        ? LocCore.F("{0} ms 内没有任何字节，连接仍保持（对照组：证明服务接受连接但不会主动发数据）", waitMs)
                        : LocCore.F("{0} ms 内没有任何字节，连接仍保持", waitMs);
                }

                return result;
            }
            catch (Exception ex)
            {
                result.Outcome = MesProbeOutcome.Error;
                result.Detail = LocCore.F("异常：{0}", ex.Message);
                return result;
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        /// <summary>
        /// 根据整轮结果给一句结论 + 下一步。
        ///
        /// <para>
        /// 【判据只看结构化字段，不看文案】分支判断一律用 <see cref="MesProbeOutcome"/>，
        /// 中文说明只给人看（对照 AGENTS.md：文案会改，枚举不会）。
        /// </para>
        /// </summary>
        /// <param name="results">整轮结果</param>
        /// <param name="tone">结论语气：Ok / Warn / Ng / Info / Plain</param>
        /// <param name="nextAction">下一步建议（空 = 不显示）</param>
        public static string BuildConclusion(IList<MesProbeResult> results, out string tone, out string nextAction)
        {
            tone = "Plain";
            nextAction = "";

            if (results == null || results.Count == 0)
            {
                nextAction = "";
                return LocCore.T("还没开始：点「报文对照诊断」会按 7 种格式依次打一遍。");
            }

            MesProbeResult control = null;
            MesProbeResult production = null;
            MesProbeResult firstReply = null;
            int replied = 0;
            int rst = 0;
            int fin = 0;
            int timeout = 0;

            for (int i = 0; i < results.Count; i++)
            {
                MesProbeResult r = results[i];
                if (r == null) continue;

                if (string.Equals(r.Key, KeyControl, StringComparison.Ordinal)) control = r;
                if (string.Equals(r.Key, "v1", StringComparison.Ordinal)) production = r;

                switch (r.Outcome)
                {
                    case MesProbeOutcome.ReplyReceived:
                        replied++;
                        if (firstReply == null && !string.Equals(r.Key, KeyControl, StringComparison.Ordinal))
                            firstReply = r;
                        break;
                    case MesProbeOutcome.ClosedRst: rst++; break;
                    case MesProbeOutcome.ClosedFin: fin++; break;
                    case MesProbeOutcome.Timeout: timeout++; break;
                }
            }

            // ① 有任一变体拿到回包 → 找到可用格式了
            if (firstReply != null)
            {
                tone = "Ok";
                nextAction = LocCore.T("把这一组的格式对应到「通用配置 → MES 对接」的模板与工位号设置，再回生产验证。");
                return LocCore.F("找到能收到回包的格式了：第 {0} 组，服务器回了 {1}。",
                    IndexOf(results, firstReply),
                    string.IsNullOrWhiteSpace(firstReply.ReceivedText) ? LocCore.T("（空）") : firstReply.ReceivedText.Trim());
            }

            // ② 对照组就失败 → 链路问题，与报文无关
            if (control != null
                && (control.Outcome == MesProbeOutcome.ConnectFailed || control.Outcome == MesProbeOutcome.ClosedRst))
            {
                tone = "Ng";
                if (control.Outcome == MesProbeOutcome.ConnectFailed)
                {
                    nextAction = LocCore.T("核对 IP / 端口是否正确、MES 服务是否在跑、本机与 MES 是否同网段可路由。");
                    return LocCore.F("连都连不上（{0}）。这一组没发任何字节，所以与报文格式无关。", control.Detail);
                }

                nextAction = LocCore.T("确认没有其他程序或旧连接占用 6001 后重测；同时让 MES 工程师核对服务端日志（是否限制单连接、是否拒绝本机连接、是否有端口映射或防火墙策略）。");
                return LocCore.F("只连接、一字节未发就被重置（{0}）——服务端没有接受这次连接（可能是单连接限制、已有别的客户端占用，或对本机的策略限制），尚未验证报文格式；请确认没有其他程序或旧连接占用 6001 后重测。", control.Detail);
            }

            // ③ 对照组活着，一发送就断 → 确认是报文问题
            if (control != null && control.Outcome == MesProbeOutcome.Timeout && (fin > 0 || rst > 0))
            {
                tone = "Warn";
                nextAction = LocCore.T("把本报告发给 MES 工程师核对报文口径（前后缀、工位号后缀、行结束符、编码）。");
                return LocCore.T("对照证明链路是通的（不发送时连接能保持），但 7 种报文格式全都被断开——确认是报文格式不被接受，需要 MES 侧给出准确的报文样例。");
            }

            // ④ 全部超时 → 服务收下了但一个字不回
            if (control != null && control.Outcome == MesProbeOutcome.Timeout && timeout == results.Count)
            {
                tone = "Warn";
                nextAction = LocCore.T("让 MES 工程师确认该端口是否需要「先发注册/心跳帧」才处理业务报文。");
                return LocCore.T("所有格式都超时无回包，但连接都保持住了——服务接受了字节却不回应，可能要求先建立会话或发别的握手帧。");
            }

            tone = "Warn";
            nextAction = LocCore.T("把整张表复制给 MES 工程师或开发者。");
            return LocCore.T("结果不明确，请复制整张对照表发出去排查。");
        }

        private static string IndexOf(IList<MesProbeResult> results, MesProbeResult target)
        {
            for (int i = 0; i < results.Count; i++)
            {
                if (ReferenceEquals(results[i], target)) return i.ToString();
            }
            return "?";
        }

        /// <summary>结局的中文名（界面胶囊用）。</summary>
        public static string OutcomeText(MesProbeOutcome outcome)
        {
            switch (outcome)
            {
                case MesProbeOutcome.ReplyReceived: return LocCore.T("有回包");
                case MesProbeOutcome.ClosedFin: return LocCore.T("断开·FIN");
                case MesProbeOutcome.ClosedRst: return LocCore.T("重置·RST");
                case MesProbeOutcome.Timeout: return LocCore.T("超时无回");
                case MesProbeOutcome.ConnectFailed: return LocCore.T("连不上");
                case MesProbeOutcome.Error: return LocCore.T("异常");
                case MesProbeOutcome.Skipped: return LocCore.T("跳过");
                default: return LocCore.T("待测");
            }
        }

        /// <summary>结局的语气（喂给 ChipPresenter 的 Tone）。</summary>
        public static string OutcomeTone(MesProbeOutcome outcome)
        {
            switch (outcome)
            {
                case MesProbeOutcome.ReplyReceived: return "Ok";
                case MesProbeOutcome.ClosedFin: return "Warn";
                case MesProbeOutcome.ClosedRst: return "Ng";
                case MesProbeOutcome.ConnectFailed: return "Ng";
                case MesProbeOutcome.Error: return "Ng";
                case MesProbeOutcome.Timeout: return "Warn";
                default: return "Plain";
            }
        }

        /// <summary>结局图标（只用项目已验证过的字符，避免缺字形画方框）。</summary>
        public static string OutcomeIcon(MesProbeOutcome outcome)
        {
            switch (outcome)
            {
                case MesProbeOutcome.ReplyReceived: return "✓";
                case MesProbeOutcome.ClosedFin: return "⚠";
                case MesProbeOutcome.ClosedRst: return "✕";
                case MesProbeOutcome.ConnectFailed: return "✕";
                case MesProbeOutcome.Error: return "✕";
                case MesProbeOutcome.Timeout: return "◐";
                case MesProbeOutcome.Skipped: return "–";
                default: return "○";
            }
        }
    }
}
