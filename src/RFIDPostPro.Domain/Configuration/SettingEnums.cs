using System;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>读写器的连接方式（每台设备可单独选）。</summary>
    public enum ReaderTransport
    {
        /// <summary>上位机主动连读写器（读写器工作在服务端模式，默认）。</summary>
        TcpClient = 0,

        /// <summary>上位机监听端口，等读写器主动接入（读写器工作在客户端模式）。</summary>
        TcpServer = 1,

        /// <summary>RS232 / RS485 串口直连。</summary>
        Serial = 2
    }

    /// <summary>读写器的采集方式。</summary>
    public enum InventoryMode
    {
        /// <summary>逐口轮询：每口先设天线再发盘存命令，一问多答。最通用。</summary>
        PollPerAntenna = 0,

        /// <summary>快速轮询：一条命令让读写器自动轮转多个天线，天线号从应答里解。</summary>
        FastRoundRobin = 1,

        /// <summary>被动接收：不发盘存命令，只收读写器主动上传的标签帧。</summary>
        Passive = 2
    }

    /// <summary>帧校验算法。</summary>
    public enum ChecksumAlgorithm
    {
        /// <summary>累加和取反加一：<c>(~sum + 1) &amp; 0xFF</c>。QBG985N / R2000 系口径。</summary>
        NegSum8 = 0,

        /// <summary>累加和取低 8 位。</summary>
        Sum8 = 1,

        /// <summary>全部字节异或。</summary>
        Xor8 = 2,

        /// <summary>不校验（校验位填 0，收帧即认）。</summary>
        None = 3,

        /// <summary>CRC16/Modbus，两字节，低字节在前。</summary>
        Crc16Modbus = 4,

        /// <summary>CRC16/MCRF4XX（多项式 0x8408、初值 0xFFFF），两字节，低字节在前。Gen2 空中接口同款。</summary>
        Crc16Mcrf4xx = 5
    }

    /// <summary>下行应答怎么与在途记录对上号。</summary>
    public enum EchoMode
    {
        /// <summary>应答里必须同时包含本条记录的载体号与工位号（旧版口径，默认）。</summary>
        CarrierStation = 0,

        /// <summary>应答里必须包含本条报文的流水号（<c>{seq}</c>）。服务器只回流水号时用。</summary>
        Sequence = 1,

        /// <summary>不校验，任何一行应答都当作当前记录的结果。服务器确实什么都不回显时才用。</summary>
        None = 2
    }

    /// <summary>标签数据解码方式（提取载体号之前的第一步）。</summary>
    public enum EpcDecodeMode
    {
        /// <summary>不解码，直接用十六进制文本。</summary>
        None = 0,

        /// <summary>十六进制转 ASCII 字符（标签里直接写了可读编码时用）。</summary>
        HexToAscii = 1,

        /// <summary>
        /// 十六进制转十进制文本。默认整串当一个大整数；
        /// <see cref="BusinessSettings.CarrierDecimalBytes"/> 大于 0 时只取前 N 字节
        /// （本线口径：前 12 字节是盘子序列号，<c>0x751</c> → <c>1873</c>）。
        /// </summary>
        HexToDecimal = 2,

        /// <summary>字节序颠倒后当整数转十进制（小端编码的数字标签）。</summary>
        ReverseHexToDecimal = 3
    }

    /// <summary>从解码后的文本里提取载体号的方式。</summary>
    public enum EpcExtractMode
    {
        /// <summary>正则表达式，取 <c>carrier</c> 命名组。</summary>
        Regex = 0,

        /// <summary>取末尾 N 个字符。</summary>
        LastN = 1,

        /// <summary>从固定位置截取固定长度。</summary>
        Substring = 2,

        /// <summary>整串就是载体号。</summary>
        Whole = 3
    }

    /// <summary>
    /// 上报策略：同一个「载体 + 工位」被反复读到时，什么时候产生过账记录。
    /// </summary>
    public enum ReportMode
    {
        /// <summary>纯时间窗：窗口内不重复上报，窗口过后再报。最简单，不看离开。</summary>
        Window = 0,

        /// <summary>进入事件：载体进入天线场上报一次，在场期间不重复，离开后再进立即再报。</summary>
        FirstSeen = 1,

        /// <summary>周期重报：载体在场期间每隔 N 秒重复上报一次。</summary>
        Periodic = 2,

        /// <summary>稳定确认：连续读到 N 次才上报（防误读、防串读），之后同进入事件。</summary>
        Stable = 3,

        /// <summary>进出事件：进入报一条 IN，离开报一条 OUT。</summary>
        EnterLeave = 4
    }

    /// <summary>一次盘存里同一天线读到多张标签时的取舍。</summary>
    public enum MultiTagPolicy
    {
        /// <summary>全部处理。</summary>
        All = 0,

        /// <summary>每天线只取信号最强的一张（工位上有多张标签、只关心最近的那张时用）。</summary>
        Strongest = 1
    }

    /// <summary>工艺路线校验不通过时的处理。</summary>
    public enum RouteAction
    {
        /// <summary>照常上报，只记告警。</summary>
        Warn = 0,

        /// <summary>不上报，记告警（由 MES 之外的一道防线拦截）。</summary>
        Block = 1
    }

    /// <summary>MES 对接的传输方式。</summary>
    public enum MesTransport
    {
        /// <summary>上位机主动连 MES 的 TCP 端口。</summary>
        TcpClient = 0,

        /// <summary>上位机监听端口，等 MES 主动来连。</summary>
        TcpServer = 1,

        /// <summary>串口（经串口服务器或直连）。</summary>
        Serial = 2,

        /// <summary>HTTP 请求（每条记录一个 GET/POST）。</summary>
        Http = 3,

        /// <summary>不上报，只采集与记录。</summary>
        None = 4
    }

    /// <summary>文本报文的字符编码。</summary>
    public enum TextEncodingName
    {
        /// <summary>ASCII（默认，与旧版一致）。</summary>
        ASCII = 0,

        /// <summary>UTF-8。</summary>
        UTF8 = 1,

        /// <summary>GBK（国标汉字）。</summary>
        GBK = 2
    }

    /// <summary>过账结果的声音提示（上位机声卡）。</summary>
    public enum ResultSound
    {
        /// <summary>不响。</summary>
        None = 0,

        /// <summary>MES 接收成功响一声。</summary>
        Success = 1,

        /// <summary>被拒绝或失败时响警示音。</summary>
        Failure = 2,

        /// <summary>成功、失败都响。</summary>
        Both = 3
    }

    /// <summary>过账方向（进出事件模式用）。</summary>
    public enum ReadDirection
    {
        /// <summary>进入（默认）。</summary>
        In = 0,

        /// <summary>离开。</summary>
        Out = 1
    }

    /// <summary>
    /// 配置项的取值工具。
    ///
    /// <para>
    /// 【为什么配置里存字符串而不是枚举】<c>appsettings.json</c> 是现场工程师手改的，
    /// 枚举一旦写错一个字母，反序列化就会整份失败并被重置成默认配置（设备全丢）。
    /// 存字符串 + 宽容解析，写错时只是这一项回落默认值，其余配置照常生效。
    /// </para>
    /// </summary>
    public static class SettingEnums
    {
        /// <summary>
        /// 把配置文本解析成枚举。大小写不敏感、忽略首尾空白；认不出时返回
        /// <paramref name="fallback"/>（不抛异常）。
        /// </summary>
        public static TEnum Parse<TEnum>(string text, TEnum fallback) where TEnum : struct
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;

            TEnum result;
            if (Enum.TryParse(text.Trim(), true, out result)
                && Enum.IsDefined(typeof(TEnum), result))
                return result;

            return fallback;
        }

        /// <summary>
        /// 把"逗号 / 分号 / 空白 / 换行"分隔的列表文本拆成数组（空项剔除）。
        /// </summary>
        public static string[] ParseList(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new string[0];

            string[] parts = text.Split(new[] { ';', ',', '，', '；', '\r', '\n', '\t', ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            return parts;
        }
    }
}
