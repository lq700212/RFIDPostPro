using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>MES 自测每一步的状态。</summary>
    public enum MesSelfTestLevel
    {
        Pending = 0,
        Running = 1,
        Pass = 2,
        Warn = 3,
        Fail = 4,
        Skip = 5
    }

    /// <summary>
    /// MES 自测的输入参数（界面可编辑，换项目直接复用）。
    ///
    /// <para>
    /// 【口径与生产一致】行结束符 / 编码 / 成功失败关键字的解析全部复用
    /// <see cref="MesMessageCodec"/>，保证"自测通过的字节"就是"生产发出的字节"。
    /// 只有目标地址、测试报文、超时允许在弹窗里临时改，不改 appsettings。
    /// </para>
    /// </summary>
    public sealed class MesSelfTestOptions
    {
        public MesSelfTestOptions()
        {
            Host = "127.0.0.1";
            Port = 6001;
            MessageText = "";
            LineEndingText = MesMessageCodec.DefaultLineEnding;
            EncodingName = TextEncodingName.ASCII.ToString();
            ConnectTimeoutMs = 3000;
            ReplyTimeoutMs = 3000;
            SuccessKeywords = MesMessageCodec.DefaultSuccessKeywords;
            FailureKeywords = MesMessageCodec.DefaultFailureKeywords;
        }

        /// <summary>目标 IP 或主机名。</summary>
        public string Host { get; set; }

        /// <summary>目标端口（1~65535）。</summary>
        public int Port { get; set; }

        /// <summary>报文正文（不含行结束符；已带结束符时不会重复追加）。</summary>
        public string MessageText { get; set; }

        /// <summary>
        /// 行结束符配置文本：字面 <c>\r\n</c> / <c>\n</c>、<c>HEX:03</c>，空串 = 不带。
        /// </summary>
        public string LineEndingText { get; set; }

        /// <summary>文本编码名：<c>ASCII</c> / <c>UTF8</c> / <c>GBK</c>。</summary>
        public string EncodingName { get; set; }

        /// <summary>建立 TCP 连接的超时（毫秒）。</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>等待回包的超时（毫秒）。</summary>
        public int ReplyTimeoutMs { get; set; }

        /// <summary>成功关键字（分号分隔，大小写不敏感；留空 = 有应答即成功）。</summary>
        public string SuccessKeywords { get; set; }

        /// <summary>失败关键字（分号分隔，大小写不敏感）。</summary>
        public string FailureKeywords { get; set; }
    }

    /// <summary>MES 自测的一步结果（界面按 Key 更新行）。</summary>
    public sealed class MesSelfTestStep
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public MesSelfTestLevel Level { get; set; }
        public string Detail { get; set; }
        public string Advice { get; set; }
        public string Evidence { get; set; }
    }

    /// <summary>MES 自测的最终结果。</summary>
    public sealed class MesSelfTestResult
    {
        public MesSelfTestResult()
        {
            Steps = new List<MesSelfTestStep>();
        }

        /// <summary>
        /// 机器可读结论，界面/日志/复制报告的分支判断只看它，不要用中文 Summary 判断
        /// （对照 AGENTS.md：中文文案会改，Tag 不会）。
        /// </summary>
        public string Tag { get; set; }

        public bool Success { get; set; }
        public MesSelfTestLevel Level { get; set; }
        public string Summary { get; set; }
        public string NextAction { get; set; }
        public List<MesSelfTestStep> Steps { get; set; }

        public byte[] SentBytes { get; set; }
        public byte[] ReceivedBytes { get; set; }
        public string ReceivedText { get; set; }

        public long ConnectElapsedMs { get; set; }
        public long ReplyElapsedMs { get; set; }
        public bool PeerClosed { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// MES 傻瓜式自测引擎（不依赖 WPF / 界面，纯 .NET，可整文件拷到别的项目复用）。
    ///
    /// <para>
    /// 【它做什么】<br/>
    /// ① <see cref="Run"/>：用**独立 TCP 连接**向 MES 发一帧（字节口径与生产完全一致：
    /// <see cref="MesMessageCodec.WithLineEnding"/> + 配置编码），等待回包并按关键字判定，
    /// 返回 5 步结果 + 一句人话结论。不碰生产 <c>MesClient</c>、不改配置、不写待上报队列。<br/>
    /// ② <see cref="RunLoopback"/>：不连 MES，在本机 127.0.0.1 起临时回环端点，
    /// 验证本机发出的字节（尤其尾部是否真的带 <c>0D 0A</c>）与预期完全一致。
    /// </para>
    ///
    /// <para>
    /// 【不抛异常】所有失败都落到 <see cref="MesSelfTestResult"/>（Tag + Summary + 步骤），
    /// 现场点一次按钮就能拿到可直接转发的报告。
    /// </para>
    /// </summary>
    public static class MesSelfTest
    {
        // ---- 步骤 Key（界面按 Key 更新行）----
        public const string KeyPayload = "payload";
        public const string KeyConnect = "connect";
        public const string KeySend = "send";
        public const string KeyReply = "reply";
        public const string KeyVerdict = "verdict";

        // ---- 结论 Tag（机器可读，分支判断只看它）----
        public const string TagReplyOk = "reply-ok";
        public const string TagReplyErr = "reply-err";
        public const string TagReplyUnknown = "reply-unknown";
        public const string TagClosedNoReply = "closed-no-reply";
        public const string TagTimeoutNoReply = "timeout-no-reply";
        public const string TagConnectFailed = "connect-failed";
        public const string TagSendFailed = "send-failed";
        public const string TagInvalidInput = "invalid-input";
        public const string TagLoopbackOk = "loopback-ok";
        public const string TagLoopbackFailed = "loopback-failed";

        // =====================================================================
        // 公共辅助（界面预览用）
        // =====================================================================

        /// <summary>组出实际要发送的文本（正文 + 配置行结束符，已带不重复追加）。</summary>
        public static string BuildPayloadText(MesSelfTestOptions options)
        {
            if (options == null) return string.Empty;
            return MesMessageCodec.WithLineEnding(options.MessageText ?? "", ToSettings(options));
        }

        /// <summary>组出实际要发送的字节（与生产 SendLine 编码口径一致）。</summary>
        public static byte[] BuildPayloadBytes(MesSelfTestOptions options)
        {
            if (options == null) return new byte[0];
            Encoding encoding = MesMessageCodec.ResolveEncoding(ToSettings(options));
            return encoding.GetBytes(BuildPayloadText(options));
        }

        /// <summary>解析后的行结束符（空 = 不带）。</summary>
        public static string ResolveLineEndingText(MesSelfTestOptions options)
        {
            if (options == null) return string.Empty;
            return MesMessageCodec.ResolveLineEnding(ToSettings(options));
        }

        /// <summary>字节数组转大写 HEX（空格分隔）；空数组显示 "(空)"。</summary>
        public static string FormatHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return LocCore.T("(空)");

            StringBuilder sb = new StringBuilder(bytes.Length * 3 + 4);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>把行结束符转成"可读文本 + HEX"，如 <c>\r\n（0D 0A）</c>。</summary>
        public static string DescribeEnding(string ending)
        {
            if (string.IsNullOrEmpty(ending)) return LocCore.T("无（不带换行）");
            byte[] bytes = Encoding.ASCII.GetBytes(ending);
            return LocCore.F("{0}（{1}）", TextTemplate.LineEndingToDisplay(ending), FormatHex(bytes));
        }

        /// <summary>编码枚举 → 界面标签。</summary>
        public static string EncodingLabel(TextEncodingName name)
        {
            switch (name)
            {
                case TextEncodingName.UTF8: return "UTF-8";
                case TextEncodingName.GBK: return "GBK";
                default: return "ASCII";
            }
        }

        // =====================================================================
        // ⓪ 手动上报组帧（调试助手「手动上报」用，纯函数可单测）
        // =====================================================================

        /// <summary>
        /// 把界面手输的载体号 / 工位号按<b>生产同一套上行模板</b>组帧。
        ///
        /// <para>
        /// 【为什么复用 <see cref="MesMessageCodec.BuildUpText"/> 而不另写模板】
        /// 现场要验证的就是生产报文本身：另起一套模板会出现「手动测试通过、生产仍失败」的假绿。
        /// 这里只额外填载体号/工位号与读取时刻，天线/读写器/EPC/RSSI 留空——
        /// 模板若引用这些占位符会渲染成空串，与生产缺数据时的行为一致。
        /// </para>
        ///
        /// <para>
        /// 【不写采集记录、不进上报队列】本方法只产出一段文本；真正发送走
        /// <see cref="Run"/>（独立 TCP 连接），所以测试帧不会污染数据查询与生产队列。
        /// </para>
        /// </summary>
        /// <param name="carrier">载体号（不含 X 前缀，保留前导零）</param>
        /// <param name="station">工位号（可带 _1 出站后缀）</param>
        /// <param name="mes">MES 配置（模板/编码/关键字都取自它；null = 出厂默认）</param>
        /// <param name="sequence">{seq} 占位符用的流水号</param>
        /// <param name="body">组好的报文正文（不含行结束符）</param>
        /// <param name="error">校验失败原因（成功时为 null）</param>
        public static bool TryBuildManualReportBody(string carrier, string station, MesSettings mes,
            long sequence, out string body, out string error)
        {
            body = string.Empty;
            error = null;

            string c = (carrier ?? "").Trim();
            if (c.Length == 0) { error = LocCore.T("载体号不能为空"); return false; }

            string s = (station ?? "").Trim();
            if (s.Length == 0) { error = LocCore.T("工位号不能为空"); return false; }

            ReadRecord record = new ReadRecord
            {
                CarrierId = c,
                StationId = s,
                StationName = string.Empty,
                ReaderId = string.Empty,
                ReaderName = string.Empty,
                Antenna = 0,
                ReadAt = DateTime.Now,
                Direction = ReadDirection.In,
                RawEpc = string.Empty,
                RssiDbm = null,
                Sequence = sequence
            };

            body = MesMessageCodec.BuildUpText(record, mes ?? new MesSettings(), sequence);
            if (string.IsNullOrWhiteSpace(body)) { error = LocCore.T("模板为空"); return false; }
            return true;
        }

        // =====================================================================
        // ① 对真 MES 自测（独立 TCP 连接）
        // =====================================================================

        /// <summary>
        /// 发一帧到目标 MES 并读回包。阻塞调用，界面请放到后台线程（Task.Run）。
        /// </summary>
        /// <param name="options">自测参数</param>
        /// <param name="onStep">进度回调（每一步开始/结束都会报；可在后台线程触发，界面自行封送）</param>
        public static MesSelfTestResult Run(MesSelfTestOptions options, Action<MesSelfTestStep> onStep = null)
        {
            if (options == null) options = new MesSelfTestOptions();

            MesSelfTestResult result = new MesSelfTestResult();
            Action<MesSelfTestStep> emit = MakeEmitter(result, onStep);

            // ---- 1. 组装发送字节（含参数校验）----
            byte[] payload;
            string payloadError;
            MesSelfTestStep payloadStep = BuildPayloadStep(options, true, out payload, out payloadError);
            emit(payloadStep);
            result.SentBytes = payload;

            if (payloadError != null)
            {
                result.Tag = TagInvalidInput;
                result.Level = MesSelfTestLevel.Fail;
                result.Summary = LocCore.F("参数有误，未能发送：{0}", payloadError);
                result.NextAction = LocCore.T("修正目标地址、端口、测试报文或超时后重试。");
                result.Error = payloadError;

                emit(Skip(KeyConnect, LocCore.T("连接 MES"), LocCore.T("参数未通过，未连接")));
                emit(Skip(KeySend, LocCore.T("发送测试报文"), LocCore.T("参数未通过，未发送")));
                emit(Skip(KeyReply, LocCore.T("等待服务器回包"), LocCore.T("参数未通过，未等待")));
                emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));
                return result;
            }

            string host = (options.Host ?? "").Trim();
            int port = options.Port;
            string target = host + " : " + port;
            MesSettings settings = ToSettings(options);
            Encoding encoding = MesMessageCodec.ResolveEncoding(settings);
            string lineEnding = MesMessageCodec.ResolveLineEnding(settings);

            using (TcpClient tcp = new TcpClient())
            {
                // ---- 2. 连接 ----
                emit(new MesSelfTestStep
                {
                    Key = KeyConnect, Title = LocCore.T("连接 MES"), Level = MesSelfTestLevel.Running,
                    Detail = LocCore.F("正在连接 {0} …", target)
                });

                string connectError;
                Stopwatch swConnect = Stopwatch.StartNew();
                bool connected = TimeoutConnector.TryConnect(tcp, host, port, options.ConnectTimeoutMs, out connectError);
                swConnect.Stop();
                result.ConnectElapsedMs = swConnect.ElapsedMilliseconds;

                if (!connected)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeyConnect, Title = LocCore.T("连接 MES"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("连接失败：{0}（耗时 {1} ms）",
                            connectError ?? LocCore.T("未知原因"), result.ConnectElapsedMs),
                        Advice = LocCore.F("检查目标 IP / 端口是否正确、网线与网段或路由是否通、防火墙是否放行该端口。可在命令行验证：Test-NetConnection {0} -Port {1}", host, port)
                    });
                    emit(Skip(KeySend, LocCore.T("发送测试报文"), LocCore.T("连接未建立，未发送")));
                    emit(Skip(KeyReply, LocCore.T("等待服务器回包"), LocCore.T("连接未建立，未等待")));
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));

                    result.Tag = TagConnectFailed;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.F("连不上 MES（{0}）：{1}",
                        target, connectError ?? LocCore.T("未知原因"));
                    result.NextAction = LocCore.T("检查 IP / 端口、网线与路由、防火墙放行；确认 MES 服务已启动。");
                    result.Error = connectError;
                    return result;
                }

                string localEndPoint = "";
                try
                {
                    if (tcp.Client != null && tcp.Client.LocalEndPoint != null)
                        localEndPoint = tcp.Client.LocalEndPoint.ToString();
                }
                catch { }

                emit(new MesSelfTestStep
                {
                    Key = KeyConnect, Title = LocCore.T("连接 MES"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("已连接 {0}（耗时 {1} ms）", target, result.ConnectElapsedMs),
                    Evidence = localEndPoint.Length > 0 ? LocCore.F("本机出口：{0}", localEndPoint) : ""
                });

                NetworkStream stream = tcp.GetStream();

                // ---- 3. 发送 ----
                Stopwatch swSend = Stopwatch.StartNew();
                bool sendOk = false;
                string sendError = null;
                try
                {
                    stream.WriteTimeout = options.ConnectTimeoutMs;
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                    sendOk = true;
                }
                catch (Exception ex)
                {
                    sendError = ex.Message;
                }
                swSend.Stop();

                if (!sendOk)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeySend, Title = LocCore.T("发送测试报文"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("发送失败：{0}", sendError ?? LocCore.T("未知原因")),
                        Advice = LocCore.T("连接已建立但写入失败，常见原因是服务器在收到报文前就断开了连接；稍后重试，或让 MES 工程师检查服务端状态。"),
                        Evidence = LocCore.F("发送 HEX：{0}", FormatHex(payload))
                    });
                    emit(Skip(KeyReply, LocCore.T("等待服务器回包"), LocCore.T("发送失败，未等待")));
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));

                    result.Tag = TagSendFailed;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.F("连接成功，但发送报文失败：{0}", sendError ?? LocCore.T("未知原因"));
                    result.NextAction = LocCore.T("重试一次；仍失败则把本报告发给 MES 工程师检查服务端连接处理。");
                    result.Error = sendError;
                    return result;
                }

                emit(new MesSelfTestStep
                {
                    Key = KeySend, Title = LocCore.T("发送测试报文"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("已发送 {0} 字节（耗时 {1} ms）", payload.Length, swSend.ElapsedMilliseconds),
                    Evidence = LocCore.F("发送 HEX：{0}", FormatHex(payload))
                });

                // ---- 4. 等待服务器回包 ----
                emit(new MesSelfTestStep
                {
                    Key = KeyReply, Title = LocCore.T("等待服务器回包"), Level = MesSelfTestLevel.Running,
                    Detail = LocCore.F("已发送，等待回复（最多 {0} ms）…", options.ReplyTimeoutMs)
                });

                List<byte> received = new List<byte>();
                bool peerClosed = false;
                bool timedOut = false;
                string peerError = null;
                long firstByteMs = -1;
                long lastByteMs = -1;
                byte[] chunk = new byte[4096];

                Stopwatch swReply = Stopwatch.StartNew();
                try { stream.ReadTimeout = 200; } catch { }

                while (true)
                {
                    long elapsed = swReply.ElapsedMilliseconds;
                    if (elapsed >= options.ReplyTimeoutMs)
                    {
                        timedOut = true;
                        break;
                    }

                    // 收到数据后连续 350ms 没有新字节，视为回包结束（有些服务器回包不带换行符）
                    if (received.Count > 0 && lastByteMs >= 0 && elapsed - lastByteMs >= 350) break;

                    int n;
                    try
                    {
                        n = stream.Read(chunk, 0, chunk.Length);
                    }
                    catch (IOException ex)
                    {
                        if (LinkErrors.IsReadTimeout(ex)) continue;
                        peerClosed = true;
                        peerError = ex.Message;
                        break;
                    }
                    catch (Exception ex)
                    {
                        peerClosed = true;
                        peerError = ex.Message;
                        break;
                    }

                    if (n == 0)
                    {
                        // Read 返回 0 = 对端正常关闭（FIN），不是读超时
                        peerClosed = true;
                        break;
                    }

                    long now = swReply.ElapsedMilliseconds;
                    if (firstByteMs < 0) firstByteMs = now;
                    lastByteMs = now;

                    for (int i = 0; i < n; i++) received.Add(chunk[i]);
                    if (received.Count > 65536) break;

                    // 收到完整一行且已能判定就不再等满超时；这一行还判不了（如前置说明行）
                    // 就继续收后续行，避免把多行回包的第一行当成全部。
                    if (!string.IsNullOrEmpty(lineEnding) && ContainsCompleteLine(received, lineEnding, encoding)
                        && HasClassifiableLine(encoding.GetString(received.ToArray()), options))
                    {
                        break;
                    }
                }
                swReply.Stop();

                result.ReceivedBytes = received.ToArray();
                result.PeerClosed = peerClosed;
                result.ReplyElapsedMs = firstByteMs >= 0 ? firstByteMs : swReply.ElapsedMilliseconds;
                if (received.Count > 0)
                    result.ReceivedText = encoding.GetString(result.ReceivedBytes);

                if (received.Count == 0 && peerClosed)
                {
                    long closeMs = swReply.ElapsedMilliseconds;
                    emit(new MesSelfTestStep
                    {
                        Key = KeyReply, Title = LocCore.T("等待服务器回包"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("连接正常，但发送后 {0} ms 服务器主动关闭了连接，没有返回任何字节{1}",
                            closeMs,
                            string.IsNullOrEmpty(peerError) ? LocCore.T("（FIN）") : LocCore.F("（{0}）", peerError)),
                        Advice = LocCore.T("典型现象：连接能建立、一发送就被断开且无回包。请让 MES 工程师核对服务端日志：① 报文内容（盘子号 / 工位号）是否已录入、格式是否一致；② 本机来源 IP 是否在白名单；③ 服务端是否按行解析、是否认为报文非法。"),
                        Evidence = LocCore.F("本机出口：{0}", localEndPoint.Length > 0 ? localEndPoint : "-")
                    });
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("未收到应答，无法判定")));

                    result.Tag = TagClosedNoReply;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.T("连接是通的，但服务器收到报文后立刻断开、没有回包。");
                    result.NextAction = LocCore.T("把本报告发给 MES 工程师：查服务端日志（报文格式、盘子号/工位号是否录入、来源 IP 白名单）。");
                    return result;
                }

                if (received.Count == 0)
                {
                    string why = timedOut
                        ? LocCore.F("在 {0} ms 内没有收到任何回复", options.ReplyTimeoutMs)
                        : LocCore.T("连接中断且没有收到任何回复");
                    emit(new MesSelfTestStep
                    {
                        Key = KeyReply, Title = LocCore.T("等待服务器回包"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("报文已发出，{0}{1}", why,
                            string.IsNullOrEmpty(peerError) ? "" : LocCore.F("（{0}）", peerError)),
                        Advice = LocCore.T("确认 MES 是否会回包、是否配置了应答关键字；若服务端日志能看到报文，问题在回包逻辑；若看不到，核对上报端口是否正确。")
                    });
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("未收到应答，无法判定")));

                    result.Tag = TagTimeoutNoReply;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.F("报文已发出，但{0}。", why);
                    result.NextAction = LocCore.T("让 MES 工程师确认是否收到了这帧、是否应该回包；也可以先点「本地回环自测」验证本机。");
                    return result;
                }

                string receivedText = result.ReceivedText ?? "";
                emit(new MesSelfTestStep
                {
                    Key = KeyReply, Title = LocCore.T("等待服务器回包"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("收到 {0} 字节（首字节耗时 {1} ms）{2}",
                        received.Count, result.ReplyElapsedMs,
                        peerClosed ? LocCore.T("，随后对端关闭连接") : ""),
                    Evidence = LocCore.F("接收文本：{0}\n接收 HEX：{1}",
                        TextTemplate.LineEndingToDisplay(receivedText), FormatHex(result.ReceivedBytes))
                });

                // ---- 5. 应答判定 ----
                emit(BuildVerdictStep(receivedText, options, result));
                return result;
            }
        }

        // =====================================================================
        // ② 本地回环自测（验证本机发送字节，不依赖 MES）
        // =====================================================================

        /// <summary>
        /// 本机回环：在 127.0.0.1 起临时端口，发出与生产完全相同的字节并逐字节比对，
        /// 再回一条能命中成功关键字的应答，验证发送/接收/判定整条链路。
        /// 阻塞调用，界面请放到后台线程（Task.Run）。
        /// </summary>
        public static MesSelfTestResult RunLoopback(MesSelfTestOptions options, Action<MesSelfTestStep> onStep = null)
        {
            if (options == null) options = new MesSelfTestOptions();

            MesSelfTestResult result = new MesSelfTestResult();
            Action<MesSelfTestStep> emit = MakeEmitter(result, onStep);

            // ---- 1. 组装发送字节（回环不连目标，不校验 IP / 端口）----
            byte[] payload;
            string payloadError;
            emit(BuildPayloadStep(options, false, out payload, out payloadError));
            result.SentBytes = payload;

            if (payloadError != null)
            {
                result.Tag = TagInvalidInput;
                result.Level = MesSelfTestLevel.Fail;
                result.Summary = LocCore.F("参数有误，未能回环自测：{0}", payloadError);
                result.NextAction = LocCore.T("修正测试报文或行结束符 / 编码后重试。");
                result.Error = payloadError;

                emit(Skip(KeyConnect, LocCore.T("启动本机回环"), LocCore.T("参数未通过，未启动")));
                emit(Skip(KeySend, LocCore.T("回环收发比对"), LocCore.T("参数未通过，未发送")));
                emit(Skip(KeyReply, LocCore.T("回读回环应答"), LocCore.T("参数未通过，未读取")));
                emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));
                return result;
            }

            MesSettings settings = ToSettings(options);
            string ending = MesMessageCodec.ResolveLineEnding(settings);
            Encoding encoding = MesMessageCodec.ResolveEncoding(settings);

            TcpListener listener = null;
            TcpClient client = null;
            TcpClient server = null;
            bool connectDone = false;

            try
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;

                client = new TcpClient();
                string connectError;
                if (!TimeoutConnector.TryConnect(client, "127.0.0.1", port, 2000, out connectError))
                    throw new IOException(LocCore.F("连接本机回环失败：{0}",
                        connectError ?? LocCore.T("未知原因")));
                server = listener.AcceptTcpClient();
                connectDone = true;

                emit(new MesSelfTestStep
                {
                    Key = KeyConnect, Title = LocCore.T("启动本机回环"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("已在本机启动临时回环端点 127.0.0.1 : {0}（不经过网络）", port)
                });

                NetworkStream cstream = client.GetStream();
                NetworkStream sstream = server.GetStream();

                // 客户端发出与生产完全相同的字节
                cstream.WriteTimeout = 2000;
                cstream.Write(payload, 0, payload.Length);
                cstream.Flush();

                // 回环服务端把收到的字节读回来（与真实服务器一样按行结束符 / 静默收尾）
                List<byte> serverGot = ReadAvailable(sstream, ending, encoding, 2000);
                byte[] serverGotBytes = serverGot.ToArray();
                result.ReceivedBytes = serverGotBytes;

                if (!BytesEqual(payload, serverGotBytes))
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeySend, Title = LocCore.T("回环收发比对"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("回环服务端收到的字节与预期不一致（预期 {0} 字节，实际 {1} 字节）",
                            payload.Length, serverGotBytes.Length),
                        Advice = LocCore.T("说明本机发出的字节与预期不符（例如行结束符没有真正带上）。把本报告发给开发者。"),
                        Evidence = LocCore.F("预期 HEX：{0}\n实际 HEX：{1}",
                            FormatHex(payload), FormatHex(serverGotBytes))
                    });
                    emit(Skip(KeyReply, LocCore.T("回读回环应答"), LocCore.T("比对未通过")));
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("比对未通过")));

                    result.Tag = TagLoopbackFailed;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.T("本地回环比对失败：实际发出的字节与预期不一致。");
                    result.NextAction = LocCore.T("把本报告发给开发者；可先核对行结束符、编码与报文内容。");
                    return result;
                }

                emit(new MesSelfTestStep
                {
                    Key = KeySend, Title = LocCore.T("回环收发比对"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("回环服务端收到的字节与预期完全一致（{0} 字节）· 行结束符 {1}",
                        serverGotBytes.Length, DescribeEnding(ending)),
                    Evidence = LocCore.F("发送 HEX：{0}\n收到 HEX：{1}",
                        FormatHex(payload), FormatHex(serverGotBytes))
                });

                // 回环服务端回一条能命中成功关键字的应答（是否带行结束符与配置一致）
                string replyLine = BuildLoopbackReplyLine(options);
                byte[] replyBytes = encoding.GetBytes(replyLine + ending);
                sstream.WriteTimeout = 2000;
                sstream.Write(replyBytes, 0, replyBytes.Length);
                sstream.Flush();

                List<byte> clientGot = ReadAvailable(cstream, ending, encoding, 2000);
                byte[] clientGotBytes = clientGot.ToArray();
                string clientGotText = encoding.GetString(clientGotBytes).Trim();
                result.ReceivedBytes = clientGotBytes;

                if (clientGotText.Length == 0)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeyReply, Title = LocCore.T("回读回环应答"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.T("回环服务端已回包，但本机没有读到应答"),
                        Advice = LocCore.T("把本报告发给开发者。")
                    });
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));

                    result.Tag = TagLoopbackFailed;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.T("本地回环回读失败：没有收到回环应答。");
                    result.NextAction = LocCore.T("把本报告发给开发者。");
                    return result;
                }

                emit(new MesSelfTestStep
                {
                    Key = KeyReply, Title = LocCore.T("回读回环应答"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("读到回环应答：{0}", TextTemplate.LineEndingToDisplay(clientGotText)),
                    Evidence = LocCore.F("应答 HEX：{0}", FormatHex(clientGotBytes))
                });

                // 判定（尊重用户配置的成功 / 失败关键字）
                MesReply verdict = ClassifyKeywordsOnly(clientGotText, options);

                if (verdict != null && verdict.Result == MesResult.Err)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("回环应答命中的是失败关键字（{0}），请检查关键字配置。",
                            DisplayKeywords(options.FailureKeywords)),
                        Advice = LocCore.T("成功关键字与失败关键字不能重叠；修正后重试。"),
                        Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(clientGotText))
                    });

                    result.Tag = TagLoopbackFailed;
                    result.Level = MesSelfTestLevel.Fail;
                    result.Summary = LocCore.T("本地回环判定失败：回环应答被判定为失败关键字。");
                    result.NextAction = LocCore.T("核对「成功关键字 / 失败关键字」设置是否冲突。");
                    return result;
                }

                if (verdict == null)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Warn,
                        Detail = LocCore.F("回环应答没有命中成功关键字（{0}），需要人工确认。",
                            DisplayKeywords(options.SuccessKeywords)),
                        Advice = LocCore.T("核对「成功关键字」配置与真实服务器应答是否一致。"),
                        Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(clientGotText))
                    });

                    result.Tag = TagLoopbackFailed;
                    result.Level = MesSelfTestLevel.Warn;
                    result.Success = false;
                    result.Summary = LocCore.T("本地回环通信正常，但应答未命中成功关键字。");
                    result.NextAction = LocCore.T("核对「成功关键字」配置；本机发送字节本身与预期一致。");
                    return result;
                }

                emit(new MesSelfTestStep
                {
                    Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Pass,
                    Detail = LocCore.F("回环应答命中成功关键字：{0}", TextTemplate.LineEndingToDisplay(clientGotText)),
                    Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(clientGotText))
                });

                result.Tag = TagLoopbackOk;
                result.Level = MesSelfTestLevel.Pass;
                result.Success = true;
                result.Summary = ending.Length > 0
                    ? LocCore.F("本机发送链路正常：发出的字节与预期完全一致，末尾带 {0}。", DescribeEnding(ending))
                    : LocCore.T("本机发送链路正常：发出的字节与预期完全一致（行结束符留空，不追加换行）。");
                result.NextAction = LocCore.T("本机这边没问题。点「开始自测」可直接验证 MES；若 MES 仍无回包，把报告发给 MES 工程师。");
                return result;
            }
            catch (Exception ex)
            {
                if (!connectDone)
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeyConnect, Title = LocCore.T("启动本机回环"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("启动本机回环失败：{0}", ex.Message),
                        Advice = LocCore.T("本机回环需要系统允许监听 127.0.0.1 临时端口；被安全软件拦截时可先点「开始自测」。")
                    });
                    emit(Skip(KeySend, LocCore.T("回环收发比对"), LocCore.T("未启动回环")));
                    emit(Skip(KeyReply, LocCore.T("回读回环应答"), LocCore.T("未启动回环")));
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));
                }
                else
                {
                    emit(new MesSelfTestStep
                    {
                        Key = KeySend, Title = LocCore.T("回环收发比对"), Level = MesSelfTestLevel.Fail,
                        Detail = LocCore.F("回环收发出错：{0}", ex.Message),
                        Advice = LocCore.T("把本报告发给开发者。")
                    });
                    emit(Skip(KeyReply, LocCore.T("回读回环应答"), LocCore.T("收发出错")));
                    emit(Skip(KeyVerdict, LocCore.T("应答判定"), LocCore.T("没有可判定的应答")));
                }

                result.Tag = TagLoopbackFailed;
                result.Level = MesSelfTestLevel.Fail;
                result.Summary = LocCore.F("本地回环自测出错：{0}", ex.Message);
                result.NextAction = LocCore.T("重试一次；仍失败则把本报告发给开发者，或直接点「开始自测」。");
                result.Error = ex.Message;
                return result;
            }
            finally
            {
                try { if (server != null) server.Close(); } catch { }
                try { if (client != null) client.Close(); } catch { }
                try { if (listener != null) listener.Stop(); } catch { }
            }
        }

        // =====================================================================
        // 内部实现
        // =====================================================================

        /// <summary>把 options 映射成与生产一致的 MesSettings（只用于解析口径，不写配置）。</summary>
        private static MesSettings ToSettings(MesSelfTestOptions options)
        {
            MesSettings settings = new MesSettings();
            // 默认留空 = 不带换行（与旧线现场程序实测字节一致）；配置了换行符则按配置补。
            settings.LineEnding = options.LineEndingText ?? "";
            settings.Encoding = string.IsNullOrWhiteSpace(options.EncodingName)
                ? TextEncodingName.ASCII.ToString()
                : options.EncodingName;
            settings.SuccessKeywords = options.SuccessKeywords ?? "";
            settings.FailureKeywords = options.FailureKeywords ?? "";
            return settings;
        }

        private static Action<MesSelfTestStep> MakeEmitter(MesSelfTestResult result, Action<MesSelfTestStep> onStep)
        {
            return step =>
            {
                if (step == null) return;

                int index = result.Steps.FindIndex(
                    x => string.Equals(x.Key, step.Key, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) result.Steps[index] = step;
                else result.Steps.Add(step);

                if (onStep == null) return;
                try { onStep(step); }
                catch { /* 进度回调异常不影响自测流程 */ }
            };
        }

        private static MesSelfTestStep Skip(string key, string title, string detail)
        {
            return new MesSelfTestStep
            {
                Key = key, Title = title, Level = MesSelfTestLevel.Skip, Detail = detail
            };
        }

        /// <summary>
        /// 第 1 步：校验参数 + 组装实际要发送的字节。
        /// 行结束符为空时给 Warn（不是 Fail）：允许测“不带换行”的行为，但提醒风险。
        /// </summary>
        /// <param name="options">自测参数</param>
        /// <param name="requireTarget">是否校验目标 IP / 端口（本地回环不连目标，不需要）</param>
        /// <param name="payload">实际要发送的字节</param>
        /// <param name="error">校验失败原因（通过时为 null）</param>
        private static MesSelfTestStep BuildPayloadStep(MesSelfTestOptions options, bool requireTarget,
            out byte[] payload, out string error)
        {
            payload = new byte[0];
            error = null;

            if (requireTarget)
            {
                string host = (options.Host ?? "").Trim();
                if (host.Length == 0) { error = LocCore.T("目标 IP 不能为空"); return InvalidPayload(error); }
                if (options.Port < 1 || options.Port > 65535) { error = LocCore.T("端口必须是 1~65535"); return InvalidPayload(error); }
            }
            if (string.IsNullOrWhiteSpace(options.MessageText)) { error = LocCore.T("测试报文不能为空"); return InvalidPayload(error); }
            if (options.ConnectTimeoutMs < 100 || options.ConnectTimeoutMs > 60000)
            { error = LocCore.T("连接超时必须是 100~60000 毫秒"); return InvalidPayload(error); }
            if (options.ReplyTimeoutMs < 100 || options.ReplyTimeoutMs > 60000)
            { error = LocCore.T("等待回包超时必须是 100~60000 毫秒"); return InvalidPayload(error); }

            MesSettings settings = ToSettings(options);
            string lineEnding = MesMessageCodec.ResolveLineEnding(settings);
            Encoding encoding = MesMessageCodec.ResolveEncoding(settings);
            string payloadText = MesMessageCodec.WithLineEnding(options.MessageText ?? "", settings);
            payload = encoding.GetBytes(payloadText);

            if (payload.Length == 0) { error = LocCore.T("测试报文编码后为空"); return InvalidPayload(error); }

            string evidence = LocCore.F("发送文本：{0}\n发送 HEX：{1}",
                TextTemplate.LineEndingToDisplay(payloadText), FormatHex(payload));

            string endingDesc = lineEnding.Length > 0
                ? DescribeEnding(lineEnding)
                : LocCore.T("留空（不追加换行）");

            return new MesSelfTestStep
            {
                Key = KeyPayload, Title = LocCore.T("组装发送字节"), Level = MesSelfTestLevel.Pass,
                Detail = LocCore.F("将发送 {0} 字节 · 编码 {1} · 行结束符 {2}",
                    payload.Length, EncodingLabel(settings.EncodingValue), endingDesc),
                Evidence = evidence
            };
        }

        private static MesSelfTestStep InvalidPayload(string error)
        {
            return new MesSelfTestStep
            {
                Key = KeyPayload, Title = LocCore.T("组装发送字节"), Level = MesSelfTestLevel.Fail,
                Detail = LocCore.F("参数有误：{0}", error),
                Advice = LocCore.T("修正参数后重试。")
            };
        }

        /// <summary>
        /// 应答判定：只在配置的成功 / 失败关键字里判（EchoMode 置 None 跳过回显校验），
        /// 避免把用户没配的 REC/ERR 前缀当成判定依据。
        /// </summary>
        private static MesReply ClassifyKeywordsOnly(string line, MesSelfTestOptions options)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            MesSettings settings = ToSettings(options);
            settings.EchoMode = EchoMode.None.ToString();
            return MesMessageCodec.ClassifyReply(line, settings, null);
        }

        /// <summary>文本里是否已有一行能按成功 / 失败关键字判定（多行回包提前收尾用）。</summary>
        private static bool HasClassifiableLine(string text, MesSelfTestOptions options)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (ClassifyKeywordsOnly(line, options) != null) return true;
            }
            return false;
        }

        private static MesSelfTestStep BuildVerdictStep(string receivedText, MesSelfTestOptions options, MesSelfTestResult result)
        {
            string text = (receivedText ?? "").Trim();
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

            MesReply reply = null;
            string matchedLine = null;

            if (lines.Length > 0)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;

                    MesReply candidate = ClassifyKeywordsOnly(line, options);
                    if (candidate != null)
                    {
                        reply = candidate;
                        matchedLine = line;
                        break;
                    }
                }
            }
            else
            {
                reply = ClassifyKeywordsOnly(text, options);
                if (reply != null) matchedLine = text;
            }

            if (reply == null)
            {
                result.Tag = TagReplyUnknown;
                result.Level = MesSelfTestLevel.Warn;
                result.Success = false;
                result.Summary = LocCore.T("收到服务器回包，但没有命中成功或失败关键字，需要人工确认。");
                result.NextAction = LocCore.T("核对「成功关键字 / 失败关键字」与服务器实际应答是否一致。");

                return new MesSelfTestStep
                {
                    Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Warn,
                    Detail = LocCore.F("收到回包，但未命中成功关键字（{0}）或失败关键字（{1}）",
                        DisplayKeywords(options.SuccessKeywords), DisplayKeywords(options.FailureKeywords)),
                    Advice = LocCore.T("对照服务器原始应答核对关键字；成功关键字留空时「有应答即成功」。"),
                    Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(text))
                };
            }

            if (reply.Result == MesResult.Err)
            {
                result.Tag = TagReplyErr;
                result.Level = MesSelfTestLevel.Fail;
                result.Success = false;
                result.Summary = LocCore.T("MES 已收到报文，但应答判定为失败（ERR）。");
                result.NextAction = LocCore.T("按服务器应答内容核对报文（盘子号 / 工位号 / 格式）；把本报告发给 MES 工程师。");

                return new MesSelfTestStep
                {
                    Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Fail,
                    Detail = LocCore.F("服务器回复命中失败关键字：{0}", matchedLine ?? text),
                    Advice = LocCore.T("服务器收到了报文但拒收。按应答内容修改报文，或让 MES 工程师核对服务器日志与录入信息。"),
                    Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(matchedLine ?? text))
                };
            }

            result.Tag = TagReplyOk;
            result.Level = MesSelfTestLevel.Pass;
            result.Success = true;
            result.Summary = LocCore.T("自测通过：MES 收到报文并返回了成功应答。");
            result.NextAction = "";

            return new MesSelfTestStep
            {
                Key = KeyVerdict, Title = LocCore.T("应答判定"), Level = MesSelfTestLevel.Pass,
                Detail = LocCore.F("服务器回复命中成功关键字：{0}", matchedLine ?? text),
                Evidence = LocCore.F("应答原文：{0}", TextTemplate.LineEndingToDisplay(matchedLine ?? text))
            };
        }

        /// <summary>
        /// 从流里读一段回包（回环用）：读到完整一行 / 静默 250ms / 总超时即停。
        /// 读超时必须按 Socket 错误码判断（<see cref="LinkErrors.IsReadTimeout"/>）。
        /// </summary>
        private static List<byte> ReadAvailable(NetworkStream stream, string ending, Encoding encoding, int timeoutMs)
        {
            List<byte> buffer = new List<byte>();
            Stopwatch sw = Stopwatch.StartNew();
            long lastByteMs = -1;
            byte[] chunk = new byte[4096];
            try { stream.ReadTimeout = 150; } catch { }

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (buffer.Count > 0 && lastByteMs >= 0 && sw.ElapsedMilliseconds - lastByteMs >= 250) break;

                try
                {
                    int n = stream.Read(chunk, 0, chunk.Length);
                    if (n == 0) break;

                    for (int i = 0; i < n; i++) buffer.Add(chunk[i]);
                    lastByteMs = sw.ElapsedMilliseconds;
                    if (buffer.Count > 65536) break;

                    if (!string.IsNullOrEmpty(ending) && ContainsCompleteLine(buffer, ending, encoding)) break;
                }
                catch (IOException ex)
                {
                    if (LinkErrors.IsReadTimeout(ex)) continue;
                    break;
                }
                catch
                {
                    break;
                }
            }
            return buffer;
        }

        /// <summary>缓冲里是否已经有完整一行（复用生产的分行口径）。</summary>
        private static bool ContainsCompleteLine(List<byte> buffer, string ending, Encoding encoding)
        {
            if (buffer == null || buffer.Count == 0 || string.IsNullOrEmpty(ending)) return false;

            List<byte> copy = new List<byte>(buffer);
            return MesMessageCodec.ExtractLines(copy, ending, encoding).Count > 0;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// 回环应答：取配置的成功关键字第一项作前缀（默认 REC）→ <c>REC OK</c>。
        /// 这样回环的判定结果完全由用户配置的成功/失败关键字决定。
        /// </summary>
        private static string BuildLoopbackReplyLine(MesSelfTestOptions options)
        {
            string[] parts = SettingEnums.ParseList(options.SuccessKeywords);
            string prefix = parts.Length > 0 ? parts[0] : MesMessageCodec.DefaultSuccessKeywords;
            return prefix + " OK";
        }

        private static string DisplayKeywords(string keywords)
        {
            return string.IsNullOrWhiteSpace(keywords) ? LocCore.T("空（有应答即成功）") : keywords.Trim();
        }
    }
}
