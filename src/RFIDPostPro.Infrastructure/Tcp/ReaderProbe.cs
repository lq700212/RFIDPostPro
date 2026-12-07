using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 体检步骤的结论等级。界面按它上色（绿/黄/红/灰）。
    /// </summary>
    public enum ProbeLevel
    {
        /// <summary>还没开始检测。</summary>
        Pending = 0,

        /// <summary>正在检测。</summary>
        Running = 1,

        /// <summary>通过。</summary>
        Pass = 2,

        /// <summary>可疑但不致命（例如设备禁 ping、没放标签）。</summary>
        Warn = 3,

        /// <summary>失败，必须处理。</summary>
        Fail = 4,

        /// <summary>因为前面的步骤没过，跳过。</summary>
        Skip = 5
    }

    /// <summary>
    /// 一步体检的结果。纯数据对象，不含任何 UI 概念。
    /// </summary>
    public sealed class ProbeStep
    {
        /// <summary>稳定标识（<c>config</c>/<c>subnet</c>/<c>ping</c>/<c>tcp</c>/<c>firmware</c>/<c>antenna</c>）。</summary>
        public string Key { get; set; }

        /// <summary>步骤标题（界面左侧那一行）。</summary>
        public string Title { get; set; }

        /// <summary>结论等级。</summary>
        public ProbeLevel Level { get; set; }

        /// <summary>一句话结论（必须让人看懂发生了什么）。</summary>
        public string Detail { get; set; }

        /// <summary>该怎么办（只在没通过时有意义）。</summary>
        public string Advice { get; set; }

        /// <summary>原始证据（十六进制报文、网卡列表等），供现场发给厂家。</summary>
        public string Evidence { get; set; }

        /// <summary>
        /// 机器可读的细分标记（界面不显示）。
        /// <para>
        /// 【为什么要它】总结文案不能靠匹配 <see cref="Detail"/> 里的中文——
        /// 提示语一旦改字（\"没有同网段\" → \"没有网卡与 … 同网段\"），
        /// 判断就会静默失效，把\"工控机网段配错\"误报成\"设备没上电\"。
        /// 用固定标记让结论分支和提示文案解耦。
        /// </para>
        /// </summary>
        public string Tag { get; set; }
    }

    /// <summary>
    /// 要体检的目标设备（从 <c>appsettings.json</c> 的 reader.devices 来）。
    /// </summary>
    public sealed class ProbeTarget
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string Ip { get; set; }
        public int Port { get; set; }
        public bool Enabled { get; set; }
        public int MappedAntennas { get; set; }

        /// <summary>
        /// 当前配置的帧长口径（整帧 = LEN + 该值）。探针实测出口径后与它对比，
        /// 不一致就在结论里提醒——"体检能过、采集却读不到"最常见的原因就是它。
        /// </summary>
        public int ConfiguredLengthOffset { get; set; }
    }

    /// <summary>
    /// 读写器通讯体检（调试助手的后台引擎）。
    ///
    /// <para>
    /// 【为什么要独立于 ReaderClient】<br/>
    /// 采集链路（ReaderClient + ReaderFrameParser）是生产路径：它按项目现有口径
    /// <c>LEN = 总长 − 1</c> 分帧、校验默认 None。如果用它来"体检"，
    /// 一旦口径本身有问题，体检会把设备的正常回包判成异常，反而误导现场。
    /// 所以这里从零实现一条<b>只读探针</b>：自己建 TCP、自己组标准 R2000 帧、
    /// 自己对两种 LEN 口径做判定，不共享生产链路的任何状态。
    /// </para>
    ///
    /// <para>
    /// 【为什么同时认 LEN+2 和 LEN+1】<br/>
    /// 官方 R2000 Demo（MessageTran）的口径是 <c>LEN = ADDR + CMD + DATA 长度</c>，
    /// 即整帧 = LEN + 2；而本项目 Docs/04 从旧版 1,255 个帧里统计出的是
    /// <c>LEN = 总长 − 1</c>。两者差 1 字节，必须让现场设备自己说话：
    /// 探针收到回包后分别按两种口径校验两补数校验和，哪个自洽就报哪个。
    /// 这既是"连通性"证据，也是"协议口径"证据。
    /// </para>
    ///
    /// <para>
    /// 【线程与异常】<br/>
    /// 本类全部方法都是阻塞的同步方法，供上层用 <c>Task.Run</c> 包起来跑，
    /// <b>绝不能在 UI 线程直接调用</b>（TCP 超时会让界面假死）。
    /// 所有探测失败一律转成 <see cref="ProbeStep"/>，不向上抛异常。
    /// </para>
    /// </summary>
    public static class ReaderProbe
    {
        /// <summary>帧头。</summary>
        private const byte Header = 0xA0;

        /// <summary>读写器地址（单机场景实测恒为 0x01）。</summary>
        private const byte ReaderAddress = 0x01;

        /// <summary>固件版本命令。</summary>
        public const byte CmdGetFirmware = 0x72;

        /// <summary>读工作天线命令。</summary>
        public const byte CmdGetWorkAntenna = 0x75;

        /// <summary>最小合法帧长（A0 + LEN + ADDR + CMD + CHECK）。</summary>
        private const int MinFrameLength = 5;

        /// <summary>缓冲上限，防对端异常时无限攒数据。</summary>
        private const int MaxFrameLength = 4096;

        // ==================== 对外入口 ====================

        /// <summary>
        /// 跑完 6 步体检。每完成一步通过 <paramref name="progress"/> 回报一次
        /// （进度回调可能来自后台线程，订阅方自行封送 UI）。
        ///
        /// <para>
        /// 步骤顺序刻意"由便宜到贵"：纯配置检查 → 本机网段 → ping → TCP →
        /// 协议读写。前面能定位的问题，不必等到超时。
        /// </para>
        /// </summary>
        /// <param name="target">目标设备</param>
        /// <param name="connectTimeoutMs">TCP 连接超时（建议 2000~3000）</param>
        /// <param name="readTimeoutMs">单条命令等待回包超时（建议 1200~2000）</param>
        /// <param name="progress">每步结果回调（可为 null）</param>
        /// <param name="ct">取消令牌</param>
        public static void Run(
            ProbeTarget target,
            int connectTimeoutMs,
            int readTimeoutMs,
            IProgress<ProbeStep> progress,
            CancellationToken ct)
        {
            if (target == null)
            {
                Report(progress, new ProbeStep
                {
                    Key = "config",
                    Title = "配置核对",
                    Level = ProbeLevel.Fail,
                    Detail = "没有选择要检测的设备。",
                    Advice = "先在左上角下拉框选择一台读写器。"
                });
                return;
            }

            connectTimeoutMs = Math.Max(300, connectTimeoutMs);
            readTimeoutMs = Math.Max(200, readTimeoutMs);

            // ① 配置核对（纯静态，0 成本）
            ProbeStep config = CheckConfig(target);
            Report(progress, config);
            if (config.Level == ProbeLevel.Fail) return;

            if (ct.IsCancellationRequested) return;

            // ② 本机网段
            ProbeStep subnet = CheckSubnet(target.Ip);
            Report(progress, subnet);

            if (ct.IsCancellationRequested) return;

            // ③ ping（失败只算警告：很多读写器默认禁 ICMP）
            ProbeStep ping = CheckPing(target.Ip, ct);
            Report(progress, ping);

            if (ct.IsCancellationRequested) return;

            // ④ TCP 端口
            ProbeStep tcp = CheckTcp(target.Ip, target.Port, connectTimeoutMs);
            Report(progress, tcp);

            if (ct.IsCancellationRequested) return;

            if (tcp.Level != ProbeLevel.Pass)
            {
                Report(progress, Skipped("firmware", "读取固件版本",
                    "TCP 端口没连上，协议层无法检测。"));
                Report(progress, Skipped("antenna", "读取工作天线",
                    "TCP 端口没连上，协议层无法检测。"));
                return;
            }

            // ⑤⑥ 协议层：一次连接里连做两条命令
            ProbeStep firmware = new ProbeStep
            {
                Key = "firmware",
                Title = "读取固件版本",
                Level = ProbeLevel.Running,
                Detail = "正在发送 0x72 命令…"
            };
            Report(progress, firmware);

            ProbeStep antenna = new ProbeStep
            {
                Key = "antenna",
                Title = "读取工作天线",
                Level = ProbeLevel.Running,
                Detail = "等待上一步完成…"
            };

            int detectedOffset;
            ProbeProtocol(target.Ip, target.Port, readTimeoutMs, firmware, antenna, ct, out detectedOffset);

            // 探针按标准口径能通，但生产配置的口径与设备实际不一致：提醒去改配置
            if (firmware.Level == ProbeLevel.Pass && target.ConfiguredLengthOffset != detectedOffset)
            {
                firmware.Level = ProbeLevel.Warn;
                firmware.Detail += "。注意：设备实际按「LEN+" + detectedOffset + "」应答，"
                                 + "而当前配置是「LEN+" + target.ConfiguredLengthOffset + "」，采集时帧会被切错。";
                firmware.Advice = "到「通用配置 → 帧格式」把「长度口径」改成 " + detectedOffset + "，或确认设备型号。";
            }

            Report(progress, firmware);
            if (firmware.Level == ProbeLevel.Pass)
                Report(progress, antenna);
            else
                Report(progress, Skipped("antenna", "读取工作天线",
                    "固件版本都没读到，先解决协议应答问题。"));
        }

        /// <summary>
        /// 把一组步骤汇总成一句人话结论。
        /// </summary>
        public static string BuildConclusion(IList<ProbeStep> steps, out ProbeLevel level, out string nextAction)
        {
            level = ProbeLevel.Pending;
            nextAction = null;

            if (steps == null || steps.Count == 0)
            {
                return "还没有开始检测。";
            }

            ProbeStep config = Find(steps, "config");
            ProbeStep subnet = Find(steps, "subnet");
            ProbeStep tcp = Find(steps, "tcp");
            ProbeStep firmware = Find(steps, "firmware");
            ProbeStep antenna = Find(steps, "antenna");

            if (config != null && config.Level == ProbeLevel.Fail)
            {
                level = ProbeLevel.Fail;
                nextAction = "先把设备 IP / 端口填对，再点一次「开始检测」。";
                return "配置不完整，检测没法继续。";
            }

            if (tcp == null || tcp.Level != ProbeLevel.Pass)
            {
                // 网段不对是最常见、也最容易自己修的一种
                if (subnet != null && string.Equals(subnet.Tag, "subnet-mismatch", StringComparison.Ordinal))
                {
                    level = ProbeLevel.Fail;
                    nextAction = "先把工控机网卡改成和设备同网段（见第 2 步的建议），再点一次「开始检测」。";
                    return "网络不通：工控机和读写器不在同一网段。";
                }

                level = ProbeLevel.Fail;
                nextAction = "按第 3、4 步的建议检查网线、供电和端口，再点一次「开始检测」。";
                return "网络不通：连不上设备的 TCP 端口。";
            }

            if (firmware == null || firmware.Level == ProbeLevel.Fail)
            {
                level = ProbeLevel.Fail;
                nextAction = "端口是通的，但设备不按 R2000 协议应答。把第 5 步的报文发给设备厂家确认型号与协议版本。";
                return "网络通了，但读写器不回应协议命令。";
            }

            if (firmware.Level == ProbeLevel.Warn)
            {
                level = ProbeLevel.Warn;
                nextAction = firmware.Advice ?? "按第 5 步的建议修改帧格式配置后重新检测。";
                return "设备能通讯，但当前配置的帧格式与设备不一致。";
            }

            if (antenna != null && antenna.Level == ProbeLevel.Pass)
            {
                level = ProbeLevel.Pass;
                nextAction = "通讯已经通了。切到下方「报文流」，点「开始抓包」就能看到实时收发。";
                return "通讯正常：网络、端口、协议、天线全部通过。";
            }

            level = ProbeLevel.Warn;
            nextAction = "固件能读到说明通讯正常，工作天线读不到可能是该型号不支持 0x75 命令，可忽略。";
            return "通讯基本正常，仅工作天线未能读出。";
        }

        // ==================== ① 配置 ====================

        private static ProbeStep CheckConfig(ProbeTarget t)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "config",
                Title = "配置核对",
                Level = ProbeLevel.Pass
            };

            if (string.IsNullOrWhiteSpace(t.Ip))
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = "设备「" + Safe(t.DeviceName) + "」没有填 IP 地址。";
                s.Advice = "打开「设备与通讯」页，编辑这台设备并填写 IP。";
                return s;
            }

            uint dummy;
            if (!TryParseIpv4(t.Ip, out dummy))
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = "IP「" + t.Ip + "」不是合法的 IPv4 地址。";
                s.Advice = "格式应为 192.168.0.178 这样四段数字，每段 0~255。";
                return s;
            }

            if (t.Port <= 0 || t.Port > 65535)
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = "端口「" + t.Port + "」不合法。";
                s.Advice = "R2000 模块出厂默认端口是 4001。";
                return s;
            }

            if (!t.Enabled)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = "设备「" + Safe(t.DeviceName) + "」在配置里是停用状态（" + t.Ip + " : " + t.Port + "）。";
                s.Advice = "停用的设备采集时不会连接。如果现场要用，先在「设备与通讯」页启用它。";
                return s;
            }

            s.Detail = "设备「" + Safe(t.DeviceName) + "」 → " + t.Ip + " : " + t.Port;
            if (t.MappedAntennas <= 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail += "（已启用，但还没有天线映射到工位）";
                s.Advice = "通讯正常也读不到业务数据：去「工位映射」页把天线口配到工位。";
            }
            else
            {
                s.Detail += "（已启用，" + t.MappedAntennas + " 个天线口已映射工位）";
            }
            return s;
        }

        // ==================== ② 本机网段 ====================

        /// <summary>
        /// 检查本机是否有网卡与目标同网段。
        /// <para>
        /// 不同网段不一定错（可以走网关/静态路由），所以最多判 Warn；
        /// 但现场 90% 的"连不上"都是工控机网卡没设对，这一步必须显眼。
        /// </para>
        /// </summary>
        private static ProbeStep CheckSubnet(string targetIp)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "subnet",
                Title = "本机网络环境",
                Level = ProbeLevel.Pass
            };

            uint targetValue;
            if (!TryParseIpv4(targetIp, out targetValue))
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = "无法解析目标 IP，跳过网段检查。";
                return s;
            }

            List<LocalNic> nics = GetLocalNics();
            if (nics.Count == 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = "本机没有找到已启用的 IPv4 网卡。";
                s.Advice = "检查网线是否插好，网卡是否被禁用。";
                return s;
            }

            LocalNic matched = null;
            for (int i = 0; i < nics.Count; i++)
            {
                uint maskValue;
                if (!TryParseIpv4(nics[i].Mask, out maskValue)) continue;
                uint localValue;
                if (!TryParseIpv4(nics[i].Address, out localValue)) continue;

                if ((localValue & maskValue) == (targetValue & maskValue))
                {
                    matched = nics[i];
                    break;
                }
            }

            if (matched != null)
            {
                s.Level = ProbeLevel.Pass;
                s.Detail = "本机 " + matched.Address + "/" + MaskToPrefix(matched.Mask) +
                           "（" + matched.Name + "）与 " + targetIp + " 同网段。";
                return s;
            }

            // 没命中：把本机现有网段列出来，让人一眼看出该改哪张网卡
            s.Level = ProbeLevel.Warn;
            s.Tag = "subnet-mismatch";
            s.Detail = "本机所有网卡都没有和 " + targetIp + " 同网段。";
            s.Advice = "把连接读写器的那张网卡改成 " + SuggestLocalIp(targetIp) +
                       "、掩码 255.255.255.0；或者确认设备实际 IP 是不是这个。";
            s.Evidence = "本机现有网卡：" + DescribeNics(nics);
            return s;
        }

        // ==================== ③ ping ====================

        private static ProbeStep CheckPing(string targetIp, CancellationToken ct)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "ping",
                Title = "物理连通（Ping）",
                Level = ProbeLevel.Warn
            };

            int ok = 0;
            long totalMs = 0;
            string lastError = null;

            try
            {
                using (Ping ping = new Ping())
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (ct.IsCancellationRequested) break;

                        try
                        {
                            PingReply reply = ping.Send(targetIp, 800);
                            if (reply != null && reply.Status == IPStatus.Success)
                            {
                                ok++;
                                totalMs += reply.RoundtripTime;
                            }
                            else if (reply != null)
                            {
                                lastError = reply.Status.ToString();
                            }
                        }
                        catch (Exception ex)
                        {
                            lastError = ex.Message;
                        }

                        if (i < 2) Thread.Sleep(120);
                    }
                }
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }

            if (ok == 3)
            {
                s.Level = ProbeLevel.Pass;
                s.Detail = "收到 3/3 个 ICMP 应答，平均 " + (totalMs / 3) + " ms。";
                return s;
            }

            if (ok > 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = "只收到 " + ok + "/3 个 ICMP 应答，网络可能不稳定。";
                s.Advice = "换一根网线或换交换机端口；检查是否有 IP 冲突。";
                return s;
            }

            // 全不通不算失败：R2000 模块和很多工业交换机默认禁 ICMP
            s.Level = ProbeLevel.Warn;
            s.Detail = "ICMP 无应答" + (string.IsNullOrEmpty(lastError) ? "。" : "（" + lastError + "）。");
            s.Advice = "很多读写器默认禁 ping，这不代表不通——继续看下一步的 TCP 端口检测。";
            return s;
        }

        // ==================== ④ TCP 端口 ====================

        private static ProbeStep CheckTcp(string targetIp, int port, int connectTimeoutMs)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "tcp",
                Title = "TCP 端口 " + port,
                Level = ProbeLevel.Fail
            };

            TcpClient tcp = new TcpClient();
            try
            {
                long start = Environment.TickCount;
                string error;
                bool connected = TimeoutConnector.TryConnect(tcp, targetIp, port, connectTimeoutMs, out error);
                long cost = Environment.TickCount - start;

                if (connected)
                {
                    s.Level = ProbeLevel.Pass;
                    s.Detail = "TCP 连接成功，耗时 " + cost + " ms。";
                    return s;
                }

                s.Detail = "TCP 连接失败：" + Safe(error);
                s.Advice = BuildTcpAdvice(error);
                return s;
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private static string BuildTcpAdvice(string error)
        {
            string e = (error ?? "").ToLowerInvariant();

            if (e.IndexOf("拒绝") >= 0 || e.IndexOf("refused") >= 0)
                return "目标主机是活的，但该端口没有服务在监听。确认端口号（R2000 默认 4001）和设备是否已完成启动。";

            if (e.IndexOf("超时") >= 0 || e.IndexOf("timeout") >= 0)
                return "最常见的原因是网段不对、网线/交换机不通、设备没上电（12V 单独供电），或被防火墙拦截。先确认前两步。";

            if (e.IndexOf("无法访问") >= 0 || e.IndexOf("unreachable") >= 0)
                return "路由不可达。工控机与设备不在同一网段时，需要网关或静态路由。";

            return "检查网线、交换机端口、设备供电（12V）和工控机防火墙。";
        }

        // ==================== ⑤⑥ 协议层 ====================

        /// <summary>
        /// 一次 TCP 连接里连发两条只读命令（0x72 固件、0x75 工作天线）。
        /// <para>
        /// 复用连接是有意的：每次新建连接都要重新握手，既慢又会掩盖
        /// "第一条能通、第二条断"这种半死状态。
        /// </para>
        /// </summary>
        private static void ProbeProtocol(
            string ip, int port, int readTimeoutMs,
            ProbeStep firmware, ProbeStep antenna, CancellationToken ct, out int detectedOffset)
        {
            detectedOffset = 2;     // 探不到时按标准口径
            TcpClient tcp = new TcpClient();
            try
            {
                string connectError;
                if (!TimeoutConnector.TryConnect(tcp, ip, port, 2500, out connectError))
                {
                    firmware.Level = ProbeLevel.Fail;
                    firmware.Detail = "建立 TCP 连接失败：" + Safe(connectError);
                    return;
                }

                tcp.ReceiveTimeout = readTimeoutMs;
                tcp.SendTimeout = readTimeoutMs;

                using (NetworkStream stream = tcp.GetStream())
                {
                    // ---- 0x72 读固件版本 ----
                    byte[] request = BuildStandardFrame(ReaderAddress, CmdGetFirmware, null);
                    string format;
                    bool checksumOk;
                    byte[] reply = Transact(stream, request, readTimeoutMs, out format, out checksumOk, out detectedOffset, ct);

                    if (ct.IsCancellationRequested)
                    {
                        firmware.Level = ProbeLevel.Skip;
                        firmware.Detail = "已取消。";
                        return;
                    }

                    if (reply == null)
                    {
                        firmware.Level = ProbeLevel.Fail;
                        firmware.Detail = "已发出 0x72 读固件命令，但在 " + readTimeoutMs + " ms 内没有收到任何回包。";
                        firmware.Advice = "TCP 端口是通的，但设备不回应协议命令。可能是端口被别的服务占用、设备型号不是 R2000 兼容协议，或设备还在启动中。";
                        firmware.Evidence = "发送：" + ToHex(request);
                        return;
                    }

                    firmware.Evidence = "发送：" + ToHex(request) + "\r\n接收：" + ToHex(reply) +
                                        "\r\n帧长口径：" + format + "；校验：" + (checksumOk ? "两补数校验通过" : "不匹配");
                    firmware.Detail = DescribeFirmware(reply, format);

                    if (reply.Length >= MinFrameLength && reply[3] == CmdGetFirmware && reply.Length - 5 >= 2)
                        firmware.Level = ProbeLevel.Pass;
                    else
                    {
                        firmware.Level = ProbeLevel.Fail;
                        firmware.Advice = "设备有回包但内容对不上 0x72 应答格式。把上面的十六进制报文发给厂家确认协议。";
                    }

                    if (firmware.Level != ProbeLevel.Pass) return;
                    if (ct.IsCancellationRequested) return;

                    // ---- 0x75 读工作天线 ----
                    antenna.Level = ProbeLevel.Running;
                    antenna.Detail = "正在发送 0x75 命令…";

                    byte[] antReq = BuildStandardFrame(ReaderAddress, CmdGetWorkAntenna, null);
                    string antFormat;
                    bool antChecksumOk;
                    int antOffset;
                    byte[] antReply = Transact(stream, antReq, readTimeoutMs, out antFormat, out antChecksumOk, out antOffset, ct);

                    if (antReply == null)
                    {
                        antenna.Level = ProbeLevel.Warn;
                        antenna.Detail = "0x75 读工作天线没有回包（部分型号不实现该命令）。";
                        antenna.Advice = "这一条不影响采集，可以忽略。";
                        antenna.Evidence = "发送：" + ToHex(antReq);
                        return;
                    }

                    antenna.Evidence = "发送：" + ToHex(antReq) + "\r\n接收：" + ToHex(antReply) +
                                       "\r\n帧长口径：" + antFormat + "；校验：" + (antChecksumOk ? "两补数校验通过" : "不匹配");

                    if (antReply.Length >= MinFrameLength && antReply[3] == CmdGetWorkAntenna && antReply.Length - 5 >= 1)
                    {
                        antenna.Level = ProbeLevel.Pass;
                        antenna.Detail = "当前工作天线口：" + (antReply[4] + 1) + "（原始值 0x" + antReply[4].ToString("X2") + "）。";
                    }
                    else
                    {
                        antenna.Level = ProbeLevel.Warn;
                        antenna.Detail = "有回包，但内容不是标准的工作天线下标。";
                        antenna.Advice = "不影响采集，可忽略。";
                    }
                }
            }
            catch (Exception ex)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Detail = "协议检测异常：" + ex.Message;
                firmware.Advice = "把这条错误信息和上面的报文一起发给厂家。";
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private static string DescribeFirmware(byte[] reply, string format)
        {
            int dataLen = reply.Length - MinFrameLength;

            if (dataLen >= 2)
            {
                return "设备应答正常：固件版本 V" + reply[4] + "." + reply[5] +
                       "（" + format + "）。";
            }

            if (dataLen == 1)
            {
                return "设备返回错误码 0x" + reply[4].ToString("X2") + "（" + format + "）。";
            }

            return "收到 " + reply.Length + " 字节回包，但数据区长度异常（" + format + "）。";
        }

        // ==================== 帧构造与解析 ====================

        /// <summary>
        /// 按 <b>官方 R2000 口径</b>组帧：<c>LEN = ADDR + CMD + DATA 的字节数</c>，
        /// 整帧 = LEN + 2；校验 = <c>(~(前面所有字节之和) + 1) &amp; 0xFF</c>。
        ///
        /// <para>
        /// 例：读固件版本 = <c>A0 03 01 72 EA</c>（5 字节）。
        /// 若按项目现有 <c>LEN = 总长 − 1</c> 解析，这帧会被切成 4 字节，
        /// 校验字节 EA 被当成垃圾丢掉——这正是本探针要现场验证的差异。
        /// </para>
        /// </summary>
        /// <summary>探针用的标准 R2000 帧格式（LEN = ADDR + CMD + DATA + CHECK，校验从帧头起算）。</summary>
        private static readonly FrameFormatSettings Standard = new FrameFormatSettings();

        /// <summary>两补数校验器（与 Domain 的算法实现同一份代码）。</summary>
        private static readonly ChecksumNegSum8 NegSum8 = new ChecksumNegSum8();

        public static byte[] BuildStandardFrame(byte address, byte command, byte[] data)
        {
            return ReaderFrame.Build(address, command, data, Standard, NegSum8);
        }

        /// <summary>
        /// 发一条命令并读一帧回包。
        /// <para>
        /// <paramref name="format"/> 会报告实际命中的帧长口径：
        /// <c>标准 R2000（LEN+2）</c> 或 <c>LEN+1</c>。这个信息比"通/不通"更值钱——
        /// 它直接决定生产链路的帧格式该怎么配。
        /// </para>
        /// </summary>
        private static byte[] Transact(
            NetworkStream stream, byte[] request, int timeoutMs,
            out string format, out bool checksumOk, out int lengthOffset, CancellationToken ct)
        {
            format = null;
            checksumOk = false;
            lengthOffset = 2;

            try
            {
                stream.Write(request, 0, request.Length);
                stream.Flush();
            }
            catch
            {
                return null;
            }

            return ReadFrame(stream, timeoutMs, out format, out checksumOk, out lengthOffset, ct);
        }

        /// <summary>
        /// 从流里读出完整一帧。
        ///
        /// <para>
        /// 判定顺序（这是全类最需要小心的地方）：<br/>
        /// ① 先按 <c>LEN+1</c> 检查——若已收齐且两补数校验命中，立即采纳（兼容旧口径设备）；<br/>
        /// ② 再等 <c>LEN+2</c>——收齐且校验命中则采纳（标准 R2000）；<br/>
        /// ③ 两者都不命中时，回退到 <c>LEN+2</c> 并标记"校验不匹配"，让上层如实报告。
        /// </para>
        ///
        /// <para>
        /// 不能一上来就死等 LEN+2：如果设备真的用 LEN+1，会永远等那多出来的 1 字节，
        /// 把"其实通了"误报成"没回包"。
        /// </para>
        /// </summary>
        private static byte[] ReadFrame(
            NetworkStream stream, int timeoutMs,
            out string format, out bool checksumOk, out int lengthOffset, CancellationToken ct)
        {
            format = null;
            checksumOk = false;
            lengthOffset = 2;

            List<byte> buffer = new List<byte>(64);
            byte[] chunk = new byte[256];
            long deadline = Environment.TickCount + Math.Max(200, timeoutMs);

            while (Environment.TickCount < deadline)
            {
                if (ct.IsCancellationRequested) return null;

                int remain = (int)(deadline - Environment.TickCount);
                if (remain <= 0) break;

                try
                {
                    stream.ReadTimeout = Math.Max(50, Math.Min(remain, 400));
                    int n = stream.Read(chunk, 0, chunk.Length);
                    if (n <= 0) break;

                    for (int i = 0; i < n; i++)
                        buffer.Add(chunk[i]);
                }
                catch (IOException)
                {
                    // 读超时是正常路径：继续循环直到总 deadline
                    continue;
                }
                catch
                {
                    break;
                }

                // 丢掉帧头之前的噪声（设备上电时可能吐半帧）
                int start = buffer.IndexOf(Header);
                if (start < 0)
                {
                    buffer.Clear();
                    continue;
                }
                if (start > 0)
                    buffer.RemoveRange(0, start);

                if (buffer.Count < 2) continue;

                int len = buffer[1];
                if (len < 3 || len > MaxFrameLength) { buffer.Clear(); continue; }

                // ① LEN+1 候选
                if (buffer.Count >= len + 1)
                {
                    byte[] small = CopyRange(buffer, 0, len + 1);
                    if (NegSum8.ComputeByte(small, 0, small.Length - 1) == small[small.Length - 1])
                    {
                        format = "LEN+1";
                        checksumOk = true;
                        lengthOffset = 1;
                        return small;
                    }
                }

                // ② LEN+2 候选（标准 R2000）
                if (buffer.Count >= len + 2)
                {
                    byte[] standard = CopyRange(buffer, 0, len + 2);
                    if (NegSum8.ComputeByte(standard, 0, standard.Length - 1) == standard[standard.Length - 1])
                    {
                        format = "标准 R2000（LEN+2）";
                        checksumOk = true;
                        lengthOffset = 2;
                        return standard;
                    }

                    // ③ 长度够了但校验不符：回退标准口径，如实标记
                    format = "标准 R2000（LEN+2）";
                    checksumOk = false;
                    return standard;
                }
            }

            return null;
        }

        private static byte[] CopyRange(List<byte> source, int start, int count)
        {
            byte[] result = new byte[count];
            for (int i = 0; i < count; i++)
                result[i] = source[start + i];
            return result;
        }

        // ==================== 本机网卡 ====================

        private sealed class LocalNic
        {
            public string Name { get; set; }
            public string Address { get; set; }
            public string Mask { get; set; }
        }

        private static List<LocalNic> GetLocalNics()
        {
            List<LocalNic> list = new List<LocalNic>();

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface ni = nics[i];
                    if (ni == null) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;

                    IPInterfaceProperties props;
                    try { props = ni.GetIPProperties(); }
                    catch { continue; }
                    if (props == null) continue;

                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua == null) continue;
                        if (ua.Address == null || ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (ua.IPv4Mask == null) continue;

                        list.Add(new LocalNic
                        {
                            Name = ni.Name,
                            Address = ua.Address.ToString(),
                            Mask = ua.IPv4Mask.ToString()
                        });
                    }
                }
            }
            catch
            {
                // 枚举网卡失败不应该让体检崩溃，返回已拿到的部分
            }

            return list;
        }

        private static string DescribeNics(List<LocalNic> nics)
        {
            if (nics == null || nics.Count == 0) return "（无）";

            List<string> parts = new List<string>();
            for (int i = 0; i < nics.Count; i++)
            {
                parts.Add(nics[i].Address + "/" + MaskToPrefix(nics[i].Mask) + "（" + nics[i].Name + "）");
            }
            return string.Join("、", parts.ToArray());
        }

        /// <summary>把 <c>255.255.255.0</c> 转成 <c>24</c>，只为显示好看。</summary>
        private static string MaskToPrefix(string mask)
        {
            uint value;
            if (!TryParseIpv4(mask, out value)) return mask;

            int bits = 0;
            for (int i = 31; i >= 0; i--)
            {
                if ((value & (1u << i)) != 0) bits++;
                else break;
            }
            return bits.ToString();
        }

        private static string SuggestLocalIp(string targetIp)
        {
            string[] parts = (targetIp ?? "").Split('.');
            if (parts.Length == 4)
                return parts[0] + "." + parts[1] + "." + parts[2] + ".100";

            return "192.168.0.100";
        }

        // ==================== 小工具 ====================

        private static bool TryParseIpv4(string text, out uint value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            IPAddress ip;
            if (!IPAddress.TryParse(text, out ip)) return false;

            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return false;

            value = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            return true;
        }

        private static string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";

            System.Text.StringBuilder sb = new System.Text.StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("X2"));
            }
            return sb.ToString();
        }

        private static ProbeStep Find(IList<ProbeStep> steps, string key)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i] != null && string.Equals(steps[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return steps[i];
            }
            return null;
        }

        private static ProbeStep Skipped(string key, string title, string reason)
        {
            return new ProbeStep
            {
                Key = key,
                Title = title,
                Level = ProbeLevel.Skip,
                Detail = reason,
                Advice = null
            };
        }

        private static void Report(IProgress<ProbeStep> progress, ProbeStep step)
        {
            if (progress == null || step == null) return;
            try { progress.Report(step); } catch { }
        }

        private static string Safe(string text)
        {
            return text == null ? "" : text;
        }
    }
}
