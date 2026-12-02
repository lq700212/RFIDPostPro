using System.Collections.Generic;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 应用配置根对象（对应 <c>appsettings.json</c>）。
    ///
    /// <para>
    /// 【为什么用 JSON 而不是继续用 ini】<br/>
    /// 旧版 <c>data\系统文件.ini</c> 是 GBK 编码、段名写死设备数量、无嵌套结构
    /// （Docs/05 §3）。JSON 能表达数组（设备数量任意）、UTF-8 可读、
    /// 可纳入版本管理（Docs/02 FR-06.1）。
    /// </para>
    ///
    /// <para>
    /// 【为什么不用 Microsoft.Extensions.Configuration】<br/>
    /// 那个包为了"多源合并 + 热重载 + 环境变量"引入了一整套依赖，
    /// 本项目只有一个本地 JSON 文件、改完提示重启即可（Docs/02 FR-06.3 允许）。
    /// 用 System.Text.Json（net472 需 NuGet）或 DataContractJsonSerializer（内置）
    /// 直接读写更轻。实现见 Infrastructure/Storage/JsonConfigRepository。
    /// </para>
    ///
    /// <para>
    /// 【字段默认值纪律】所有默认值必须与 Docs/05 §2 的表格逐项对齐——
    /// 现场工程师会拿文档对配置，值不一致会让人怀疑文档过时。
    /// </para>
    /// </summary>
    public class AppSettings
    {
        /// <summary>读写器相关配置。</summary>
        public ReaderSettings Reader { get; set; }

        /// <summary>MES 服务器配置。</summary>
        public MesSettings Mes { get; set; }

        /// <summary>业务规则配置。</summary>
        public BusinessSettings Business { get; set; }

        /// <summary>队列与持久化配置。</summary>
        public QueueSettings Queue { get; set; }

        /// <summary>日志配置。</summary>
        public LoggingSettings Logging { get; set; }

        /// <summary>界面配置。</summary>
        public UiSettings Ui { get; set; }

        /// <summary>产线工位定义（显式列表，绝不按 1~N 推算）。</summary>
        public List<Entities.Station> Stations { get; set; }

        public AppSettings()
        {
            Reader = new ReaderSettings();
            Mes = new MesSettings();
            Business = new BusinessSettings();
            Queue = new QueueSettings();
            Logging = new LoggingSettings();
            Ui = new UiSettings();
            Stations = new List<Entities.Station>();
        }
    }

    /// <summary>读写器段配置（<c>reader</c>）。</summary>
    public class ReaderSettings
    {
        /// <summary>连接超时（毫秒，默认 3000）。对不可达 IP 不会拖几十秒。</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>单次读超时（毫秒，默认 500）。</summary>
        public int ReadTimeoutMs { get; set; }

        /// <summary>轮询间隔（毫秒，默认 200）。</summary>
        public int PollIntervalMs { get; set; }

        /// <summary>校验算法插件名（默认 <c>None</c>——厂家算法未确认前不校验，见 IReaderChecksum）。</summary>
        public string Checksum { get; set; }

        /// <summary>帧级重试次数（默认 3）。</summary>
        public int FrameRetry { get; set; }

        /// <summary>设备列表（数量任意）。</summary>
        public List<Entities.ReaderConfig> Devices { get; set; }

        public ReaderSettings()
        {
            ConnectTimeoutMs = 3000;
            ReadTimeoutMs = 500;
            PollIntervalMs = 200;
            Checksum = "None";
            FrameRetry = 3;
            Devices = new List<Entities.ReaderConfig>();
        }
    }

    /// <summary>MES 服务器段配置（<c>mes</c>）。</summary>
    public class MesSettings
    {
        /// <summary>服务器 IP。</summary>
        public string Ip { get; set; }

        /// <summary>服务器端口（默认 6001）。</summary>
        public int Port { get; set; }

        /// <summary>连接超时（毫秒）。</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>发送/等待回复超时（毫秒）。</summary>
        public int SendTimeoutMs { get; set; }

        /// <summary>协议模式：<c>legacy</c>（逐字节兼容旧版）/ <c>extended</c>。</summary>
        public string Protocol { get; set; }

        /// <summary>行结束符（默认 CRLF）。</summary>
        public string LineEnding { get; set; }

        /// <summary>重连退避上限（毫秒，默认 30000）：5→10→20→30 秒。</summary>
        public int ReconnectMaxBackoffMs { get; set; }

        public MesSettings()
        {
            Port = 6001;
            ConnectTimeoutMs = 3000;
            SendTimeoutMs = 3000;
            Protocol = "legacy";
            LineEnding = "\r\n";
            ReconnectMaxBackoffMs = 30000;
        }

        /// <summary>是否扩展协议模式。</summary>
        public bool IsExtended
        {
            get { return string.Equals(Protocol, "extended", System.StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>业务规则段配置（<c>business</c>，旧版 <c>[标签重发参数]</c>）。</summary>
    public class BusinessSettings
    {
        /// <summary>去重窗口秒数（旧版 <c>标签过滤时间=120</c>）。</summary>
        public int DedupWindowSeconds { get; set; }

        /// <summary>重发间隔秒数（旧版 <c>标签重发间隔=30</c>）。</summary>
        public int ResendIntervalSeconds { get; set; }

        /// <summary>重发次数上限（旧版 <c>标签重发次数=2</c>）。</summary>
        public int ResendMaxTimes { get; set; }

        /// <summary>是否启用重发（旧版 <c>是否重发=TRUE</c>）。</summary>
        public bool EnableResend { get; set; }

        /// <summary>工位起始编号（旧版 <c>工位起始编号=1</c>，仅用于新建配置时的默认提示）。</summary>
        public int StationStartIndex { get; set; }

        /// <summary>EPC 解析正则。</summary>
        public string EpcParseRegex { get; set; }

        public BusinessSettings()
        {
            DedupWindowSeconds = 120;
            ResendIntervalSeconds = 30;
            ResendMaxTimes = 2;
            EnableResend = true;
            StationStartIndex = 1;
            EpcParseRegex = Protocols.EpcParser.DefaultPattern;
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
        /// 是否深色主题。
        /// <para>
        /// 【默认值为什么是浅色】用户明确要求默认浅色；只有配置里明确写
        /// <c>dark</c> 才进深色，其余（含空值/拼写错误）一律回退浅色——
        /// 不能因为一个拼写错误让车间屏幕突然变黑。
        /// </para>
        /// </summary>
        public bool IsDark
        {
            get { return string.Equals(Theme, "dark", System.StringComparison.OrdinalIgnoreCase); }
        }
    }
}
