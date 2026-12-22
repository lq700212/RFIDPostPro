using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 应用配置根对象（对应 <c>appsettings.json</c>）。
    ///
    /// <para>
    /// 【设计原则：不确定的地方都做成配置】同类项目之间会不一样的每一处——
    /// 读写器协议、连接方式、采集方式、标签编码规则、上报策略、MES 接口与报文格式——
    /// 都是这里的配置项，由通用配置页（需最高权限账号）修改，换现场不改代码。
    /// </para>
    ///
    /// <para>
    /// 【默认值口径】协议类默认值取 QBG985N 厂家手册 V4.2.0；业务类默认值取本现场
    /// 旧版程序的实测口径。默认值写在这里的构造函数里，界面、文档、出厂配置
    /// 都以它为唯一来源。
    /// </para>
    /// </summary>
    public class AppSettings
    {
        /// <summary>读写器相关配置。</summary>
        public ReaderSettings Reader { get; set; }

        /// <summary>MES 对接配置。</summary>
        public MesSettings Mes { get; set; }

        /// <summary>业务规则配置（标签解析、上报策略、重发）。</summary>
        public BusinessSettings Business { get; set; }

        /// <summary>现场反馈配置（声音提示）。</summary>
        public FeedbackSettings Feedback { get; set; }

        /// <summary>队列与持久化配置。</summary>
        public QueueSettings Queue { get; set; }

        /// <summary>日志配置。</summary>
        public LoggingSettings Logging { get; set; }

        /// <summary>界面配置。</summary>
        public UiSettings Ui { get; set; }

        /// <summary>产线工位定义（显式列表，绝不按 1~N 推算）。</summary>
        public List<Station> Stations { get; set; }

        public AppSettings()
        {
            Reader = new ReaderSettings();
            Mes = new MesSettings();
            Business = new BusinessSettings();
            Feedback = new FeedbackSettings();
            Queue = new QueueSettings();
            Logging = new LoggingSettings();
            Ui = new UiSettings();
            Stations = new List<Station>();
        }

        /// <summary>
        /// 配置自检：任何一项不合法都返回原因（null = 全部通过）。
        /// 保存配置前必须调用——把错误挡在界面，不要等到运行时才发现帧拼错。
        /// </summary>
        public string Validate()
        {
            string error;

            error = Reader == null ? LocCore.T("缺少 reader 段") : Reader.Validate();
            if (error != null) return error;

            error = Mes == null ? LocCore.T("缺少 mes 段") : Mes.Validate();
            if (error != null) return error;

            error = Business == null ? LocCore.T("缺少 business 段") : Business.Validate();
            if (error != null) return error;

            return null;
        }
    }

    /// <summary>读写器段配置（<c>reader</c>）。</summary>
    public class ReaderSettings
    {
        public ReaderSettings()
        {
            ConnectTimeoutMs = 3000;
            ReadTimeoutMs = 500;
            PollIntervalMs = 200;
            FrameRetry = 3;
            Address = 1;

            Frame = new FrameFormatSettings();
            Commands = new ReaderCommandSet();
            TagReply = new TagReplyFormat();

            InventoryMode = RFIDPostPro.Domain.Configuration.InventoryMode.PollPerAntenna.ToString();
            InventorySession = 1;
            InventoryTarget = 0;
            InventoryRepeat = 1;
            FastInventoryStay = 1;
            FastInventoryIntervalMs = 0;
            InventoryTimeoutMs = 1500;

            HeartbeatIntervalSeconds = 30;
            StartupCommands = "";

            Devices = new List<ReaderConfig>();
        }

        /// <summary>连接超时（毫秒）。对不可达 IP 不会拖几十秒。</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>单条命令的应答超时（毫秒），用于设天线、心跳等"一问一答"命令。</summary>
        public int ReadTimeoutMs { get; set; }

        /// <summary>轮询间隔（毫秒）：每轮完一轮天线后的等待时间。</summary>
        public int PollIntervalMs { get; set; }

        /// <summary>帧级重试次数。</summary>
        public int FrameRetry { get; set; }

        /// <summary>设备地址（RS-485 串联时区分读写器；单机默认 1）。</summary>
        public int Address { get; set; }

        /// <summary>帧格式。</summary>
        public FrameFormatSettings Frame { get; set; }

        /// <summary>命令模板。</summary>
        public ReaderCommandSet Commands { get; set; }

        /// <summary>盘存应答的解析规则。</summary>
        public TagReplyFormat TagReply { get; set; }

        /// <summary>采集方式，见 <see cref="InventoryMode"/>。</summary>
        public string InventoryMode { get; set; }

        /// <summary>盘存 Session（0~3）。读写器手册推荐 S1：反复读到同一标签时更稳定。</summary>
        public int InventorySession { get; set; }

        /// <summary>盘存 Target（0 = A，1 = B）。</summary>
        public int InventoryTarget { get; set; }

        /// <summary>盘存命令在一口天线上重复盘存的次数。</summary>
        public int InventoryRepeat { get; set; }

        /// <summary>快速轮询模式：每个天线口重复轮询的次数。</summary>
        public int FastInventoryStay { get; set; }

        /// <summary>快速轮询模式：天线之间的休息时间（毫秒，0 = 不休息）。</summary>
        public int FastInventoryIntervalMs { get; set; }

        /// <summary>
        /// 一次盘存（一问多答）的总超时（毫秒）：从发出命令到收到结束帧的最长等待。
        /// 读写器轮询 8 口或标签多时应答慢，这个值要留足。
        /// </summary>
        public int InventoryTimeoutMs { get; set; }

        /// <summary>
        /// 心跳周期（秒，0 = 关闭）。周期性地发心跳命令确认设备还活着，
        /// 连续 3 次无应答就断开重连——拔网线、设备死机这类"连着但不回话"只能靠它发现。
        /// </summary>
        public int HeartbeatIntervalSeconds { get; set; }

        /// <summary>
        /// 连接成功后自动下发的命令（每行一条，十六进制模板语法，可用 <c>{addr}</c> 等变量）。
        /// 典型用途：把读写器蜂鸣器设成"读到标签鸣响"（<c>7A 02</c>，会写进读写器 Flash，
        /// 设一次断电不丢）、设置临时功率（<c>66 1E</c>）。
        /// 留空 = 不下发。
        /// </summary>
        public string StartupCommands { get; set; }

        /// <summary>设备列表（数量任意）。</summary>
        public List<ReaderConfig> Devices { get; set; }

        /// <summary>生效的采集方式（配置写错时回落"逐口轮询"）。</summary>
        public InventoryMode InventoryModeValue
        {
            get { return SettingEnums.Parse(InventoryMode, RFIDPostPro.Domain.Configuration.InventoryMode.PollPerAntenna); }
        }

        /// <summary>
        /// 校验采集参数并给出原因（null = 通过）。
        /// </summary>
        public string Validate()
        {
            if (Frame == null) return LocCore.T("缺少 reader.frame（帧格式）");
            if (Commands == null) return LocCore.T("缺少 reader.commands（命令模板）");
            if (TagReply == null) return LocCore.T("缺少 reader.tagReply（应答解析）");

            string error = Frame.Validate();
            if (error != null) return LocCore.F("帧格式：{0}", error);

            error = Commands.Validate();
            if (error != null) return LocCore.F("命令模板：{0}", error);

            error = TagReply.Validate();
            if (error != null) return LocCore.F("应答解析：{0}", error);

            if (ConnectTimeoutMs < 100 || ConnectTimeoutMs > 60000) return LocCore.T("连接超时必须是 100~60000 毫秒");
            if (ReadTimeoutMs < 50 || ReadTimeoutMs > 10000) return LocCore.T("应答超时必须是 50~10000 毫秒");
            if (PollIntervalMs < 0 || PollIntervalMs > 60000) return LocCore.T("轮询间隔必须是 0~60000 毫秒");
            if (FrameRetry < 1 || FrameRetry > 10) return LocCore.T("帧级重试必须是 1~10");
            if (Address < 0 || Address > 254) return LocCore.T("设备地址必须是 0~254");
            if (InventorySession < 0 || InventorySession > 3) return LocCore.T("盘存 Session 必须是 0~3");
            if (InventoryTarget < 0 || InventoryTarget > 1) return LocCore.T("盘存 Target 必须是 0 或 1");
            if (InventoryRepeat < 1 || InventoryRepeat > 255) return LocCore.T("盘存重复次数必须是 1~255");
            if (FastInventoryStay < 1 || FastInventoryStay > 255) return LocCore.T("快速轮询停留次数必须是 1~255");
            if (FastInventoryIntervalMs < 0 || FastInventoryIntervalMs > 255) return LocCore.T("快速轮询间隔必须是 0~255 毫秒");
            if (InventoryTimeoutMs < 100 || InventoryTimeoutMs > 30000) return LocCore.T("盘存超时必须是 100~30000 毫秒");
            if (HeartbeatIntervalSeconds < 0 || HeartbeatIntervalSeconds > 3600) return LocCore.T("心跳周期必须是 0~3600 秒");

            // 采集方式为"快速轮询"时必须配了快速轮询命令
            if (InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.FastRoundRobin
                && Commands.GetCommandCode(Commands.FastInventory) < 0)
                return LocCore.T("采集方式选了「快速轮询」，但快速轮询命令模板是空的或不以命令码开头");

            return null;
        }

        /// <summary>
        /// 初始化命令拆成一行一条（空行剔除）。
        /// </summary>
        public string[] StartupCommandList
        {
            get
            {
                // 一条命令一行（也认分号分隔）；命令内部的空格是模板的一部分，不能当分隔符
                if (string.IsNullOrWhiteSpace(StartupCommands)) return new string[0];

                string[] lines = StartupCommands.Split(new[] { '\r', '\n', ';' },
                    StringSplitOptions.RemoveEmptyEntries);

                int count = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(lines[i])) lines[count++] = lines[i].Trim();
                }

                if (count == lines.Length) return lines;

                string[] result = new string[count];
                Array.Copy(lines, result, count);
                return result;
            }
        }
    }

    /// <summary>MES 对接段配置（<c>mes</c>）。</summary>
    public class MesSettings
    {
        public MesSettings()
        {
            Transport = MesTransport.TcpClient.ToString();
            Ip = "10.254.0.12";
            Port = 6001;
            SerialPort = "COM1";
            BaudRate = 9600;

            Url = "";
            HttpMethod = "POST";
            HttpContentType = "application/json";
            HttpHeaders = "";

            Encoding = TextEncodingName.ASCII.ToString();
            // 旧线抓包实测（2026-12-21）：旧版程序业务帧与 ALIVE 都不带换行；
            // 配置留空即按 REC/ERR 头 + 19 字节空格填充分帧（带换行回包也兼容）。
            LineEnding = MesMessageCodec.DefaultLineEnding;
            MessageTemplate = MesMessageCodec.DefaultTemplate;

            ReplyMode = "Line";
            SuccessKeywords = MesMessageCodec.DefaultSuccessKeywords;
            FailureKeywords = MesMessageCodec.DefaultFailureKeywords;
            EchoMode = RFIDPostPro.Domain.Configuration.EchoMode.CarrierStation.ToString();

            // 上报闸门默认关闭：先采集、在数据查询里核对报文，确认无误再打开。
            // 映射没配对就往生产 MES 灌脏数据，是这类项目最常见、也最难挽回的事故。
            ReportEnabled = false;

            ConnectTimeoutMs = 3000;
            SendTimeoutMs = 3000;
            ReconnectMaxBackoffMs = 30000;

            // 保活：旧线抓包实测约每秒发一条裸 "ALIVE"（5 字节，不带换行），服务端只回 TCP ACK。
            AliveEnabled = true;
            AliveIntervalMs = 1000;
            AliveText = MesMessageCodec.DefaultAliveText;

            // 收到 ERR 后的发送节流：旧线旧版连发 ERR 未导致断开，但 12-21 日志显示
            // RetryOnReject=false 时调度器会毫秒级清空补发队列形成发送风暴，之后连接被 RST/FIN。
            ErrThrottleMs = 1000;
        }

        /// <summary>传输方式，见 <see cref="MesTransport"/>。</summary>
        public string Transport { get; set; }

        /// <summary>TCP 客户端模式的目标 IP；TCP 服务端模式下是允许接入的来源 IP（空 = 不限制）。</summary>
        public string Ip { get; set; }

        /// <summary>端口（客户端模式 = 目标端口；服务端模式 = 本机监听端口）。</summary>
        public int Port { get; set; }

        /// <summary>串口名（串口模式）。</summary>
        public string SerialPort { get; set; }

        /// <summary>波特率（串口模式）。数据位 8、停止位 1、无校验为工业设备通用口径，固定不变。</summary>
        public int BaudRate { get; set; }

        /// <summary>HTTP 地址（HTTP 模式），如 <c>http://10.254.0.12:8080/api/rfid/post</c>。</summary>
        public string Url { get; set; }

        /// <summary>HTTP 方法：GET 或 POST。</summary>
        public string HttpMethod { get; set; }

        /// <summary>HTTP 内容类型：<c>application/json</c>、<c>text/plain</c>、<c>application/x-www-form-urlencoded</c> 等。</summary>
        public string HttpContentType { get; set; }

        /// <summary>HTTP 附加请求头，每行一条 <c>名称: 值</c>。</summary>
        public string HttpHeaders { get; set; }

        /// <summary>文本报文的字符编码，见 <see cref="TextEncodingName"/>。</summary>
        public string Encoding { get; set; }

        /// <summary>
        /// 行结束符。可写 <c>\r\n</c> / <c>\n</c>（字面反斜杠）、<c>HEX:03</c>（任意字节）；
        /// 默认留空 = 不带行结束符（与旧线现场程序实测字节一致）。
        /// </summary>
        public string LineEnding { get; set; }

        /// <summary>是否启用 MES 保活（默认开启，旧线实测约每秒一条裸 <c>ALIVE</c>）。</summary>
        public bool AliveEnabled { get; set; }

        /// <summary>保活间隔（毫秒，默认 1000）。</summary>
        public int AliveIntervalMs { get; set; }

        /// <summary>保活报文文本（默认 <c>ALIVE</c>，原样发送、不追加行结束符）。</summary>
        public string AliveText { get; set; }

        /// <summary>
        /// 收到 ERR 后到下一条上报之间的最小间隔（毫秒，默认 1000；0 = 不节流）。
        /// 避免 RetryOnReject=false 时调度器毫秒级清空积压队列形成发送风暴。
        /// </summary>
        public int ErrThrottleMs { get; set; }

        /// <summary>上行报文模板，占位符见 <see cref="MesMessageCodec.BuildVariables"/>。</summary>
        public string MessageTemplate { get; set; }

        /// <summary>
        /// 应答方式：<c>Line</c> = 等一行应答并判定；<c>None</c> = 不等应答，发出去就算成功。
        /// </summary>
        public string ReplyMode { get; set; }

        /// <summary>成功关键字（分号分隔，大小写不敏感）。留空 = 有应答就算成功。</summary>
        public string SuccessKeywords { get; set; }

        /// <summary>失败关键字（分号分隔，大小写不敏感）。</summary>
        public string FailureKeywords { get; set; }

        /// <summary>
        /// 回显校验：怎么确认"这行应答是在回答当前这条记录"，见 <see cref="EchoMode"/>。
        /// 默认按载体号 + 工位号（旧版口径）。
        /// </summary>
        public string EchoMode { get; set; }

        /// <summary>
        /// 上报闸门。关闭时照常采集与记录，但记录不发给 MES（状态记为"未上报"），
        /// 用于联调：先核对载体号、工位映射与报文格式，确认后再打开。
        /// </summary>
        public bool ReportEnabled { get; set; }

        /// <summary>连接超时（毫秒）。</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>发送/等待回复超时（毫秒）。</summary>
        public int SendTimeoutMs { get; set; }

        /// <summary>重连退避上限（毫秒）：5→10→20→30 秒。</summary>
        public int ReconnectMaxBackoffMs { get; set; }

        /// <summary>生效的传输方式（配置写错时回落 TCP 客户端）。</summary>
        public MesTransport TransportValue
        {
            get { return SettingEnums.Parse(Transport, MesTransport.TcpClient); }
        }

        /// <summary>生效的文本编码（配置写错时回落 ASCII）。</summary>
        public TextEncodingName EncodingValue
        {
            get { return SettingEnums.Parse(Encoding, TextEncodingName.ASCII); }
        }

        /// <summary>是否不等应答（发出即成功）。</summary>
        public bool NoReply
        {
            get { return string.Equals((ReplyMode ?? "").Trim(), "None", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>生效的回显校验方式（配置写错时回落"载体号 + 工位号"）。</summary>
        public RFIDPostPro.Domain.Configuration.EchoMode EchoModeValue
        {
            get { return SettingEnums.Parse(EchoMode, Domain.Configuration.EchoMode.CarrierStation); }
        }

        /// <summary>解析后的行结束符。</summary>
        public string LineEndingValue
        {
            get { return MesMessageCodec.ResolveLineEnding(this); }
        }

        /// <summary>校验并给出原因（null = 通过）。</summary>
        public string Validate()
        {
            switch (TransportValue)
            {
                case MesTransport.TcpClient:
                    if (string.IsNullOrWhiteSpace(Ip)) return LocCore.T("MES 的 IP 不能为空");
                    if (Port < 1 || Port > 65535) return LocCore.T("MES 端口必须是 1~65535");
                    break;

                case MesTransport.TcpServer:
                    if (Port < 1 || Port > 65535) return LocCore.T("MES 监听端口必须是 1~65535");
                    break;

                case MesTransport.Serial:
                    if (string.IsNullOrWhiteSpace(SerialPort)) return LocCore.T("MES 串口名不能为空");
                    break;

                case MesTransport.Http:
                    if (string.IsNullOrWhiteSpace(Url) || (!Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                                        && !Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                        return LocCore.T("MES 的 HTTP 地址必须以 http:// 或 https:// 开头");
                    if (!string.Equals(HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                        return LocCore.T("HTTP 方法只能是 GET 或 POST");
                    break;
            }

            if (string.IsNullOrWhiteSpace(MessageTemplate)) return LocCore.T("上行报文模板不能为空");

            // 按流水号核对应答的前提：报文里得带着流水号，否则服务器无从回显
            if (EchoModeValue == Domain.Configuration.EchoMode.Sequence
                && (MessageTemplate ?? "").IndexOf("{seq}", StringComparison.OrdinalIgnoreCase) < 0)
                return LocCore.T("回显校验选了「按流水号」，但上行报文模板里没有 {seq} 占位符");

            if (ConnectTimeoutMs < 100 || ConnectTimeoutMs > 60000) return LocCore.T("MES 连接超时必须是 100~60000 毫秒");
            if (SendTimeoutMs < 100 || SendTimeoutMs > 60000) return LocCore.T("MES 上报超时必须是 100~60000 毫秒");
            if (AliveIntervalMs < 100 || AliveIntervalMs > 60000) return LocCore.T("MES 保活间隔必须是 100~60000 毫秒");
            if (ErrThrottleMs < 0 || ErrThrottleMs > 60000) return LocCore.T("MES 错误节流间隔必须是 0~60000 毫秒");

            return null;
        }
    }

    /// <summary>业务规则段配置（<c>business</c>）。</summary>
    public class BusinessSettings
    {
        public BusinessSettings()
        {
            // —— 标签解析 ——
            // 本线已确认口径（2026-12-16 现场计算器核对）：EPC 前 12 字节是大端序列号，
            // 转十进制就是盘子号——0x751 = 1873、0x752 = 1874；后 12 字节是芯片 TID，不参与。
            // 2026-12-17 客户确认：盘子号 4 位、不足左补零（@X0028&4106_1:OK；5 位 19528 不截断）。
            // 换线只改配置：编码不同就换 EpcDecode，位数不同就改 CarrierDecimalBytes。
            EpcDecode = EpcDecodeMode.HexToDecimal.ToString();
            EpcExtract = EpcExtractMode.Regex.ToString();
            EpcParseRegex = CarrierParser.DefaultPattern;
            CarrierLastN = 4;
            CarrierStart = 0;
            CarrierLength = 4;
            CarrierPadWidth = 4;
            CarrierDecimalBytes = 12;
            // 载体号最大位数：本线盘子号 4 位（补零后），留余量默认 8。
            // 2026-12-19 现场日志：工位附近贴了 ASCII 文本标签（CUX_PMES041M / *PTM_NWLE001），
            // 按「前 12 字节转十进制」会变成 29 位大数并被当成载体号上报 MES；
            // 长度上限就是拦这类「解码规则不适用于本标签」的情况。
            CarrierMaxLength = 8;

            // —— 标签过滤 ——
            RssiMinDbm = 0;
            EpcPrefixes = "";
            EpcIgnorePrefixes = "";

            // —— 上报策略 ——
            ReportMode = RFIDPostPro.Domain.Configuration.ReportMode.Window.ToString();
            DedupWindowSeconds = 120;
            RepeatIntervalSeconds = 30;
            ConfirmCount = 2;
            LeaveTimeoutSeconds = 10;
            MultiTagPolicy = RFIDPostPro.Domain.Configuration.MultiTagPolicy.All.ToString();

            // —— 工艺路线校验 ——
            RouteCheckEnabled = false;
            RouteStations = "";
            RouteAction = RFIDPostPro.Domain.Configuration.RouteAction.Warn.ToString();

            // —— 工位号格式 ——
            // 工位号格式默认 ^\d{4}(_\d+)?$：4 位数字，可带 _n 出站后缀（4101 / 4101_1）
            StationIdPattern = DefaultStationIdPattern;

            // —— 重发 ——
            ResendIntervalSeconds = 30;
            ResendMaxTimes = 2;
            EnableResend = true;
            RetryOnReject = false;
        }

        /// <summary>解码方式，见 <see cref="EpcDecodeMode"/>。</summary>
        public string EpcDecode { get; set; }

        /// <summary>提取方式，见 <see cref="EpcExtractMode"/>。</summary>
        public string EpcExtract { get; set; }

        /// <summary>提取方式为"正则"时用的正则表达式，必须含 <c>carrier</c> 命名组。</summary>
        public string EpcParseRegex { get; set; }

        /// <summary>提取方式为"末 N 位"时的 N。</summary>
        public int CarrierLastN { get; set; }

        /// <summary>提取方式为"固定位置"时的起始位置。</summary>
        public int CarrierStart { get; set; }

        /// <summary>提取方式为"固定位置"时的长度。</summary>
        public int CarrierLength { get; set; }

        /// <summary>载体号不足这么多位时左补零（如 4 位补零：<c>244</c> → <c>0244</c>）；0 = 不补。</summary>
        public int CarrierPadWidth { get; set; }

        /// <summary>
        /// 载体号最大位数：解析结果超过这么多位就判为「不是本线标签」丢弃（0 = 不限制）。
        /// 本线盘子号 4 位（补零后），留余量默认 8。
        ///
        /// <para>
        /// 【为什么需要这道闸门】解码规则只适用于本线标签。现场若混入 ASCII 文本标签
        /// （如 <c>CUX_PMES041M</c>），「前 12 字节转十进制」会得到 29 位大数，
        /// 看着像载体号、实际不是盘子号，上报 MES 只会换来超时与重发积压。
        /// 长度上限比前缀黑名单通用——不需要预先知道标签内容。
        /// </para>
        /// <para>
        /// 【换线注意】载体号本身超过 8 位的线（如 10 位物料码）必须把它调大或填 0，
        /// 否则合法标签会被拦掉。它不能小于 <see cref="CarrierPadWidth"/>。
        /// </para>
        /// </summary>
        public int CarrierMaxLength { get; set; }

        /// <summary>
        /// 解码方式为「十六进制转十进制」时，只把前 N 个字节当整数（0 = 整串）。
        /// 本线为 12：24 字节 EPC 的前 12 字节是盘子序列号，后 12 字节是芯片 TID，
        /// 整串转十进制会得到 33 位大数，前 12 字节才是盘子号。
        /// </summary>
        public int CarrierDecimalBytes { get; set; }

        /// <summary>信号门限（dBm，负数，如 -70）：弱于它的标签丢弃；0 = 不过滤。用来压制邻线串读。</summary>
        public int RssiMinDbm { get; set; }

        /// <summary>只处理这些开头的标签（分号分隔的十六进制前缀）；空 = 不过滤。</summary>
        public string EpcPrefixes { get; set; }

        /// <summary>忽略这些开头的标签（分号分隔的十六进制前缀）；空 = 不忽略。</summary>
        public string EpcIgnorePrefixes { get; set; }

        /// <summary>上报策略，见 <see cref="ReportMode"/>。</summary>
        public string ReportMode { get; set; }

        /// <summary>
        /// 去重窗口（秒）。时间窗模式：窗口内同一「载体 + 工位」不重复上报；
        /// 进入事件 / 稳定确认模式：在场期间再次上报的最短间隔。
        /// </summary>
        public int DedupWindowSeconds { get; set; }

        /// <summary>周期重报模式的间隔（秒）：载体在场时每隔这么久重复上报一次。</summary>
        public int RepeatIntervalSeconds { get; set; }

        /// <summary>稳定确认模式：连续读到这么多次才算真正进入（防误读、防串读）。</summary>
        public int ConfirmCount { get; set; }

        /// <summary>多久没再读到算"离开"（秒）。进入事件与进出事件模式用它判断载体已离开工位。</summary>
        public int LeaveTimeoutSeconds { get; set; }

        /// <summary>多标签取舍，见 <see cref="MultiTagPolicy"/>。</summary>
        public string MultiTagPolicy { get; set; }

        /// <summary>是否做工艺路线校验（载体必须按 <see cref="RouteStations"/> 的顺序经过工位）。</summary>
        public bool RouteCheckEnabled { get; set; }

        /// <summary>工艺路线：按顺序写的站级工位号列表（逗号分隔，不带 _1 出站后缀），如 <c>4101,4102,4103</c>。</summary>
        public string RouteStations { get; set; }

        /// <summary>路线校验不通过时的处理，见 <see cref="RouteAction"/>。</summary>
        public string RouteAction { get; set; }

        /// <summary>重发间隔秒数。</summary>
        public int ResendIntervalSeconds { get; set; }
        /// <summary>重发次数上限。</summary>
        public int ResendMaxTimes { get; set; }

        /// <summary>是否启用重发。</summary>
        public bool EnableResend { get; set; }

        /// <summary>
        /// 收到 MES 的失败应答（业务拒绝）时是否也重发。默认不重发——拒绝是明确答复，
        /// 重发只会再被拒一次并掩盖真正的工艺问题；服务器偶发抖动误回失败时可打开。
        /// </summary>
        public bool RetryOnReject { get; set; }

        public EpcDecodeMode DecodeMode
        {
            get { return SettingEnums.Parse(EpcDecode, EpcDecodeMode.None); }
        }

        public EpcExtractMode ExtractMode
        {
            get { return SettingEnums.Parse(EpcExtract, EpcExtractMode.Regex); }
        }

        public ReportMode ReportModeValue
        {
            get { return SettingEnums.Parse(ReportMode, Domain.Configuration.ReportMode.Window); }
        }

        public MultiTagPolicy MultiTagPolicyValue
        {
            get { return SettingEnums.Parse(MultiTagPolicy, Domain.Configuration.MultiTagPolicy.All); }
        }

        public RouteAction RouteActionValue
        {
            get { return SettingEnums.Parse(RouteAction, Domain.Configuration.RouteAction.Warn); }
        }

        /// <summary>工艺路线的工位号序列。</summary>
        public string[] RouteStationList
        {
            get { return SettingEnums.ParseList(RouteStations); }
        }

        /// <summary>生效的离开判定时长。</summary>
        public TimeSpan LeaveTimeout
        {
            get { return TimeSpan.FromSeconds(Math.Max(1, LeaveTimeoutSeconds)); }
        }

        /// <summary>
        /// 工位号格式的出厂默认值：4 位数字、允许前导零，可带 <c>_数字</c> 出站后缀
        /// （41 为当前产线标识，如进站 <c>4101</c> / 出站 <c>4101_1</c>；42/43 线同理）。
        /// </summary>
        public const string DefaultStationIdPattern = @"^\d{4}(_\d+)?$";

        /// <summary>
        /// 工位号格式（正则，整串匹配）。默认 <c>^\d{4}(_\d+)?$</c>（如 <c>4101</c> / <c>4101_1</c>）。
        /// 换一个客户时工位号可能是 3 位、5 位或带字母（如 <c>ST01</c>），改这里即可，
        /// 不要在界面代码里写死"4 位数字"。
        /// </summary>
        public string StationIdPattern { get; set; }

        private Regex _stationIdRegex;

        /// <summary>
        /// 判断工位号是否符合当前配置的格式。
        /// 正则写坏时回落出厂规则，绝不因为配置错误把正常工位号判成非法。
        /// </summary>
        public bool IsValidStationId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string pattern = string.IsNullOrWhiteSpace(StationIdPattern)
                ? DefaultStationIdPattern
                : StationIdPattern.Trim();

            Regex rx = _stationIdRegex;
            if (rx == null || !string.Equals(rx.ToString(), pattern, StringComparison.Ordinal))
            {
                try
                {
                    rx = new Regex(pattern, RegexOptions.CultureInvariant);
                }
                catch (ArgumentException)
                {
                    rx = new Regex(DefaultStationIdPattern, RegexOptions.CultureInvariant);
                }
                _stationIdRegex = rx;
            }

            return rx.IsMatch(text.Trim());
        }

        /// <summary>校验并给出原因（null = 通过）。</summary>
        public string Validate()
        {
            string error = new CarrierParser(this).LastError;
            if (error != null) return LocCore.F("EPC 解析正则：{0}", error);

            try
            {
                new Regex(string.IsNullOrWhiteSpace(StationIdPattern) ? DefaultStationIdPattern : StationIdPattern);
            }
            catch (ArgumentException ex)
            {
                return LocCore.F("工位号格式正则无效：{0}", ex.Message);
            }

            if (CarrierLastN < 1 || CarrierLastN > 64) return LocCore.T("载体号取末几位必须是 1~64");
            if (CarrierLength < 1 || CarrierLength > 64) return LocCore.T("载体号截取长度必须是 1~64");
            if (CarrierStart < 0 || CarrierStart > 64) return LocCore.T("载体号截取起点必须是 0~64");
            if (CarrierPadWidth < 0 || CarrierPadWidth > 64) return LocCore.T("载体号补零宽度必须是 0~64");
            if (CarrierDecimalBytes < 0 || CarrierDecimalBytes > 64) return LocCore.T("十进制取前 N 字节必须是 0~64");
            if (CarrierMaxLength < 0 || CarrierMaxLength > 128) return LocCore.T("载体号最大位数必须是 0~128（0 = 不限制）");
            if (CarrierMaxLength > 0 && CarrierMaxLength < CarrierPadWidth)
                return LocCore.T("载体号最大位数不能小于补零宽度（补零后必然超限）");
            if (RssiMinDbm > 0) return LocCore.T("信号门限填负数（如 -70），0 表示不过滤");
            if (DedupWindowSeconds < 1 || DedupWindowSeconds > 3600) return LocCore.T("去重窗口必须是 1~3600 秒");
            if (RepeatIntervalSeconds < 1 || RepeatIntervalSeconds > 3600) return LocCore.T("周期重报间隔必须是 1~3600 秒");
            if (ConfirmCount < 1 || ConfirmCount > 50) return LocCore.T("稳定确认次数必须是 1~50");
            if (LeaveTimeoutSeconds < 1 || LeaveTimeoutSeconds > 3600) return LocCore.T("离开判定时间必须是 1~3600 秒");
            if (ResendIntervalSeconds < 1 || ResendIntervalSeconds > 600) return LocCore.T("重发间隔必须是 1~600 秒");
            if (ResendMaxTimes < 0 || ResendMaxTimes > 20) return LocCore.T("重发次数必须是 0~20");
            if (RouteCheckEnabled && RouteStationList.Length == 0) return LocCore.T("开启了工艺路线校验，但路线里一个工位都没写");

            return null;
        }
    }

    /// <summary>现场反馈段配置（<c>feedback</c>）。</summary>
    public class FeedbackSettings
    {
        public FeedbackSettings()
        {
            // 默认只在被拒绝 / 失败时响：过账出错必须有人知道，而成功是常态、不该一直响
            ResultSound = RFIDPostPro.Domain.Configuration.ResultSound.Failure.ToString();

            SuccessCommand = "";
            FailureCommand = "";
        }

        /// <summary>过账结果的声音提示（上位机声卡），见 <see cref="ResultSound"/>。</summary>
        public string ResultSound { get; set; }

        /// <summary>
        /// 过账成功后，向这条记录来源的读写器下发一条命令（十六进制模板语法，可用 <c>{addr}</c>）。
        /// 典型用途：点亮外接指示灯、驱动声光塔的绿灯。留空 = 不下发。
        /// </summary>
        public string SuccessCommand { get; set; }

        /// <summary>过账被拒绝或失败后下发的命令（红灯 / 蜂鸣）。留空 = 不下发。</summary>
        public string FailureCommand { get; set; }

        /// <summary>
        /// 同一台读写器两条结果命令之间的最短间隔（毫秒）：产线节拍快时，
        /// 连续的成功会把命令一条条堆给读写器，读写器应答不过来反而拖慢采集。
        /// </summary>
        public int CommandThrottleMs { get; set; } = 500;

        public ResultSound ResultSoundValue
        {
            get { return SettingEnums.Parse(ResultSound, Domain.Configuration.ResultSound.None); }
        }
    }

    /// <summary>队列与持久化段配置（<c>queue</c>）。</summary>
    public class QueueSettings
    {
        /// <summary>待发队列上限（满则丢最旧并告警）。</summary>
        public int MaxPending { get; set; }

        /// <summary>快照间隔秒数。</summary>
        public int SnapshotIntervalSeconds { get; set; }

        /// <summary>退出时是否落盘。</summary>
        public bool PersistOnShutdown { get; set; }

        public QueueSettings()
        {
            MaxPending = 10000;
            SnapshotIntervalSeconds = 30;
            PersistOnShutdown = true;
        }
    }

    /// <summary>日志段配置（<c>logging</c>）。</summary>
    public class LoggingSettings
    {
        /// <summary>日志目录（相对程序目录）。</summary>
        public string Directory { get; set; }

        /// <summary>保留天数。</summary>
        public int RetainDays { get; set; }

        /// <summary>是否记录原始通讯帧（高频，默认关）。</summary>
        public bool LogCommFrames { get; set; }

        /// <summary>最低级别：Debug / Info / Warn / Error。</summary>
        public string MinLevel { get; set; }

        public LoggingSettings()
        {
            Directory = "data/logs";
            RetainDays = 90;
            LogCommFrames = false;
            MinLevel = "Info";
        }
    }

    /// <summary>界面段配置（<c>ui</c>）。</summary>
    public class UiSettings
    {
        /// <summary>主题：<c>dark</c> / <c>light</c>（默认浅色，车间强光下更易读）。</summary>
        public string Theme { get; set; }

        /// <summary>界面语言。</summary>
        public string Language { get; set; }

        /// <summary>公司名（标题栏）。</summary>
        public string CompanyName { get; set; }

        /// <summary>产线名。</summary>
        public string LineName { get; set; }

        /// <summary>客户 Logo 路径（相对程序目录）。</summary>
        public string LogoPath { get; set; }

        public UiSettings()
        {
            Theme = "light";
            Language = "zh-CN";
            CompanyName = "华际光电";
            LineName = "2# 总装线";
            LogoPath = "branding/logo.png";
        }

        /// <summary>
        /// 是否深色主题。只有配置里明确写 <c>dark</c> 才进深色，
        /// 其余（含空值 / 拼写错误）一律回退浅色——不能因为一个拼写错误让车间屏幕突然变黑。
        /// </summary>
        public bool IsDark
        {
            get { return string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase); }
        }
    }
}
