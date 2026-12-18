using System;
using System.Globalization;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Storage;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>配置项在界面上的编辑器形态。</summary>
    public enum FieldKind
    {
        /// <summary>单行文本框。</summary>
        Text = 0,

        /// <summary>整数（可带单位）。</summary>
        Number = 1,

        /// <summary>多行文本（模板、命令列表、请求头）。</summary>
        Memo = 2,

        /// <summary>下拉选择（枚举或固定几个取值）。</summary>
        Option = 3,

        /// <summary>开关。</summary>
        Toggle = 4
    }

    /// <summary>
    /// 一个配置项的定义：它在配置里的位置、怎么显示、怎么读写。
    /// <para>
    /// 【为什么全部用字符串读写】界面上的编辑器只有"文本 / 开关 / 下拉"三种，
    /// 值统一以文本流转，保存前再做一次严格解析。这样 90 多个配置项共用一套
    /// 编辑器模板，新增一项只要在这里加一行，不用再写 XAML。
    /// </para>
    /// </summary>
    public sealed class FieldDef
    {
        /// <summary>配置里的路径（如 <c>reader.frame.checksum</c>），显示在名称下方，方便对照配置文件。</summary>
        public string Path { get; set; }

        /// <summary>中文名称。</summary>
        public string Title { get; set; }

        /// <summary>说明（给现场工程师看的一句话）。</summary>
        public string Tip { get; set; }

        /// <summary>单位（ms、秒、次……），没有则为空。</summary>
        public string Unit { get; set; }

        /// <summary>出厂默认值的文本。</summary>
        public string DefaultValue { get; set; }

        public FieldKind Kind { get; set; }

        /// <summary>用等宽字体显示（十六进制、模板、正则）。</summary>
        public bool Mono { get; set; }

        /// <summary>下拉选项（仅 <see cref="FieldKind.Option"/>）。</summary>
        public SettingOption[] Options { get; set; }

        /// <summary>读当前值（文本）。</summary>
        public Func<AppSettings, string> Get { get; set; }

        /// <summary>写值；解析不了就保持原值（编辑过程中不打断输入）。</summary>
        public Action<AppSettings, string> Set { get; set; }

        /// <summary>严格写值：解析不了返回 false（保存前用）。</summary>
        public Func<AppSettings, string, bool> TrySet { get; set; }

        /// <summary>是否显示（依赖其它配置项的值）。</summary>
        public Func<AppSettings, bool> Show { get; set; }

        /// <summary>值到显示文本的转换（没有就原样显示）。</summary>
        public Func<string, string> ToDisplay { get; set; }

        /// <summary>显示文本到值的转换。</summary>
        public Func<string, string> FromDisplay { get; set; }

        /// <summary>只在 <paramref name="condition"/> 成立时显示这一项。</summary>
        public FieldDef When(Func<AppSettings, bool> condition)
        {
            Show = condition;
            return this;
        }

        /// <summary>用等宽字体显示。</summary>
        public FieldDef AsMono()
        {
            Mono = true;
            return this;
        }

        /// <summary>值的显示方式与存储方式不同时（如行结束符：显示 \r\n，存真实控制字符）。</summary>
        public FieldDef WithDisplay(Func<string, string> to, Func<string, string> from)
        {
            ToDisplay = to;
            FromDisplay = from;
            return this;
        }

        /// <summary>取某份配置里这一项的值，转成显示文本。</summary>
        public string Display(AppSettings settings)
        {
            string raw = Get(settings) ?? "";
            return ToDisplay == null ? raw : ToDisplay(raw);
        }
    }

    /// <summary>一个配置分组（左侧导航的一项）。</summary>
    public sealed class GroupDef
    {
        public const string ToolsKey = "tools";

        public string Key { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public FieldDef[] Fields { get; set; }

        /// <summary>是不是"试算工具"这个特殊分组。</summary>
        public bool IsTools
        {
            get { return Key == ToolsKey; }
        }

        public GroupDef(string key, string title, string subtitle, params FieldDef[] fields)
        {
            Key = key;
            Title = title;
            Subtitle = subtitle;
            Fields = fields;
        }
    }

    /// <summary>
    /// 通用配置页的全部配置项清单（元数据）。
    ///
    /// <para>
    /// 【为什么要这张表】到现场能不能"只改配置不改代码"，取决于每个不确定的地方
    /// 是否都在界面上露出来。这里逐项登记：路径、名称、说明、默认值、编辑器形态、
    /// 什么时候显示。新增一个配置项 = 模型里加属性 + 这里加一行，界面自动出现。
    /// </para>
    ///
    /// <para>
    /// 【取值方式用强类型委托】读写都经过 <c>s.Reader.Frame.Header</c> 这样的表达式，
    /// 属性改名时编译器会报错，不会出现"界面写着、其实读写的是别的字段"。
    /// </para>
    /// </summary>
    public static class ProtocolCatalog
    {
        /// <summary>出厂默认值从这里取（"已改"标记与"恢复默认"都对着它）。</summary>
        private static readonly AppSettings Defaults = DefaultSettingsFactory.Create();

        public static readonly GroupDef[] Groups = Build();

        private static GroupDef[] Build()
        {
            return new[]
            {
                new GroupDef("reader", Loc.T("读写器通讯"), Loc.T("超时 · 设备地址 · 心跳 · 初始化命令"),
                    Num("reader.connectTimeoutMs", Loc.T("连接超时"),
                        Loc.T("连读写器时最多等这么久。现场网络不稳、经常连不上时可适当加大。"), "ms",
                        s => s.Reader.ConnectTimeoutMs, (s, v) => s.Reader.ConnectTimeoutMs = v),
                    Num("reader.readTimeoutMs", Loc.T("应答超时"),
                        Loc.T("发出一条命令后等应答的时间（普通命令）。盘存另有「盘存超时」。"), "ms",
                        s => s.Reader.ReadTimeoutMs, (s, v) => s.Reader.ReadTimeoutMs = v),
                    Num("reader.pollIntervalMs", Loc.T("轮询间隔"),
                        Loc.T("两轮轮询之间的停顿。0 = 不停顿，读写器一回结束帧就发下一轮。"), "ms",
                        s => s.Reader.PollIntervalMs, (s, v) => s.Reader.PollIntervalMs = v),
                    Num("reader.frameRetry", Loc.T("无应答重试"),
                        Loc.T("一条命令没等到应答时，同一轮里最多再发几次。"), "次",
                        s => s.Reader.FrameRetry, (s, v) => s.Reader.FrameRetry = v),
                    Num("reader.address", Loc.T("设备地址"),
                        Loc.T("帧里的设备地址（0~254）。设备列表里单独填了地址的以设备为准；")
                        + Loc.T("多台读写器挂同一条 485 总线时，每台的地址必须不同。"), "",
                        s => s.Reader.Address, (s, v) => s.Reader.Address = v),
                    Num("reader.heartbeatIntervalSeconds", Loc.T("心跳周期"),
                        Loc.T("读写器长时间没有收发时，每隔这么久发一条心跳确认它还在；连续 3 次没应答就断开重连。")
                        + Loc.T("0 = 关闭心跳。必须大于「连接超时」，否则心跳会不断打断重连。"), "秒",
                        s => s.Reader.HeartbeatIntervalSeconds, (s, v) => s.Reader.HeartbeatIntervalSeconds = v),
                    Memo("reader.startupCommands", Loc.T("初始化命令"),
                        Loc.T("每次连上读写器后自动下发的命令，一条一行（也认分号分隔）。")
                        + Loc.T("会写进读写器 Flash 的命令（设蜂鸣器模式、设发射功率）放这里，只下发一次。")
                        + Loc.T("可用 {addr} 代表设备地址。"),
                        s => s.Reader.StartupCommands, (s, v) => s.Reader.StartupCommands = v)),

                new GroupDef("frame", Loc.T("帧格式"), Loc.T("帧头 · 长度口径 · 校验 · 应答识别"),
                    Toggle("reader.frame.hasHeader", Loc.T("帧以帧头开始"),
                        Loc.T("国产 UHF 模块大多有一个帧头字节（如 A0）。帧直接以长度开头、没有帧头的协议把它关掉。"),
                        s => s.Reader.Frame.HasHeader, (s, v) => s.Reader.Frame.HasHeader = v),
                    Hex("reader.frame.header", Loc.T("帧头"),
                        Loc.T("请求帧的第一个字节，按厂家手册填。"), true,
                        s => s.Reader.Frame.Header, (s, v) => s.Reader.Frame.Header = v)
                        .When(s => s.Reader.Frame.HasHeader),
                    Num("reader.frame.lengthOffset", Loc.T("长度口径"),
                        Loc.T("整帧长度 = LEN 字节的值 + 这个数。2 = LEN 表示它之后的字节数（QBG985N）；")
                        + Loc.T("1 = LEN 表示帧头之后的字节数；0 = LEN 就是整帧长度；3 = LEN 只含数据区和校验位。"), "",
                        s => s.Reader.Frame.LengthOffset, (s, v) => s.Reader.Frame.LengthOffset = v),
                    Toggle("reader.frame.hasAddress", Loc.T("含设备地址"),
                        Loc.T("LEN 之后是否有 1 字节设备地址。没有地址的协议关掉它。"),
                        s => s.Reader.Frame.HasAddress, (s, v) => s.Reader.Frame.HasAddress = v),
                    Toggle("reader.frame.commandBeforeAddress", Loc.T("命令在地址之前"),
                        Loc.T("帧布局是「长度 命令 地址」时打开；默认是「长度 地址 命令」。"),
                        s => s.Reader.Frame.CommandBeforeAddress, (s, v) => s.Reader.Frame.CommandBeforeAddress = v)
                        .When(s => s.Reader.Frame.HasAddress),
                    Choice<ChecksumAlgorithm>("reader.frame.checksum", Loc.T("校验算法"),
                        Loc.T("按厂家手册选。选错时发出去的命令读写器不认、读回来的帧全部报校验失败。")
                        + Loc.T("现场拿不准就用「试算工具」里贴一帧真实应答逐个试。"),
                        s => s.Reader.Frame.Checksum, (s, v) => s.Reader.Frame.Checksum = v),
                    Num("reader.frame.checksumStart", Loc.T("校验起始字节"),
                        Loc.T("从帧的第几个字节开始算校验：0 = 含帧头（QBG985N）；1 = 从 LEN 起。")
                        + Loc.T("手册写「除校验位外所有字节求和」就是 0。"), "",
                        s => s.Reader.Frame.ChecksumStart, (s, v) => s.Reader.Frame.ChecksumStart = v)
                        .When(s => s.Reader.Frame.ChecksumAlgorithm != RFIDPostPro.Domain.Configuration.ChecksumAlgorithm.None),
                    Text("reader.frame.replyHeaders", Loc.T("应答帧头"),
                        Loc.T("应答帧的帧头，十六进制、逗号分隔（如 E4,E0）。留空 = 与请求帧头相同。")
                        + Loc.T("读写器主动上传的帧用别的帧头时必须填，否则收不到。"),
                        s => s.Reader.Frame.ReplyHeaders, (s, v) => s.Reader.Frame.ReplyHeaders = v).AsMono(),
                    Hex("reader.frame.replyCommandXor", Loc.T("应答命令字偏移"),
                        Loc.T("应答的命令字 = 请求的命令字 XOR 这个值。QBG985N 的应答命令字与请求相同，填 0；")
                        + Loc.T("有的协议应答把最高位置 1，填 0x80。"), false,
                        s => s.Reader.Frame.ReplyCommandXor, (s, v) => s.Reader.Frame.ReplyCommandXor = v),
                    Hex("reader.frame.successCode", Loc.T("成功状态码"),
                        Loc.T("应答数据区第一个字节等于它表示命令执行成功。填 -1 表示不检查状态码。"), false,
                        s => s.Reader.Frame.SuccessCode, (s, v) => s.Reader.Frame.SuccessCode = v)),

                new GroupDef("commands", Loc.T("命令模板"), Loc.T("十六进制模板 · 首字节是命令码 · 帧头、长度、校验自动补"),
                    Text("reader.commands.getFirmware", Loc.T("读固件版本"),
                        Loc.T("用来确认读写器按协议应答（通讯体检、心跳都用它）。"),
                        s => s.Reader.Commands.GetFirmware, (s, v) => s.Reader.Commands.GetFirmware = v).AsMono(),
                    Text("reader.commands.setAntenna", Loc.T("设天线"),
                        Loc.T("切到某一口天线，{ant} 会替换成天线号（0~7）。留空 = 不发这条命令")
                        + Loc.T("（单口读写器、被动接收模式）。"),
                        s => s.Reader.Commands.SetAntenna, (s, v) => s.Reader.Commands.SetAntenna = v).AsMono()
                        .When(s => s.Reader.InventoryModeValue != RFIDPostPro.Domain.Configuration.InventoryMode.Passive),
                    Text("reader.commands.inventory", Loc.T("盘存命令"),
                        Loc.T("读标签的命令。{session} {target} {repeat} 取自「采集方式」组；")
                        + Loc.T("被动接收模式下只用它的首字节来认应答。"),
                        s => s.Reader.Commands.Inventory, (s, v) => s.Reader.Commands.Inventory = v).AsMono()
                        .When(s => s.Reader.InventoryModeValue != RFIDPostPro.Domain.Configuration.InventoryMode.FastRoundRobin),
                    Text("reader.commands.fastInventory", Loc.T("快速轮询命令"),
                        Loc.T("一条命令让读写器轮转多口天线。{ant0}~{ant7} 替换成各天线的停留次数")
                        + Loc.T("（不参与轮询的天线自动填 FF），{interval} 是相邻天线之间的间隔毫秒数，{repeat} 是重复次数。"),
                        s => s.Reader.Commands.FastInventory, (s, v) => s.Reader.Commands.FastInventory = v).AsMono()
                        .When(s => s.Reader.InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.FastRoundRobin),
                    Text("reader.commands.heartbeat", Loc.T("心跳命令"),
                        Loc.T("心跳时发的命令，一般与「读固件版本」相同。留空 = 不发心跳。"),
                        s => s.Reader.Commands.Heartbeat, (s, v) => s.Reader.Commands.Heartbeat = v).AsMono()),

                new GroupDef("inventory", Loc.T("采集方式"), Loc.T("怎么读标签"),
                    Choice<InventoryMode>("reader.inventoryMode", Loc.T("采集方式"),
                        Loc.T("逐口轮询最通用；读写器支持一条命令轮转多口时选快速轮询；")
                        + Loc.T("读写器工作在自动模式、自己往上发标签时选被动接收。"),
                        s => s.Reader.InventoryMode, (s, v) => s.Reader.InventoryMode = v),
                    Num("reader.inventorySession", Loc.T("盘存 Session"),
                        Loc.T("Gen2 协议的 Session 参数（0~3）。手册推荐 S1。"), "",
                        s => s.Reader.InventorySession, (s, v) => s.Reader.InventorySession = v)
                        .When(s => s.Reader.InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.PollPerAntenna),
                    Num("reader.inventoryTarget", Loc.T("盘存 Target"),
                        Loc.T("Gen2 协议的 Target：0 = A，1 = B。"), "",
                        s => s.Reader.InventoryTarget, (s, v) => s.Reader.InventoryTarget = v)
                        .When(s => s.Reader.InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.PollPerAntenna),
                    Num("reader.inventoryRepeat", Loc.T("盘存重复次数"),
                        Loc.T("一条盘存命令内部连续盘存几次。标签多、偶尔漏读时加大。"), "次",
                        s => s.Reader.InventoryRepeat, (s, v) => s.Reader.InventoryRepeat = v),
                    Num("reader.inventoryTimeoutMs", Loc.T("盘存超时"),
                        Loc.T("发出盘存后等到结束帧的最长时间。重复次数调大时要相应加大。"), "ms",
                        s => s.Reader.InventoryTimeoutMs, (s, v) => s.Reader.InventoryTimeoutMs = v)
                        .When(s => s.Reader.InventoryModeValue != RFIDPostPro.Domain.Configuration.InventoryMode.Passive),
                    Num("reader.fastInventoryStay", Loc.T("每口停留次数"),
                        Loc.T("快速轮询时每口天线连续盘存几次再换下一口。"), "次",
                        s => s.Reader.FastInventoryStay, (s, v) => s.Reader.FastInventoryStay = v)
                        .When(s => s.Reader.InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.FastRoundRobin),
                    Num("reader.fastInventoryIntervalMs", Loc.T("换口间隔"),
                        Loc.T("快速轮询时相邻两根天线之间的间隔。"), "ms",
                        s => s.Reader.FastInventoryIntervalMs, (s, v) => s.Reader.FastInventoryIntervalMs = v)
                        .When(s => s.Reader.InventoryModeValue == RFIDPostPro.Domain.Configuration.InventoryMode.FastRoundRobin)),

                new GroupDef("tagReply", Loc.T("标签应答解析"), Loc.T("从应答数据区里取出 EPC · 天线 · 信号"),
                    Num("reader.tagReply.leadBytes", Loc.T("EPC 前导字节数"),
                        Loc.T("数据区里 EPC 之前有几个字节。QBG985N：FreqAnt + PC 两字节 = 3。"), "字节",
                        s => s.Reader.TagReply.LeadBytes, (s, v) => s.Reader.TagReply.LeadBytes = v),
                    Num("reader.tagReply.tailBytes", Loc.T("EPC 尾部字节数"),
                        Loc.T("数据区里 EPC 之后有几个字节。EPC 长度取自 PC 时不用它。"), "字节",
                        s => s.Reader.TagReply.TailBytes, (s, v) => s.Reader.TagReply.TailBytes = v),
                    Toggle("reader.tagReply.epcLengthFromPc", Loc.T("EPC 长度取自 PC"),
                        Loc.T("打开：EPC 字节数 = (PC >> 11) × 2；关闭：EPC 字节数 = 数据区长度 − 前导 − 尾部。"),
                        s => s.Reader.TagReply.EpcLengthFromPc, (s, v) => s.Reader.TagReply.EpcLengthFromPc = v),
                    Num("reader.tagReply.pcByte", Loc.T("PC 字段位置"),
                        Loc.T("PC 第一个字节在数据区里的下标（从 0 数）。"), "",
                        s => s.Reader.TagReply.PcByte, (s, v) => s.Reader.TagReply.PcByte = v)
                        .When(s => s.Reader.TagReply.EpcLengthFromPc),
                    Num("reader.tagReply.antennaByte", Loc.T("天线号位置"),
                        Loc.T("天线号在数据区里的下标。填 -1 = 应答里没有天线号，用当前正在轮询的那一口。"), "",
                        s => s.Reader.TagReply.AntennaByte, (s, v) => s.Reader.TagReply.AntennaByte = v),
                    Hex("reader.tagReply.antennaMask", Loc.T("天线号掩码"),
                        Loc.T("取天线号时按位与。四通道读写器取低两位填 03；应答直接给完整天线号（0~7）时填 FF。"), true,
                        s => s.Reader.TagReply.AntennaMask, (s, v) => s.Reader.TagReply.AntennaMask = v)
                        .When(s => s.Reader.TagReply.AntennaByte >= 0),
                    Num("reader.tagReply.antennaOffset", Loc.T("天线号偏移"),
                        Loc.T("有的读写器天线号从 1 开始，本软件从 0 开始，这种情况填 -1。"), "",
                        s => s.Reader.TagReply.AntennaOffset, (s, v) => s.Reader.TagReply.AntennaOffset = v)
                        .When(s => s.Reader.TagReply.AntennaByte >= 0),
                    Num("reader.tagReply.rssiByte", Loc.T("信号字段位置"),
                        Loc.T("RSSI 字节在数据区里的下标。-1 = 最后一个字节；-2 = 应答里没有 RSSI。"), "",
                        s => s.Reader.TagReply.RssiByte, (s, v) => s.Reader.TagReply.RssiByte = v),
                    Toggle("reader.tagReply.rssiHighBitSelectsAntennaGroup", Loc.T("RSSI 高位表示天线组"),
                        Loc.T("八通道读写器：RSSI 最高位为 1 表示天线 4~7（天线号再加 4）。"),
                        s => s.Reader.TagReply.RssiHighBitSelectsAntennaGroup,
                        (s, v) => s.Reader.TagReply.RssiHighBitSelectsAntennaGroup = v)
                        .When(s => s.Reader.TagReply.RssiByte >= 0),
                    Num("reader.tagReply.rssiBase", Loc.T("信号换算基准"),
                        Loc.T("信号强度(dBm) = (RSSI & 0x7F) − 这个值。QBG985N 为 129。"), "",
                        s => s.Reader.TagReply.RssiBase, (s, v) => s.Reader.TagReply.RssiBase = v)
                        .When(s => s.Reader.TagReply.RssiByte >= 0),
                    Num("reader.tagReply.minTagDataLength", Loc.T("最短标签数据区"),
                        Loc.T("数据区短于这么多字节的帧不算标签应答。"), "字节",
                        s => s.Reader.TagReply.MinTagDataLength, (s, v) => s.Reader.TagReply.MinTagDataLength = v),
                    Toggle("reader.tagReply.tagDataLengthEven", Loc.T("标签数据区为偶数"),
                        Loc.T("用来把长度为奇数的帧（如结束帧）排除在标签之外。"),
                        s => s.Reader.TagReply.TagDataLengthEven, (s, v) => s.Reader.TagReply.TagDataLengthEven = v),
                    Text("reader.tagReply.endFrameDataLengths", Loc.T("结束帧数据区长度"),
                        Loc.T("数据区长度是这些数值的帧是「盘存结束帧」，逗号分隔。"),
                        s => s.Reader.TagReply.EndFrameDataLengths, (s, v) => s.Reader.TagReply.EndFrameDataLengths = v),
                    Text("reader.tagReply.errorFrameDataLengths", Loc.T("错误帧数据区长度"),
                        Loc.T("数据区长度是这些数值的帧是「错误码帧 / 未接天线」，逗号分隔。"),
                        s => s.Reader.TagReply.ErrorFrameDataLengths, (s, v) => s.Reader.TagReply.ErrorFrameDataLengths = v)),

                new GroupDef("carrier", Loc.T("载体号与过滤"), Loc.T("标签数据 → 载体号 · 哪些标签不要"),
                    Choice<EpcDecodeMode>("business.epcDecode", Loc.T("解码方式"),
                        Loc.T("提取载体号之前的第一步。标签里直接写了可读编码（如 30 32 34 34 = 0244）选「十六进制转 ASCII」。"),
                        s => s.Business.EpcDecode, (s, v) => s.Business.EpcDecode = v),
                    Num("business.carrierDecimalBytes", Loc.T("十进制取前 N 字节"),
                        Loc.T("解码方式选「十六进制转十进制」时，只把前 N 个字节当整数（12 字节 = 前 24 个十六进制字符）。")
                        + Loc.T("0 = 整串。本线填 12：前 12 字节是盘子序列号，后 12 字节是芯片 TID。"), "字节",
                        s => s.Business.CarrierDecimalBytes, (s, v) => s.Business.CarrierDecimalBytes = v)
                        .When(s => s.Business.DecodeMode == RFIDPostPro.Domain.Configuration.EpcDecodeMode.HexToDecimal
                                || s.Business.DecodeMode == RFIDPostPro.Domain.Configuration.EpcDecodeMode.ReverseHexToDecimal),
                    Choice<EpcExtractMode>("business.epcExtract", Loc.T("提取方式"),
                        Loc.T("从解码后的文本里怎么得到载体号。规则复杂时用正则。"),
                        s => s.Business.EpcExtract, (s, v) => s.Business.EpcExtract = v),
                    Memo("business.epcParseRegex", Loc.T("提取正则"),
                        Loc.T("必须含 carrier 命名组，如 ^(?<carrier>.+)$。写错会自动退回「整串透传」并在保存时提示。"),
                        s => s.Business.EpcParseRegex, (s, v) => s.Business.EpcParseRegex = v)
                        .When(s => s.Business.ExtractMode == RFIDPostPro.Domain.Configuration.EpcExtractMode.Regex),
                    Num("business.carrierLastN", Loc.T("取末 N 位"),
                        Loc.T("取解码后文本的最后 N 个字符作为载体号。"), "位",
                        s => s.Business.CarrierLastN, (s, v) => s.Business.CarrierLastN = v)
                        .When(s => s.Business.ExtractMode == RFIDPostPro.Domain.Configuration.EpcExtractMode.LastN),
                    Num("business.carrierStart", Loc.T("截取起点"),
                        Loc.T("从解码后文本的第几个字符开始截取（从 0 数）。"), "",
                        s => s.Business.CarrierStart, (s, v) => s.Business.CarrierStart = v)
                        .When(s => s.Business.ExtractMode == RFIDPostPro.Domain.Configuration.EpcExtractMode.Substring),
                    Num("business.carrierLength", Loc.T("截取长度"),
                        Loc.T("截取多少个字符。"), "位",
                        s => s.Business.CarrierLength, (s, v) => s.Business.CarrierLength = v)
                        .When(s => s.Business.ExtractMode == RFIDPostPro.Domain.Configuration.EpcExtractMode.Substring),
                    Num("business.carrierPadWidth", Loc.T("补零宽度"),
                        Loc.T("载体号不足这么多位时在左边补零（默认 4：28 → 0028；5 位不截断）。0 = 不补。"), "位",
                        s => s.Business.CarrierPadWidth, (s, v) => s.Business.CarrierPadWidth = v),
                    Num("business.rssiMinDbm", Loc.T("信号门限"),
                        Loc.T("弱于这个信号强度的标签直接丢弃，用来压制邻线串读。填负数，如 -70；0 = 不过滤。"), "dBm",
                        s => s.Business.RssiMinDbm, (s, v) => s.Business.RssiMinDbm = v),
                    Text("business.epcPrefixes", Loc.T("只处理这些前缀"),
                        Loc.T("只处理以这些十六进制前缀开头的标签，分号分隔。留空 = 不限制。"),
                        s => s.Business.EpcPrefixes, (s, v) => s.Business.EpcPrefixes = v).AsMono(),
                    Text("business.epcIgnorePrefixes", Loc.T("忽略这些前缀"),
                        Loc.T("以这些十六进制前缀开头的标签直接丢弃，分号分隔。"),
                        s => s.Business.EpcIgnorePrefixes, (s, v) => s.Business.EpcIgnorePrefixes = v).AsMono(),
                    Choice<MultiTagPolicy>("business.multiTagPolicy", Loc.T("多标签取舍"),
                        Loc.T("一次盘存里同一根天线读到多张标签时的取舍。"),
                        s => s.Business.MultiTagPolicy, (s, v) => s.Business.MultiTagPolicy = v)),

                new GroupDef("report", Loc.T("上报策略"), Loc.T("同一个载体在同一个工位，什么时候算一条过账"),
                    Choice<ReportMode>("business.reportMode", Loc.T("上报策略"),
                        Loc.T("时间窗去重最简单、状态落盘、重启不丢；其余四种靠内存里的在场状态，程序重启后")
                        + Loc.T("正在工位上的载体会再报一次。对重复上报敏感的现场用时间窗。"),
                        s => s.Business.ReportMode, (s, v) => s.Business.ReportMode = v),
                    Num("business.dedupWindowSeconds", Loc.T("去重窗口"),
                        Loc.T("窗口内同一「载体 + 工位」不重复上报，窗口过后再报。"), "秒",
                        s => s.Business.DedupWindowSeconds, (s, v) => s.Business.DedupWindowSeconds = v)
                        .When(s => s.Business.ReportModeValue == RFIDPostPro.Domain.Configuration.ReportMode.Window),
                    Num("business.repeatIntervalSeconds", Loc.T("重报间隔"),
                        Loc.T("载体还停在工位上时，每隔这么久重复上报一次。"), "秒",
                        s => s.Business.RepeatIntervalSeconds, (s, v) => s.Business.RepeatIntervalSeconds = v)
                        .When(s => s.Business.ReportModeValue == RFIDPostPro.Domain.Configuration.ReportMode.Periodic),
                    Num("business.confirmCount", Loc.T("确认次数"),
                        Loc.T("连续读到这么多次才算真正进入（防误读、防串读）。"), "次",
                        s => s.Business.ConfirmCount, (s, v) => s.Business.ConfirmCount = v)
                        .When(s => s.Business.ReportModeValue == RFIDPostPro.Domain.Configuration.ReportMode.Stable),
                    Num("business.leaveTimeoutSeconds", Loc.T("离开判定"),
                        Loc.T("这么多秒没再读到，就认为载体已离开工位。"), "秒",
                        s => s.Business.LeaveTimeoutSeconds, (s, v) => s.Business.LeaveTimeoutSeconds = v)
                        .When(s => s.Business.ReportModeValue != RFIDPostPro.Domain.Configuration.ReportMode.Window),
                    Toggle("business.routeCheckEnabled", Loc.T("工艺路线校验"),
                        Loc.T("打开后载体必须按下面的路线顺序经过工位。默认关闭：防跳站一般由 MES 负责，")
                        + Loc.T("上位机这道只是在脏数据发出去之前先拦一下。"),
                        s => s.Business.RouteCheckEnabled, (s, v) => s.Business.RouteCheckEnabled = v),
                    Text("business.routeStations", Loc.T("工艺路线"),
                        Loc.T("按顺序写的工位号，逗号分隔，如 0003,0004,0005。不在路线里的工位不校验。"),
                        s => s.Business.RouteStations, (s, v) => s.Business.RouteStations = v).AsMono()
                        .When(s => s.Business.RouteCheckEnabled),
                    Choice<RouteAction>("business.routeAction", Loc.T("不通过时"),
                        Loc.T("路线不对的记录是只告警，还是不发给 MES。"),
                        s => s.Business.RouteAction, (s, v) => s.Business.RouteAction = v)
                        .When(s => s.Business.RouteCheckEnabled)),

                new GroupDef("station", Loc.T("工位编号"), Loc.T("工位号格式 · 映射页与批量建线的校验口径"),
                    Memo("business.stationIdPattern", Loc.T("工位号格式（正则）"),
                        Loc.T("「工位映射」与「批量建线」都按这个正则校验工位号。默认 ^\\d{4}(_\\d+)?$ = 4 位数字，")
                        + Loc.T("可带出工位后缀（如 0001、4107_1）。")
                        + Loc.T("换项目时改成实际格式，比如 ^[A-Z]\\d{3}$。写坏的正则会自动退回默认规则并在保存时提示，不会让映射页失效。"),
                        s => s.Business.StationIdPattern, (s, v) => s.Business.StationIdPattern = v).AsMono()),

                new GroupDef("resend", Loc.T("重发与队列"), Loc.T("上报失败怎么办 · 断线时缓存多少"),
                    Toggle("business.enableResend", Loc.T("启用重发"),
                        Loc.T("没收到应答或发送失败时，隔一段时间重发。"),
                        s => s.Business.EnableResend, (s, v) => s.Business.EnableResend = v),
                    Num("business.resendIntervalSeconds", Loc.T("重发间隔"),
                        Loc.T("两次尝试之间等多久。"), "秒",
                        s => s.Business.ResendIntervalSeconds, (s, v) => s.Business.ResendIntervalSeconds = v)
                        .When(s => s.Business.EnableResend),
                    Num("business.resendMaxTimes", Loc.T("重发次数上限"),
                        Loc.T("用尽后这条记录判为「失败」并移出队列。重发的报文与首发相同。"), "次",
                        s => s.Business.ResendMaxTimes, (s, v) => s.Business.ResendMaxTimes = v)
                        .When(s => s.Business.EnableResend),
                    Toggle("business.retryOnReject", Loc.T("被拒绝也重发"),
                        Loc.T("MES 明确回「失败」时是否也重发。默认关：拒绝通常是业务判定（如跳站），")
                        + Loc.T("重发只会再被拒一次。服务器偶发抖动误回失败时可以打开。"),
                        s => s.Business.RetryOnReject, (s, v) => s.Business.RetryOnReject = v),
                    Num("queue.maxPending", Loc.T("待发队列上限"),
                        Loc.T("MES 断线时最多缓存这么多条记录，满了丢最旧的并记告警。"), "条",
                        s => s.Queue.MaxPending, (s, v) => s.Queue.MaxPending = v),
                    Num("queue.snapshotIntervalSeconds", Loc.T("落盘周期"),
                        Loc.T("待发队列与去重表每隔这么久写一次盘（退出时也会写）。"), "秒",
                        s => s.Queue.SnapshotIntervalSeconds, (s, v) => s.Queue.SnapshotIntervalSeconds = v)),

                new GroupDef("mes", Loc.T("MES 对接"), Loc.T("怎么连 · 报文长什么样 · 怎么判成败"),
                    Toggle("mes.reportEnabled", Loc.T("上报闸门"),
                        Loc.T("关闭：照常采集与记录，但不发给 MES（记录标为「未上报」）。")
                        + Loc.T("现场调试先关着，在数据查询里核对载体号、工位和报文，确认无误再打开。"),
                        s => s.Mes.ReportEnabled, (s, v) => s.Mes.ReportEnabled = v)
                        .When(s => s.Mes.TransportValue != RFIDPostPro.Domain.Configuration.MesTransport.None),
                    Choice<MesTransport>("mes.transport", Loc.T("传输方式"),
                        Loc.T("上位机与 MES 之间走什么通道。选「不上报」则只采集、不连接任何服务器。"),
                        s => s.Mes.Transport, (s, v) => s.Mes.Transport = v),
                    Text("mes.ip", Loc.T("IP 地址"),
                        Loc.T("TCP 客户端：MES 的 IP。TCP 服务端：只接受这个来源 IP 的接入，留空 = 不限制。"),
                        s => s.Mes.Ip, (s, v) => s.Mes.Ip = v).AsMono()
                        .When(s => IsTcp(s.Mes.TransportValue)),
                    Num("mes.port", Loc.T("端口"),
                        Loc.T("TCP 客户端：MES 的端口。TCP 服务端：本机监听端口。"), "",
                        s => s.Mes.Port, (s, v) => s.Mes.Port = v)
                        .When(s => IsTcp(s.Mes.TransportValue)),
                    Text("mes.serialPort", Loc.T("串口"),
                        Loc.T("串口名，如 COM1。"),
                        s => s.Mes.SerialPort, (s, v) => s.Mes.SerialPort = v)
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Serial),
                    Num("mes.baudRate", Loc.T("波特率"),
                        Loc.T("串口波特率。8 数据位、1 停止位、无校验固定不变。"), "",
                        s => s.Mes.BaudRate, (s, v) => s.Mes.BaudRate = v)
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Serial),
                    Text("mes.url", Loc.T("HTTP 地址"),
                        "如 http://10.254.0.12:8080/api/rfid/post",
                        s => s.Mes.Url, (s, v) => s.Mes.Url = v).AsMono()
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Http),
                    Opt("mes.httpMethod", "HTTP 方法", "GET 把报文接在地址后面，POST 把报文放进请求体。",
                        HttpMethods,
                        s => s.Mes.HttpMethod, (s, v) => s.Mes.HttpMethod = v)
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Http),
                    Text("mes.httpContentType", "内容类型",
                        "POST 请求的 Content-Type，如 application/json、text/plain。",
                        s => s.Mes.HttpContentType, (s, v) => s.Mes.HttpContentType = v)
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Http),
                    Memo("mes.httpHeaders", "附加请求头",
                        "每行一条「名称: 值」，如 Authorization: Bearer xxx。",
                        s => s.Mes.HttpHeaders, (s, v) => s.Mes.HttpHeaders = v)
                        .When(s => s.Mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.Http),
                    Choice<TextEncodingName>("mes.encoding", "字符编码",
                        "报文里带中文时按 MES 的要求选 UTF-8 或 GBK。",
                        s => s.Mes.Encoding, (s, v) => s.Mes.Encoding = v)
                        .When(s => IsLine(s.Mes.TransportValue)),
                    Text("mes.lineEnding", "行结束符",
                        "一行报文的结尾。填 \\r\\n 或 \\n（反斜杠照写），HEX:03 表示任意字节；留空 = 不带。",
                        s => s.Mes.LineEnding, (s, v) => s.Mes.LineEnding = v).AsMono()
                        // 配置里存的是真实控制字符，界面显示成字面的 \r\n 才看得清、改得动
                        .WithDisplay(TextTemplate.LineEndingToDisplay, v => TextTemplate.ResolveLineEnding(v, ""))
                        .When(s => IsLine(s.Mes.TransportValue)),
                    Memo("mes.messageTemplate", "上行报文模板",
                        "占位符：{carrier} 载体号、{station} 工位号、{stationName} 工位名、"
                        + "{epc} 原始标签、{rssi} 信号、{ant} 天线（0 基）、{ant1} 天线（1 基）、"
                        + "{reader} {readerName} 读写器、{direction} 进入 IN / 离开 OUT、"
                        + "{date} {time} {ms} {datetime} 读取时刻、{seq} 六位流水号、{id} 记录号。"
                        + "反斜杠转义 \\r \\n \\t \\xHH。",
                        s => s.Mes.MessageTemplate, (s, v) => s.Mes.MessageTemplate = v)
                        .When(s => s.Mes.TransportValue != RFIDPostPro.Domain.Configuration.MesTransport.None),
                    Opt("mes.replyMode", "应答方式", "等一行应答并判成败，还是发出去就算成功。",
                        ReplyModes,
                        s => s.Mes.ReplyMode, (s, v) => s.Mes.ReplyMode = v)
                        .When(s => s.Mes.TransportValue != RFIDPostPro.Domain.Configuration.MesTransport.None),
                    Text("mes.successKeywords", "成功关键字",
                        "应答里包含其中任何一个就算成功，分号分隔，大小写不敏感。留空 = 有应答就算成功。",
                        s => s.Mes.SuccessKeywords, (s, v) => s.Mes.SuccessKeywords = v).AsMono()
                        .When(s => IsLine(s.Mes.TransportValue) && !s.Mes.NoReply),
                    Text("mes.failureKeywords", "失败关键字",
                        "应答里包含其中任何一个就算失败，分号分隔。失败关键字优先于成功关键字判断。",
                        s => s.Mes.FailureKeywords, (s, v) => s.Mes.FailureKeywords = v).AsMono()
                        .When(s => IsLine(s.Mes.TransportValue) && !s.Mes.NoReply),
                    Choice<EchoMode>("mes.echoMode", "应答核对",
                        "怎么确认一行应答是在回答当前这条记录。对不上的应答只进诊断、不参与判定。",
                        s => s.Mes.EchoMode, (s, v) => s.Mes.EchoMode = v)
                        .When(s => IsLine(s.Mes.TransportValue) && !s.Mes.NoReply),
                    Num("mes.connectTimeoutMs", "连接超时", "连 MES 时最多等这么久。", "ms",
                        s => s.Mes.ConnectTimeoutMs, (s, v) => s.Mes.ConnectTimeoutMs = v)
                        .When(s => IsLine(s.Mes.TransportValue)),
                    Num("mes.sendTimeoutMs", "上报超时",
                        "发出报文后等应答的时间。无应答方式下也是 HTTP 请求的超时。", "ms",
                        s => s.Mes.SendTimeoutMs, (s, v) => s.Mes.SendTimeoutMs = v)
                        .When(s => s.Mes.TransportValue != RFIDPostPro.Domain.Configuration.MesTransport.None),
                    Num("mes.reconnectMaxBackoffMs", "重连退避上限",
                        "MES 断线后重连间隔从 5 秒起翻倍，最大到这个值。", "ms",
                        s => s.Mes.ReconnectMaxBackoffMs, (s, v) => s.Mes.ReconnectMaxBackoffMs = v)
                        .When(s => IsLine(s.Mes.TransportValue))),

                new GroupDef("feedback", "现场反馈", "过账有了结果，怎么告诉操作员",
                    Choice<ResultSound>("feedback.resultSound", "声音提示",
                        "通过上位机声卡播放。默认只在失败时响：不响 = 正常，响了 = 要处理。",
                        s => s.Feedback.ResultSound, (s, v) => s.Feedback.ResultSound = v),
                    Text("feedback.successCommand", "成功命令",
                        "过账成功后向来源读写器下发的命令（十六进制模板，可用 {addr} {result}），"
                        + "用来点亮指示灯或三色灯的绿灯。留空 = 不下发。",
                        s => s.Feedback.SuccessCommand, (s, v) => s.Feedback.SuccessCommand = v).AsMono(),
                    Text("feedback.failureCommand", "失败命令",
                        "过账被拒绝或判死后下发的命令（红灯 / 蜂鸣）。留空 = 不下发。",
                        s => s.Feedback.FailureCommand, (s, v) => s.Feedback.FailureCommand = v).AsMono(),
                    Num("feedback.commandThrottleMs", "反馈间隔",
                        "两条反馈之间的最短间隔，防止 MES 断线时连续蜂鸣。0 = 不节流。", "ms",
                        s => s.Feedback.CommandThrottleMs, (s, v) => s.Feedback.CommandThrottleMs = v)),

                new GroupDef(GroupDef.ToolsKey, "试算工具", "贴真实数据进来，改到对为止")
            };
        }

        /// <summary>HTTP 方法（配置里存的就是字符串，不是枚举）。</summary>
        private static readonly SettingOption[] HttpMethods =
        {
            new SettingOption("POST", "POST", "报文放进请求体。"),
            new SettingOption("GET", "GET", "报文接在地址后面作为查询串。")
        };

        /// <summary>MES 应答方式（配置里存字符串）。</summary>
        private static readonly SettingOption[] ReplyModes =
        {
            new SettingOption("Line", "等一行应答", "收到一行应答后按关键字判成败。"),
            new SettingOption("None", "不等应答", "发出去就算成功。单工的串口或单向网关用。")
        };

        private static bool IsTcp(RFIDPostPro.Domain.Configuration.MesTransport t)
        {
            return t == RFIDPostPro.Domain.Configuration.MesTransport.TcpClient
                || t == RFIDPostPro.Domain.Configuration.MesTransport.TcpServer;
        }

        private static bool IsLine(RFIDPostPro.Domain.Configuration.MesTransport t)
        {
            return t == RFIDPostPro.Domain.Configuration.MesTransport.TcpClient
                || t == RFIDPostPro.Domain.Configuration.MesTransport.TcpServer
                || t == RFIDPostPro.Domain.Configuration.MesTransport.Serial;
        }

        // ==================== 字段构造 ====================

        private static FieldDef Num(string path, string title, string tip, string unit,
            Func<AppSettings, int> get, Action<AppSettings, int> set)
        {
            return new FieldDef
            {
                Path = path, Title = title, Tip = tip, Unit = unit, Kind = FieldKind.Number,
                DefaultValue = get(Defaults).ToString(CultureInfo.InvariantCulture),
                Get = s => get(s).ToString(CultureInfo.InvariantCulture),
                Set = (s, v) => { int n; if (TryInt(v, false, out n)) set(s, n); },
                TrySet = (s, v) => { int n; if (!TryInt(v, false, out n)) return false; set(s, n); return true; }
            };
        }

        /// <summary>按十六进制显示的整数（帧头、掩码、状态码）。输入时 0xA0、A0、160 都认。</summary>
        private static FieldDef Hex(string path, string title, string tip, bool mask,
            Func<AppSettings, int> get, Action<AppSettings, int> set)
        {
            FieldDef f = Num(path, title, tip, "", get, set);
            f.Mono = true;
            f.DefaultValue = ToHex(get(Defaults), mask);
            f.Get = s => ToHex(get(s), mask);
            f.Set = (s, v) => { int n; if (TryInt(v, true, out n)) set(s, n); };
            f.TrySet = (s, v) => { int n; if (!TryInt(v, true, out n)) return false; set(s, n); return true; };
            return f;
        }

        private static string ToHex(int value, bool mask)
        {
            if (value < 0) return value.ToString(CultureInfo.InvariantCulture);
            return mask ? value.ToString("X2", CultureInfo.InvariantCulture)
                        : "0x" + value.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 解析整数。<paramref name="allowBareHex"/> 为 true 时两位的 A0 按十六进制算
        /// （只给帧头、掩码这类项用——普通数字里的 12 必须还是十二）。
        /// </summary>
        private static bool TryInt(string text, bool allowBareHex, out int value)
        {
            value = 0;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return false;

            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return int.TryParse(t.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)
                    && value >= 0;
            }

            if (allowBareHex && t.Length <= 2 && IsHexPair(t))
                return int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

            return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool IsHexPair(string t)
        {
            foreach (char c in t)
            {
                if (Uri.IsHexDigit(c)) continue;
                return false;
            }
            return true;
        }

        private static FieldDef Text(string path, string title, string tip,
            Func<AppSettings, string> get, Action<AppSettings, string> set)
        {
            return new FieldDef
            {
                Path = path, Title = title, Tip = tip, Kind = FieldKind.Text,
                DefaultValue = get(Defaults) ?? "",
                Get = s => get(s) ?? "",
                Set = set,
                TrySet = (s, v) => { set(s, v); return true; }
            };
        }

        private static FieldDef Memo(string path, string title, string tip,
            Func<AppSettings, string> get, Action<AppSettings, string> set)
        {
            FieldDef f = Text(path, title, tip, get, set);
            f.Kind = FieldKind.Memo;
            f.Mono = true;
            return f;
        }

        private static FieldDef Toggle(string path, string title, string tip,
            Func<AppSettings, bool> get, Action<AppSettings, bool> set)
        {
            return new FieldDef
            {
                Path = path, Title = title, Tip = tip, Kind = FieldKind.Toggle,
                DefaultValue = get(Defaults) ? "true" : "false",
                Get = s => get(s) ? "true" : "false",
                Set = (s, v) => set(s, IsTrue(v)),
                TrySet = (s, v) =>
                {
                    if (!IsBool(v)) return false;
                    set(s, IsTrue(v));
                    return true;
                }
            };
        }

        private static FieldDef Choice<TEnum>(string path, string title, string tip,
            Func<AppSettings, string> get, Action<AppSettings, string> set) where TEnum : struct
        {
            return Opt(path, title, tip, SettingLabels.Options<TEnum>(), get, set);
        }

        private static FieldDef Opt(string path, string title, string tip, SettingOption[] options,
            Func<AppSettings, string> get, Action<AppSettings, string> set)
        {
            return new FieldDef
            {
                Path = path, Title = title, Tip = tip, Kind = FieldKind.Option, Options = options,
                DefaultValue = get(Defaults) ?? "",
                Get = s => get(s) ?? "",
                Set = set,
                TrySet = (s, v) => { set(s, v); return true; }
            };
        }

        private static bool IsTrue(string v)
        {
            string t = (v ?? "").Trim();
            return t == "1" || string.Equals(t, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBool(string v)
        {
            string t = (v ?? "").Trim();
            return t == "0" || t == "1"
                || string.Equals(t, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "false", StringComparison.OrdinalIgnoreCase);
        }
    }
}
