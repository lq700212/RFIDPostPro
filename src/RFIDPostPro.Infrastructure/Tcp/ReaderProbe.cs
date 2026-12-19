using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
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
        /// <para>只在独立探针通道有意义；复用生产连接时生产解析器已经验过口径。</para>
        /// </summary>
        public int ConfiguredLengthOffset { get; set; }

        /// <summary>
        /// 是否串口设备。串口没有 IP/端口，网段、ping、TCP 三步都不适用；
        /// 体检只能复用生产连接（串口字节链路就在 ReaderClient 里）。
        /// </summary>
        public bool IsSerial { get; set; }
    }

    /// <summary>
    /// 读写器通讯体检（调试助手的后台引擎）。
    ///
    /// <para>
    /// 【两条通道：优先复用生产连接】<br/>
    /// 体检的目的是回答"<b>现在这条采集链路健不健康</b>"，所以只要生产客户端可用
    /// （设备已启用、已按当前配置创建，目标 IP/端口与配置一致），协议步骤就直接
    /// 走 <see cref="IReaderClient.Transact"/>——和轮询共用同一条 TCP、同一把 IO 锁、
    /// 同一套应答过滤。体检通过 = 生产链路能正常完成协议事务，不存在
    /// "体检走另一条连接所以结论不作数"的问题。<br/>
    /// 生产客户端不存在（设备停用 / 还没启动采集 / 手动输入了别的 IP）时，
    /// 才退回独立探针：自己建一条 TCP，用标准 R2000 帧判断"设备本身怎么说"。
    /// 独立探针只用于设备不在线时的诊断，不参与"生产链路是否健康"的结论。
    /// </para>
    ///
    /// <para>
    /// 【为什么独立探针还要保留】<br/>
    /// 生产配置的帧格式如果写错了（例如 LEN 口径差 1 字节），生产连接会一直超时，
    /// 此时只有独立探针能告诉现场"设备其实有回包、它说的是 LEN+2"。
    /// 这是采集坏掉之后才用的诊断手段，不能反过来当成日常体检的主通道——
    /// 部分读写器内部只有一条命令通道，双连接会互相抢应答（现场已实测）。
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
        /// <param name="connectTimeoutMs">TCP 连接超时（建议 2000~3000；复用生产连接时不使用）</param>
        /// <param name="readTimeoutMs">单条命令等待回包超时（建议 1200~2000）</param>
        /// <param name="progress">每步结果回调（可为 null）</param>
        /// <param name="ct">取消令牌</param>
        /// <param name="productionClient">
        /// 生产采集客户端（<c>AppHost.FindReaderClient</c>）。非空且目标与它匹配时，
        /// 协议步骤直接复用这条连接；null = 设备没在运行，走独立探针。
        /// </param>
        /// <param name="productionSettings">
        /// 生产读写器配置（帧格式 / 命令模板 / 设备地址）。复用生产连接时用它组帧，
        /// 保证体检发的就是生产平时发的命令。
        /// </param>
        public static void Run(
            ProbeTarget target,
            int connectTimeoutMs,
            int readTimeoutMs,
            IProgress<ProbeStep> progress,
            CancellationToken ct,
            IReaderClient productionClient = null,
            ReaderSettings productionSettings = null)
        {
            if (target == null)
            {
                Report(progress, new ProbeStep
                {
                    Key = "config",
                    Title = LocCore.T("配置核对"),
                    Level = ProbeLevel.Fail,
                    Detail = LocCore.T("没有选择要检测的设备。"),
                    Advice = LocCore.T("先在左上角下拉框选择一台读写器。")
                });
                return;
            }

            connectTimeoutMs = Math.Max(300, connectTimeoutMs);
            readTimeoutMs = Math.Max(200, readTimeoutMs);

            // 能复用生产连接就复用：体检结论直接代表采集链路的真实状态。
            // 拿不到生产客户端、或目标 IP 被手改成别的设备时，才退回独立探针。
            IReaderClient live = ResolveProductionClient(target, productionClient);
            if (live != null && productionSettings == null) live = null;
            bool viaProduction = live != null;

            // ① 配置核对（纯静态，0 成本）
            ProbeStep config = CheckConfig(target, viaProduction);
            Report(progress, config);
            if (config.Level == ProbeLevel.Fail) return;

            if (ct.IsCancellationRequested) return;

            // ② 本机网段（串口没有 IP，不适用）
            if (target.IsSerial)
                Report(progress, Skipped("subnet", LocCore.T("本机网络环境"), LocCore.T("串口设备，不需要网段检查。")));
            else
                Report(progress, CheckSubnet(target.Ip));

            if (ct.IsCancellationRequested) return;

            // ③ ping（失败只算警告：很多读写器默认禁 ICMP；串口不适用）
            if (target.IsSerial)
                Report(progress, Skipped("ping", LocCore.T("物理连通（Ping）"), LocCore.T("串口设备，不需要 ping。")));
            else
                Report(progress, CheckPing(target.Ip, ct));

            if (ct.IsCancellationRequested) return;

            // ④ 连接：生产链路看客户端状态（必要时重连），独立探针才另开 TCP
            ProbeStep tcp = viaProduction
                ? CheckProductionLink(target, live)
                : CheckTcp(target.Ip, target.Port, connectTimeoutMs);
            Report(progress, tcp);

            if (ct.IsCancellationRequested) return;

            if (tcp.Level != ProbeLevel.Pass)
            {
                string reason = LocCore.T("连接没建立，协议层无法检测。");
                Report(progress, Skipped("firmware", LocCore.T("读取固件版本"), reason));
                Report(progress, Skipped("antenna", LocCore.T("读取工作天线"), reason));
                return;
            }

            // ⑤⑥ 协议层：有生产连接就在它上面跑，没有才用独立连接
            ProbeStep firmware = new ProbeStep
            {
                Key = "firmware",
                Title = LocCore.T("读取固件版本"),
                Level = ProbeLevel.Running,
                Detail = LocCore.T("正在发送 0x72 命令…")
            };
            Report(progress, firmware);

            ProbeStep antenna = new ProbeStep
            {
                Key = "antenna",
                Title = LocCore.T("读取工作天线"),
                Level = ProbeLevel.Running,
                Detail = LocCore.T("等待上一步完成…")
            };

            if (viaProduction)
            {
                ProbeProtocolViaClient(live, productionSettings, readTimeoutMs,
                    firmware, antenna, ct);
            }
            else
            {
                int detectedOffset;
                ProbeProtocol(target.Ip, target.Port, readTimeoutMs, firmware, antenna, ct, out detectedOffset);

                // 探针按标准口径能通，但生产配置的口径与设备实际不一致：提醒去改配置
                if (firmware.Level == ProbeLevel.Pass && target.ConfiguredLengthOffset != detectedOffset)
                {
                    firmware.Level = ProbeLevel.Warn;
                    firmware.Detail += LocCore.F("。注意：设备实际按「LEN+{0}」应答，而当前配置是「LEN+{1}」，采集时帧会被切错。",
                        detectedOffset, target.ConfiguredLengthOffset);
                    firmware.Advice = LocCore.F("到「通用配置 → 帧格式」把「长度口径」改成 {0}，或确认设备型号。", detectedOffset);
                }
            }

            Report(progress, firmware);
            if (firmware.Level == ProbeLevel.Pass)
                Report(progress, antenna);
            else
                Report(progress, Skipped("antenna", LocCore.T("读取工作天线"),
                    LocCore.T("固件版本都没读到，先解决协议应答问题。")));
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
                return LocCore.T("还没有开始检测。");
            }

            ProbeStep config = Find(steps, "config");
            ProbeStep subnet = Find(steps, "subnet");
            ProbeStep tcp = Find(steps, "tcp");
            ProbeStep firmware = Find(steps, "firmware");
            ProbeStep antenna = Find(steps, "antenna");

            // 这次体检走的是不是生产采集连接（第 4 步打的标记）
            bool viaProduction = tcp != null && string.Equals(tcp.Tag, "via-production", StringComparison.Ordinal);

            if (config != null && config.Level == ProbeLevel.Fail)
            {
                level = ProbeLevel.Fail;
                nextAction = LocCore.T("先把设备 IP / 端口填对，再点一次「开始检测」。");
                return LocCore.T("配置不完整，检测没法继续。");
            }

            if (tcp == null || tcp.Level != ProbeLevel.Pass)
            {
                // 这次体检用的是设备现有连接：它不可用就说明设备现在确实连不上
                if (viaProduction)
                {
                    level = ProbeLevel.Fail;
                    nextAction = LocCore.T("连接当前不可用。先看「设备与通讯」页和运行日志里的断线原因，恢复后再体检。");
                    return LocCore.T("连接不可用：现在连不上设备。");
                }

                // 网段不对是最常见、也最容易自己修的一种
                if (subnet != null && string.Equals(subnet.Tag, "subnet-mismatch", StringComparison.Ordinal))
                {
                    level = ProbeLevel.Fail;
                    nextAction = LocCore.T("先把工控机网卡改成和设备同网段（见第 2 步的建议），再点一次「开始检测」。");
                    return LocCore.T("网络不通：工控机和读写器不在同一网段。");
                }

                level = ProbeLevel.Fail;
                nextAction = LocCore.T("按第 3、4 步的建议检查网线、供电和端口，再点一次「开始检测」。");
                return LocCore.T("网络不通：连不上设备的 TCP 端口。");
            }

            if (firmware == null || firmware.Level == ProbeLevel.Fail)
            {
                level = ProbeLevel.Fail;

                if (firmware != null && string.Equals(firmware.Tag, "production-failed", StringComparison.Ordinal))
                {
                    nextAction = LocCore.T("连接是通的，但设备没有正常应答协议命令。看下方「报文流」抓包确认设备到底有没有回包：有回包多半是帧格式/命令模板配错，没回包再查设备与网线。");
                    return LocCore.T("连接是通的，但设备没有正常应答协议命令。");
                }

                if (firmware != null && string.Equals(firmware.Tag, "reply-mismatch", StringComparison.Ordinal))
                {
                    nextAction = LocCore.T("设备有应答，但回的不是 0x72（收到的是别的命令的报文）。先停止采集，再点一次「开始检测」；停采集后仍这样，把第 5 步报文发厂家。");
                    return LocCore.T("端口通了，但收到的不是 0x72 的应答（是别的命令的报文）。");
                }

                nextAction = LocCore.T("端口是通的，但设备不按 R2000 协议应答。先停止采集后重试；仍失败再把第 5 步的报文发给设备厂家确认型号与协议版本。");
                return LocCore.T("网络通了，但读写器不回应协议命令。");
            }

            if (firmware.Level == ProbeLevel.Warn)
            {
                level = ProbeLevel.Warn;
                nextAction = firmware.Advice ?? LocCore.T("按第 5 步的建议修改帧格式配置后重新检测。");
                return LocCore.T("设备能通讯，但当前配置的帧格式与设备不一致。");
            }

            if (antenna != null && antenna.Level == ProbeLevel.Pass)
            {
                level = ProbeLevel.Pass;
                nextAction = LocCore.T("通讯已经通了。切到下方「报文流」，点「开始抓包」就能看到实时收发。");
                return LocCore.T("通讯正常：网络、端口、协议、天线全部通过。");
            }

            level = ProbeLevel.Warn;
            nextAction = LocCore.T("固件能读到说明通讯正常，工作天线读不到可能是该型号不支持 0x75 命令，可忽略。");
            return LocCore.T("通讯基本正常，仅工作天线未能读出。");
        }

        // ==================== ① 配置 ====================

        private static ProbeStep CheckConfig(ProbeTarget t, bool viaProduction)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "config",
                Title = LocCore.T("配置核对"),
                Level = ProbeLevel.Pass
            };

            // 串口设备没有 IP / 端口，只能复用生产连接体检（串口链路就在 ReaderClient 里）
            if (t.IsSerial)
            {
                if (!t.Enabled)
                {
                    s.Level = ProbeLevel.Warn;
                    s.Detail = LocCore.F("串口设备「{0}」在配置里是停用状态。", Safe(t.DeviceName));
                    s.Advice = LocCore.T("停用的设备采集时不会连接。如果现场要用，先在「设备与通讯」页启用它。");
                    return s;
                }

                s.Detail = LocCore.F("串口设备「{0}」。", Safe(t.DeviceName));
                if (!viaProduction)
                {
                    s.Level = ProbeLevel.Fail;
                    s.Advice = LocCore.T("串口没有 IP，需要设备已启动才能检测：先启动采集（确认设备已启用），再点「开始检测」。");
                }
                return s;
            }

            if (string.IsNullOrWhiteSpace(t.Ip))
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = LocCore.F("设备「{0}」没有填 IP 地址。", Safe(t.DeviceName));
                s.Advice = LocCore.T("打开「设备与通讯」页，编辑这台设备并填写 IP。");
                return s;
            }

            uint dummy;
            if (!TryParseIpv4(t.Ip, out dummy))
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = LocCore.F("IP「{0}」不是合法的 IPv4 地址。", t.Ip);
                s.Advice = LocCore.T("格式应为 192.168.0.178 这样四段数字，每段 0~255。");
                return s;
            }

            if (t.Port <= 0 || t.Port > 65535)
            {
                s.Level = ProbeLevel.Fail;
                s.Detail = LocCore.F("端口「{0}」不合法。", t.Port);
                s.Advice = LocCore.T("R2000 模块出厂默认端口是 4001。");
                return s;
            }

            if (!t.Enabled)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = LocCore.F("设备「{0}」在配置里是停用状态（{1} : {2}）。", Safe(t.DeviceName), t.Ip, t.Port);
                s.Advice = LocCore.T("停用的设备采集时不会连接。如果现场要用，先在「设备与通讯」页启用它。");
                return s;
            }

            s.Detail = LocCore.F("设备「{0}」 → {1} : {2}", Safe(t.DeviceName), t.Ip, t.Port);
            if (t.MappedAntennas <= 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail += LocCore.T("（已启用，但还没有天线映射到工位）");
                s.Advice = LocCore.T("通讯正常也读不到业务数据：去「工位映射」页把天线口配到工位。");
            }
            else
            {
                s.Detail += LocCore.F("（已启用，{0} 个天线口已映射工位）", t.MappedAntennas);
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
                Title = LocCore.T("本机网络环境"),
                Level = ProbeLevel.Pass
            };

            uint targetValue;
            if (!TryParseIpv4(targetIp, out targetValue))
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = LocCore.T("无法解析目标 IP，跳过网段检查。");
                return s;
            }

            List<LocalNic> nics = GetLocalNics();
            if (nics.Count == 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = LocCore.T("本机没有找到已启用的 IPv4 网卡。");
                s.Advice = LocCore.T("检查网线是否插好，网卡是否被禁用。");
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
                s.Detail = LocCore.F("本机 {0}/{1}（{2}）与 {3} 同网段。",
                    matched.Address, MaskToPrefix(matched.Mask), matched.Name, targetIp);
                return s;
            }

            // 没命中：把本机现有网段列出来，让人一眼看出该改哪张网卡
            s.Level = ProbeLevel.Warn;
            s.Tag = "subnet-mismatch";
            s.Detail = LocCore.F("本机所有网卡都没有和 {0} 同网段。", targetIp);
            s.Advice = LocCore.F("把连接读写器的那张网卡改成 {0}、掩码 255.255.255.0；或者确认设备实际 IP 是不是这个。",
                SuggestLocalIp(targetIp));
            s.Evidence = LocCore.F("本机现有网卡：{0}", DescribeNics(nics));
            return s;
        }

        // ==================== ③ ping ====================

        private static ProbeStep CheckPing(string targetIp, CancellationToken ct)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "ping",
                Title = LocCore.T("物理连通（Ping）"),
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
                s.Detail = LocCore.F("收到 3/3 个 ICMP 应答，平均 {0} ms。", totalMs / 3);
                return s;
            }

            if (ok > 0)
            {
                s.Level = ProbeLevel.Warn;
                s.Detail = LocCore.F("只收到 {0}/3 个 ICMP 应答，网络可能不稳定。", ok);
                s.Advice = LocCore.T("换一根网线或换交换机端口；检查是否有 IP 冲突。");
                return s;
            }

            // 全不通不算失败：R2000 模块和很多工业交换机默认禁 ICMP
            s.Level = ProbeLevel.Warn;
            s.Detail = string.IsNullOrEmpty(lastError)
                ? LocCore.T("ICMP 无应答。")
                : LocCore.F("ICMP 无应答（{0}）。", lastError);
            s.Advice = LocCore.T("很多读写器默认禁 ping，这不代表不通——继续看下一步的 TCP 端口检测。");
            return s;
        }

        // ==================== ④ 连接检查 ====================

        /// <summary>
        /// 判断这次体检能否复用生产采集连接。
        /// <para>
        /// 只有"目标就是这台生产设备"时才复用：设备能对上，且手输的 IP/端口与生产配置一致。
        /// 现场允许在界面上改 IP 探测另一台设备，改过就不能拿原设备的生产连接冒充——
        /// 那样体检通过反而会误导（测的是 A 设备，生产连的是 B 设备）。
        /// </para>
        /// </summary>
        private static IReaderClient ResolveProductionClient(ProbeTarget t, IReaderClient client)
        {
            if (t == null || client == null || client.Config == null) return null;

            ReaderConfig cfg = client.Config;

            if (t.IsSerial)
                return cfg.TransportValue == ReaderTransport.Serial ? client : null;

            if (cfg.TransportValue == ReaderTransport.Serial) return null;

            string configuredIp = (cfg.Ip ?? "").Trim();
            string targetIp = (t.Ip ?? "").Trim();
            if (!string.Equals(configuredIp, targetIp, StringComparison.Ordinal)) return null;

            return cfg.Port == t.Port ? client : null;
        }

        /// <summary>
        /// 生产链路连接检查：优先用现有连接，断了就调 <see cref="IReaderClient.EnsureConnected"/> 尝试恢复。
        /// <para>
        /// 【为什么不另开 TCP】读写器内部往往只有一条命令通道，另开连接会和采集抢应答；
        /// 而且独立连接通了也证明不了生产连接是好的。体检要回答的是"生产链路现在能不能用"，
        /// 所以这里只检查/恢复那条唯一的采集连接。
        /// </para>
        /// </summary>
        private static ProbeStep CheckProductionLink(ProbeTarget t, IReaderClient client)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "tcp",
                Title = t.IsSerial ? LocCore.T("串口连接") : LocCore.T("TCP 连接"),
                Level = ProbeLevel.Fail,
                Tag = "via-production"
            };

            bool connected;
            try { connected = client.IsConnected; }
            catch { connected = false; }

            if (connected)
            {
                s.Level = ProbeLevel.Pass;
                s.Detail = t.IsSerial
                    ? LocCore.F("连接正常（{0}）。", Safe(t.DeviceName))
                    : LocCore.F("连接正常（{0} : {1}）。", t.Ip, t.Port);
                return s;
            }

            long start = Environment.TickCount;
            bool ok;
            try
            {
                ok = client.EnsureConnected();
            }
            catch (Exception ex)
            {
                s.Detail = LocCore.F("连接不可用：{0}", Safe(ex.Message));
                s.Advice = LocCore.T("先看「设备与通讯」页的断线原因和运行日志。");
                return s;
            }
            long cost = Environment.TickCount - start;

            if (ok)
            {
                s.Level = ProbeLevel.Pass;
                s.Detail = LocCore.F("连接原来断着，已自动重连成功，耗时 {0} ms。", cost);
                return s;
            }

            s.Detail = LocCore.F("连接不可用：{0}", Safe(client.LastError ?? LocCore.T("连接失败")));
            s.Advice = BuildTcpAdvice(client.LastError);
            return s;
        }

        // ==================== ④ 独立探针：TCP 端口 ====================

        private static ProbeStep CheckTcp(string targetIp, int port, int connectTimeoutMs)
        {
            ProbeStep s = new ProbeStep
            {
                Key = "tcp",
                Title = LocCore.F("TCP 端口 {0}", port),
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
                    s.Detail = LocCore.F("TCP 连接成功，耗时 {0} ms。", cost);
                    return s;
                }

                s.Detail = LocCore.F("TCP 连接失败：{0}", Safe(error));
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

            // 这些中文关键字匹配的是 .NET 中文系统的异常文本（SocketError 描述），属技术判断，不翻译
            if (e.IndexOf("拒绝") >= 0 || e.IndexOf("refused") >= 0)
                return LocCore.T("目标主机是活的，但该端口没有服务在监听。确认端口号（R2000 默认 4001）和设备是否已完成启动。");

            if (e.IndexOf("超时") >= 0 || e.IndexOf("timeout") >= 0)
                return LocCore.T("最常见的原因是网段不对、网线/交换机不通、设备没上电（12V 单独供电），或被防火墙拦截。先确认前两步。");

            if (e.IndexOf("无法访问") >= 0 || e.IndexOf("unreachable") >= 0)
                return LocCore.T("路由不可达。工控机与设备不在同一网段时，需要网关或静态路由。");

            return LocCore.T("检查网线、交换机端口、设备供电（12V）和工控机防火墙。");
        }

        // ==================== ⑤⑥ 协议层 ====================

        /// <summary>
        /// 复用生产采集连接做协议体检（0x72 固件 + 0x75 工作天线）。
        ///
        /// <para>
        /// 【为什么这是首选通道】走的 <see cref="IReaderClient.Transact"/> 就是采集平时用的方法：
        /// 同一把 IO 锁、同一套分帧与校验、同一套"只认本命令应答"的过滤。
        /// 因此这一通道通过 = 生产链路能正常完成协议事务；失败 = 生产当前也有问题，
        /// 不会出现"体检过了但采集读不到"的假绿。
        /// </para>
        ///
        /// <para>
        /// 请求帧用生产配置的帧格式与命令模板生成，保证发出去的字节与采集一致。
        /// 0x75 读工作天线在生产命令集里没有模板（多数型号也不实现该命令），
        /// 按配置的帧格式现场拼一条；失败只判警告，不影响结论。
        /// </para>
        /// </summary>
        private static void ProbeProtocolViaClient(
            IReaderClient client, ReaderSettings settings, int readTimeoutMs,
            ProbeStep firmware, ProbeStep antenna, CancellationToken ct)
        {
            FrameFormatSettings format = settings.Frame ?? new FrameFormatSettings();
            ReaderCommandSet commands = settings.Commands ?? new ReaderCommandSet();

            ReaderConfig cfg = client.Config ?? new ReaderConfig();
            byte address = (byte)cfg.EffectiveAddress(settings.Address);

            // ---- 0x72 读固件版本（用生产命令模板组帧）----
            string template = commands.GetFirmware;
            int command = commands.GetCommandCode(template);
            if (command < 0)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.T("配置里没有有效的「读固件」命令模板。");
                firmware.Advice = LocCore.T("到「通用配置 → 读写器命令」把「读固件」填成 72，保存后再体检。");
                return;
            }

            string error;
            byte[] request = ReaderCommandSet.BuildFrame(template,
                ReaderCommandSet.BaseVariables(address, settings), format, null, out error);
            if (request == null)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.F("读固件命令模板无效：{0}", Safe(error));
                firmware.Advice = LocCore.T("到「通用配置 → 读写器命令」修正模板后再体检。");
                return;
            }

            ReaderFrame reply = client.Transact(request, (byte)command, readTimeoutMs);

            if (ct.IsCancellationRequested)
            {
                firmware.Level = ProbeLevel.Skip;
                firmware.Detail = LocCore.T("已取消。");
                return;
            }

            if (reply == null)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.F("读固件没有应答：{0}", Safe(client.LastError ?? LocCore.T("没有应答")));
                firmware.Advice = LocCore.T("连接是通的，但设备没有回读固件命令。看下方「报文流」抓包确认设备是否回包：有回包多半是帧格式/命令模板配错，没回包再查设备与网线。");
                firmware.Evidence = LocCore.F("发送：{0}", ToHex(request));
                return;
            }

            firmware.Tag = "via-production";
            firmware.Evidence = LocCore.F("发送：{0}\r\n接收：{1}", ToHex(request), reply.ToHexText());

            // Transact 已按 IsReplyTo 过滤，这里再防御一次：命令字必须对得上
            if (reply.Command != (byte)command)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.F("收到命令字 0x{0} 的报文，不是 0x{1} 的应答。",
                    reply.Command.ToString("X2"), command.ToString("X2"));
                firmware.Advice = LocCore.F("把上面的报文发厂家确认协议；同时确认设备地址 0x{0} 是否配置正确。",
                    address.ToString("X2"));
                return;
            }

            byte[] data = reply.Data ?? new byte[0];
            if (data.Length >= 2)
            {
                firmware.Level = ProbeLevel.Pass;
                firmware.Detail = LocCore.F("应答正常：固件版本 V{0}.{1}。", data[0], data[1]);
            }
            else if (data.Length == 1)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.F("设备返回错误码 0x{0}，拿不到版本号。", data[0].ToString("X2"));
                firmware.Advice = LocCore.F("按手册查这个错误码；读固件一般不会带错误码，优先确认设备地址 0x{0} 是否与设备一致。",
                    address.ToString("X2"));
            }
            else
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Tag = "production-failed";
                firmware.Detail = LocCore.F("收到 0x{0} 应答，但数据区为空，拿不到版本号。", reply.Command.ToString("X2"));
                firmware.Advice = LocCore.T("把上面的报文发厂家确认协议格式。");
            }

            if (firmware.Level != ProbeLevel.Pass) return;
            if (ct.IsCancellationRequested) return;

            // ---- 0x75 读工作天线（按配置帧格式现场拼）----
            antenna.Level = ProbeLevel.Running;
            antenna.Detail = LocCore.T("正在发送 0x75 命令…");

            byte[] antReq = ReaderFrame.Build(address, CmdGetWorkAntenna, null, format, null);
            ReaderFrame antReply = client.Transact(antReq, CmdGetWorkAntenna, readTimeoutMs);

            if (antReply == null)
            {
                antenna.Level = ProbeLevel.Warn;
                antenna.Detail = LocCore.T("没有读到工作天线（部分型号不实现该命令）。");
                antenna.Advice = LocCore.T("这一条不影响采集，可以忽略。");
                antenna.Evidence = LocCore.F("发送：{0}\r\n结果：{1}",
                    ToHex(antReq), Safe(client.LastError ?? LocCore.T("无应答")));
                return;
            }

            antenna.Tag = "via-production";
            antenna.Evidence = LocCore.F("发送：{0}\r\n接收：{1}", ToHex(antReq), antReply.ToHexText());

            byte[] antData = antReply.Data ?? new byte[0];
            if (antReply.Command == CmdGetWorkAntenna && antData.Length >= 1)
            {
                antenna.Level = ProbeLevel.Pass;
                antenna.Detail = LocCore.F("应答正常：当前工作天线口 {0}（原始值 0x{1}）。",
                    antData[0] + 1, antData[0].ToString("X2"));
            }
            else
            {
                antenna.Level = ProbeLevel.Warn;
                antenna.Detail = LocCore.T("有回包，但内容不是标准的工作天线下标。");
                antenna.Advice = LocCore.T("不影响采集，可忽略。");
            }
        }

        /// <summary>
        /// 独立探针：一次 TCP 连接里连发两条只读命令（0x72 固件、0x75 工作天线）。
        /// <para>
        /// 只在生产客户端不存在时使用（设备停用 / 还没启动 / 手动输入了别的 IP）。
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
                    firmware.Detail = LocCore.F("建立 TCP 连接失败：{0}", Safe(connectError));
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
                    string ignoredFrames;
                    byte[] reply = Transact(stream, request, CmdGetFirmware, readTimeoutMs,
                        out format, out checksumOk, out detectedOffset, out ignoredFrames, ct);

                    if (ct.IsCancellationRequested)
                    {
                        firmware.Level = ProbeLevel.Skip;
                        firmware.Detail = LocCore.T("已取消。");
                        return;
                    }

                    if (reply == null)
                    {
                        firmware.Level = ProbeLevel.Fail;

                        if (!string.IsNullOrEmpty(ignoredFrames))
                        {
                            // 收到过报文，但没有一条是 0x72 的应答：典型的多连接串包。
                            firmware.Tag = "reply-mismatch";
                            firmware.Detail = LocCore.T("已发出 0x72 读固件命令，收到的却是别的命令的应答（没有 0x72）。");
                            firmware.Advice = LocCore.T("设备有回包，但都不是 0x72 的应答，疑似多路连接抢应答：先停止采集后重试；停采集后仍这样，把下面的报文发给设备厂家。");
                            firmware.Evidence = LocCore.F("发送：{0}\r\n期间收到但不是 0x72 的报文：{1}",
                                ToHex(request), ignoredFrames);
                        }
                        else
                        {
                            firmware.Tag = "no-reply";
                            firmware.Detail = LocCore.F("已发出 0x72 读固件命令，但在 {0} ms 内没有收到任何回包。", readTimeoutMs);
                            firmware.Advice = LocCore.T("TCP 端口是通的，但设备不回应协议命令。可能是端口被别的服务占用、设备型号不是 R2000 兼容协议，或设备还在启动中；也确认一下没有其它软件（旧版程序 / 厂家工具）连着同一台设备。");
                            firmware.Evidence = LocCore.F("发送：{0}", ToHex(request));
                        }
                        return;
                    }

                    firmware.Evidence = LocCore.F("发送：{0}\r\n接收：{1}\r\n帧长口径：{2}；校验：{3}",
                        ToHex(request), ToHex(reply), format,
                        checksumOk ? LocCore.T("两补数校验通过") : LocCore.T("不匹配"));
                    if (!string.IsNullOrEmpty(ignoredFrames))
                        firmware.Evidence += LocCore.F("\r\n期间忽略的无关帧：{0}", ignoredFrames);
                    firmware.Detail = DescribeFirmware(reply, format);

                    if (reply.Length >= MinFrameLength && reply[3] == CmdGetFirmware && reply.Length - 5 >= 2)
                        firmware.Level = ProbeLevel.Pass;
                    else
                    {
                        firmware.Level = ProbeLevel.Fail;
                        firmware.Tag = "bad-reply";
                        firmware.Advice = LocCore.T("收到了 0x72 命令字的回包，但数据区长度或校验不符合标准 R2000 口径。把上面的十六进制报文发给厂家确认协议。");
                    }

                    if (firmware.Level != ProbeLevel.Pass) return;
                    if (ct.IsCancellationRequested) return;

                    // ---- 0x75 读工作天线 ----
                    antenna.Level = ProbeLevel.Running;
                    antenna.Detail = LocCore.T("正在发送 0x75 命令…");

                    byte[] antReq = BuildStandardFrame(ReaderAddress, CmdGetWorkAntenna, null);
                    string antFormat;
                    bool antChecksumOk;
                    int antOffset;
                    string antIgnored;
                    byte[] antReply = Transact(stream, antReq, CmdGetWorkAntenna, readTimeoutMs,
                        out antFormat, out antChecksumOk, out antOffset, out antIgnored, ct);

                    if (antReply == null)
                    {
                        antenna.Level = ProbeLevel.Warn;
                        antenna.Advice = LocCore.T("这一条不影响采集，可以忽略。");

                        if (!string.IsNullOrEmpty(antIgnored))
                        {
                            antenna.Detail = LocCore.T("0x75 读工作天线没有收到本命令的应答（期间收到过别的命令报文，已忽略）。");
                            antenna.Evidence = LocCore.F("发送：{0}\r\n期间忽略的无关帧：{1}", ToHex(antReq), antIgnored);
                        }
                        else
                        {
                            antenna.Detail = LocCore.T("0x75 读工作天线没有回包（部分型号不实现该命令）。");
                            antenna.Evidence = LocCore.F("发送：{0}", ToHex(antReq));
                        }
                        return;
                    }

                    antenna.Evidence = LocCore.F("发送：{0}\r\n接收：{1}\r\n帧长口径：{2}；校验：{3}",
                        ToHex(antReq), ToHex(antReply), antFormat,
                        antChecksumOk ? LocCore.T("两补数校验通过") : LocCore.T("不匹配"));
                    if (!string.IsNullOrEmpty(antIgnored))
                        antenna.Evidence += LocCore.F("\r\n期间忽略的无关帧：{0}", antIgnored);

                    if (antReply.Length >= MinFrameLength && antReply[3] == CmdGetWorkAntenna && antReply.Length - 5 >= 1)
                    {
                        antenna.Level = ProbeLevel.Pass;
                        antenna.Detail = LocCore.F("当前工作天线口：{0}（原始值 0x{1}）。",
                            antReply[4] + 1, antReply[4].ToString("X2"));
                    }
                    else
                    {
                        antenna.Level = ProbeLevel.Warn;
                        antenna.Detail = LocCore.T("有回包，但内容不是标准的工作天线下标。");
                        antenna.Advice = LocCore.T("不影响采集，可忽略。");
                    }
                }
            }
            catch (Exception ex)
            {
                firmware.Level = ProbeLevel.Fail;
                firmware.Detail = LocCore.F("协议检测异常：{0}", ex.Message);
                firmware.Advice = LocCore.T("把这条错误信息和上面的报文一起发给厂家。");
            }
            finally
            {
                try { tcp.Close(); } catch { }
            }
        }

        private static string DescribeFirmware(byte[] reply, string format)
        {
            // 防御：命令字不对时绝不能把数据字节硬拼成"固件版本"（会拼出 V150.100 这种假版本号）
            if (reply.Length < MinFrameLength || reply[3] != CmdGetFirmware)
            {
                return LocCore.F("收到 {0} 字节报文，但命令字是 0x{1}，不是 0x72，不能当固件版本解析。",
                    reply.Length, reply.Length >= 4 ? reply[3].ToString("X2") : "??");
            }

            int dataLen = reply.Length - MinFrameLength;

            if (dataLen >= 2)
            {
                return LocCore.F("设备应答正常：固件版本 V{0}.{1}（{2}）。", reply[4], reply[5], format);
            }

            if (dataLen == 1)
            {
                return LocCore.F("设备返回错误码 0x{0}（{1}）。", reply[4].ToString("X2"), format);
            }

            return LocCore.F("收到 {0} 字节回包，但数据区长度异常（{1}）。", reply.Length, format);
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
            NetworkStream stream, byte[] request, byte expectedCommand, int timeoutMs,
            out string format, out bool checksumOk, out int lengthOffset,
            out string ignoredFrames, CancellationToken ct)
        {
            format = null;
            checksumOk = false;
            lengthOffset = 2;
            ignoredFrames = null;

            try
            {
                stream.Write(request, 0, request.Length);
                stream.Flush();
            }
            catch
            {
                return null;
            }

            return ReadMatchingFrame(stream, expectedCommand, timeoutMs,
                out format, out checksumOk, out lengthOffset, out ignoredFrames, ct);
        }

        /// <summary>
        /// 从流里读出 <b>命令字匹配</b> 的完整一帧；期间收到的其它帧
        /// （迟到应答、别的命令串到本连接上的帧）记入 <paramref name="ignoredFrames"/> 后丢弃。
        ///
        /// <para>
        /// 【为什么要按命令字过滤】体检连接和主程序采集连接是两条独立 TCP，
        /// 但部分读写器的 TCP 服务内部只有一条命令通道：主程序轮询的标签应答、
        /// 迟到的旧应答可能串到体检连接上。原来"读到的第一帧就当回包"会把
        /// 这些无关帧误判成协议不匹配——现场表现为同一台设备时好时坏。
        /// 本方法循环读帧、只接受本命令的应答，与生产链路 ReaderClient.TryTakeReply 同一口径。
        /// </para>
        ///
        /// <para>
        /// 帧长判定顺序（与旧版一致）：<br/>
        /// ① 先按 <c>LEN+1</c> 检查——若已收齐且两补数校验命中，采纳（兼容旧口径设备）；<br/>
        /// ② 再等 <c>LEN+2</c>——收齐且校验命中则采纳（标准 R2000）；<br/>
        /// ③ 两者都不命中时，回退到 <c>LEN+2</c> 并标记"校验不匹配"，让上层如实报告。
        /// </para>
        ///
        /// <para>
        /// 【为什么 buffer 跨帧保留】一次 Read 可能收到多帧粘包：丢弃第一帧后
        /// 剩下的字节必须继续参与解析，否则会把真正想要的应答切坏（丢字节）。
        /// 不能一上来就死等 LEN+2：如果设备真的用 LEN+1，会永远等那多出来的 1 字节，
        /// 把"其实通了"误报成"没回包"。
        /// </para>
        /// </summary>
        private static byte[] ReadMatchingFrame(
            NetworkStream stream, byte expectedCommand, int timeoutMs,
            out string format, out bool checksumOk, out int lengthOffset,
            out string ignoredFrames, CancellationToken ct)
        {
            format = null;
            checksumOk = false;
            lengthOffset = 2;
            ignoredFrames = null;

            List<byte> buffer = new List<byte>(64);
            byte[] chunk = new byte[256];
            List<string> ignored = null;
            long deadline = Environment.TickCount + Math.Max(200, timeoutMs);

            while (true)
            {
                if (ct.IsCancellationRequested) break;

                // 先榨干缓冲区里已有的字节（可能一次读到多帧）
                byte[] frame = TryExtractFrame(buffer, expectedCommand,
                    ref format, ref checksumOk, ref lengthOffset, ref ignored);
                if (frame != null)
                {
                    ignoredFrames = JoinIgnored(ignored);
                    return frame;
                }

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
            }

            ignoredFrames = JoinIgnored(ignored);
            return null;
        }

        /// <summary>
        /// 从缓冲区尝试切出一帧：命令字匹配就返回；不匹配就从缓冲区移除并记入忽略列表；
        /// 数据不够一帧时返回 null（调用方继续读流）。
        /// </summary>
        private static byte[] TryExtractFrame(
            List<byte> buffer, byte expectedCommand,
            ref string format, ref bool checksumOk, ref int lengthOffset,
            ref List<string> ignored)
        {
            while (true)
            {
                if (buffer.Count < 2) return null;

                // 丢掉帧头之前的噪声（设备上电时可能吐半帧）
                int start = buffer.IndexOf(Header);
                if (start < 0)
                {
                    buffer.Clear();
                    return null;
                }
                if (start > 0)
                    buffer.RemoveRange(0, start);

                int len = buffer[1];
                if (len < 3 || len > MaxFrameLength)
                {
                    // 长度非法：只丢帧头这一字节，继续找下一个帧头
                    buffer.RemoveAt(0);
                    continue;
                }

                // ① LEN+1 候选
                if (buffer.Count >= len + 1)
                {
                    byte[] small = CopyRange(buffer, 0, len + 1);
                    if (NegSum8.ComputeByte(small, 0, small.Length - 1) == small[small.Length - 1])
                    {
                        if (IsExpectedCommand(small, expectedCommand))
                        {
                            format = "LEN+1";
                            checksumOk = true;
                            lengthOffset = 1;
                            buffer.RemoveRange(0, small.Length);
                            return small;
                        }

                        AddIgnored(ref ignored, small);
                        buffer.RemoveRange(0, small.Length);
                        continue;
                    }
                }

                // ② LEN+2 候选（标准 R2000）
                if (buffer.Count >= len + 2)
                {
                    byte[] standard = CopyRange(buffer, 0, len + 2);
                    if (NegSum8.ComputeByte(standard, 0, standard.Length - 1) == standard[standard.Length - 1])
                    {
                        if (IsExpectedCommand(standard, expectedCommand))
                        {
                            format = LocCore.T("标准 R2000（LEN+2）");
                            checksumOk = true;
                            lengthOffset = 2;
                            buffer.RemoveRange(0, standard.Length);
                            return standard;
                        }

                        AddIgnored(ref ignored, standard);
                        buffer.RemoveRange(0, standard.Length);
                        continue;
                    }

                    // ③ 长度够了但校验不符：回退标准口径，如实标记。
                    //    但命令字不匹配时仍然丢弃——不能把校验错的无关帧当回包。
                    if (IsExpectedCommand(standard, expectedCommand))
                    {
                        format = LocCore.T("标准 R2000（LEN+2）");
                        checksumOk = false;
                        lengthOffset = 2;
                        buffer.RemoveRange(0, standard.Length);
                        return standard;
                    }

                    AddIgnored(ref ignored, standard);
                    buffer.RemoveRange(0, standard.Length);
                    continue;
                }

                // 数据还不够一帧：等下一次 Read
                return null;
            }
        }

        private static bool IsExpectedCommand(byte[] frame, byte expectedCommand)
        {
            return frame.Length >= 4 && frame[3] == expectedCommand;
        }

        private static void AddIgnored(ref List<string> ignored, byte[] frame)
        {
            if (ignored == null) ignored = new List<string>();
            // 最多记 8 帧，防设备狂吐时把证据区撑爆
            if (ignored.Count < 8)
                ignored.Add(ToHex(frame));
        }

        private static string JoinIgnored(List<string> ignored)
        {
            if (ignored == null || ignored.Count == 0) return null;
            return string.Join(LocCore.T("；"), ignored.ToArray());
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
            if (nics == null || nics.Count == 0) return LocCore.T("（无）");

            List<string> parts = new List<string>();
            for (int i = 0; i < nics.Count; i++)
            {
                parts.Add(LocCore.F("{0}/{1}（{2}）", nics[i].Address, MaskToPrefix(nics[i].Mask), nics[i].Name));
            }
            return string.Join(LocCore.T("、"), parts.ToArray());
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
