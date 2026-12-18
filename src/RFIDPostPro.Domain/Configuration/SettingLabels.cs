using System;
using System.ComponentModel;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 一个可选项：配置里存的值、界面显示的文案键、一句话说明键。
    /// <para>
    /// 【显示文案为什么是计算属性】<see cref="Label"/> / <see cref="Tip"/> 存的是简体中文原文键，
    /// 读的时候经 <see cref="LocCore.T"/> 查当前语言；切换语言时发 <see cref="INotifyPropertyChanged"/>
    /// 通知让下拉列表与已选项即时刷新（SettingOption 不是 VM，不能靠 ViewModelBase 的自动刷新）。
    /// 比较与持久化只看 <see cref="Value"/>，不受翻译影响。
    /// </para>
    /// </summary>
    public sealed class SettingOption : INotifyPropertyChanged
    {
        private readonly string _labelKey;
        private readonly string _tipKey;

        public string Value { get; set; }

        public string Label { get { return LocCore.T(_labelKey); } }
        public string Tip { get { return LocCore.T(_tipKey); } }

        public event PropertyChangedEventHandler PropertyChanged;

        public SettingOption(string value, string label, string tip)
        {
            Value = value;
            _labelKey = label ?? "";
            _tipKey = tip ?? "";
            LocCore.LanguageChanged += OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;
            try
            {
                handler(this, new PropertyChangedEventArgs("Label"));
                handler(this, new PropertyChangedEventArgs("Tip"));
            }
            catch { }
        }

        public override string ToString()
        {
            return Label;
        }
    }

    /// <summary>
    /// 配置枚举的中文名称表：界面下拉框显示它，配置文件里存英文值。
    ///
    /// <para>
    /// 【为什么单独放一个类】枚举的英文值是配置文件的契约（现场工程师手改、
    /// 历史配置要能继续读），中文名是给人看的，两者会各自演化。
    /// 不用 <c>[Description]</c> 特性：net472 下读特性要反射，且说明文字带换行、
    /// 引号时写进特性很别扭；集中写在一个文件里，改文案一眼看全。
    /// </para>
    /// </summary>
    public static class SettingLabels
    {
        /// <summary>某个枚举的全部选项（按定义顺序）。</summary>
        public static SettingOption[] Options<TEnum>() where TEnum : struct
        {
            Array values = Enum.GetValues(typeof(TEnum));
            SettingOption[] result = new SettingOption[values.Length];

            for (int i = 0; i < values.Length; i++)
            {
                object value = values.GetValue(i);
                result[i] = new SettingOption(value.ToString(), LabelKey(value), TipKey(value));
            }
            return result;
        }

        /// <summary>枚举值的中文名（没有登记的回落英文值）。</summary>
        public static string Label(object value)
        {
            return LocCore.T(LabelKey(value));
        }

        /// <summary>枚举值的一句话说明（没有登记的为空）。</summary>
        public static string Tip(object value)
        {
            return LocCore.T(TipKey(value));
        }

        /// <summary>显示文案的中文原文键（给 SettingOption 做延迟查表用）。</summary>
        private static string LabelKey(object value)
        {
            if (value == null) return "";

            if (value is ReaderTransport) return LabelOf((ReaderTransport)value);
            if (value is InventoryMode) return LabelOf((InventoryMode)value);
            if (value is ChecksumAlgorithm) return LabelOf((ChecksumAlgorithm)value);
            if (value is EchoMode) return LabelOf((EchoMode)value);
            if (value is EpcDecodeMode) return LabelOf((EpcDecodeMode)value);
            if (value is EpcExtractMode) return LabelOf((EpcExtractMode)value);
            if (value is ReportMode) return LabelOf((ReportMode)value);
            if (value is MultiTagPolicy) return LabelOf((MultiTagPolicy)value);
            if (value is RouteAction) return LabelOf((RouteAction)value);
            if (value is MesTransport) return LabelOf((MesTransport)value);
            if (value is TextEncodingName) return LabelOf((TextEncodingName)value);
            if (value is ResultSound) return LabelOf((ResultSound)value);

            return value.ToString();
        }

        private static string TipKey(object value)
        {
            if (value == null) return "";

            if (value is ReaderTransport) return TipOf((ReaderTransport)value);
            if (value is InventoryMode) return TipOf((InventoryMode)value);
            if (value is ChecksumAlgorithm) return TipOf((ChecksumAlgorithm)value);
            if (value is EchoMode) return TipOf((EchoMode)value);
            if (value is EpcDecodeMode) return TipOf((EpcDecodeMode)value);
            if (value is EpcExtractMode) return TipOf((EpcExtractMode)value);
            if (value is ReportMode) return TipOf((ReportMode)value);
            if (value is MultiTagPolicy) return TipOf((MultiTagPolicy)value);
            if (value is RouteAction) return TipOf((RouteAction)value);
            if (value is MesTransport) return TipOf((MesTransport)value);
            if (value is TextEncodingName) return TipOf((TextEncodingName)value);
            if (value is ResultSound) return TipOf((ResultSound)value);

            return "";
        }

        private static string LabelOf(ReaderTransport v)
        {
            switch (v)
            {
                case ReaderTransport.TcpClient: return "TCP 客户端";
                case ReaderTransport.TcpServer: return "TCP 服务端";
                default: return "串口";
            }
        }

        private static string TipOf(ReaderTransport v)
        {
            switch (v)
            {
                case ReaderTransport.TcpClient: return "上位机主动连读写器（读写器工作在服务端模式）。最常见。";
                case ReaderTransport.TcpServer: return "上位机监听端口，等读写器主动接入（读写器工作在客户端模式）。";
                default: return "RS232 / RS485 串口直连。多台挂同一条 485 总线时，每台的设备地址必须不同。";
            }
        }

        private static string LabelOf(InventoryMode v)
        {
            switch (v)
            {
                case InventoryMode.PollPerAntenna: return "逐口轮询";
                case InventoryMode.FastRoundRobin: return "快速轮询";
                default: return "被动接收";
            }
        }

        private static string TipOf(InventoryMode v)
        {
            switch (v)
            {
                case InventoryMode.PollPerAntenna: return "每口先「设天线」再发「盘存」，一问多答。最通用，同一时刻只有一口在工作。";
                case InventoryMode.FastRoundRobin: return "一条命令让读写器自己轮转多口天线，天线号从应答里解。更快，但要读写器支持。";
                default: return "不发盘存命令，只收读写器主动上传的标签帧（读写器工作在自动模式 / 客户端模式）。";
            }
        }

        private static string LabelOf(ChecksumAlgorithm v)
        {
            switch (v)
            {
                case ChecksumAlgorithm.NegSum8: return "累加取反加一";
                case ChecksumAlgorithm.Sum8: return "累加和";
                case ChecksumAlgorithm.Xor8: return "异或";
                case ChecksumAlgorithm.None: return "不校验";
                case ChecksumAlgorithm.Crc16Modbus: return "CRC16 Modbus";
                default: return "CRC16 MCRF4XX";
            }
        }

        private static string TipOf(ChecksumAlgorithm v)
        {
            switch (v)
            {
                case ChecksumAlgorithm.NegSum8: return "(~累加和 + 1) 取低 8 位。QBG985N / R2000 系读写器口径。";
                case ChecksumAlgorithm.Sum8: return "全部字节累加后取低 8 位。";
                case ChecksumAlgorithm.Xor8: return "全部字节逐个异或。";
                case ChecksumAlgorithm.None: return "不校验：发送时校验位填 0，收到的帧不验校验、只靠帧头和长度分帧。";
                case ChecksumAlgorithm.Crc16Modbus: return "两字节校验，低字节在前。";
                default: return "两字节校验（多项式 0x8408、初值 0xFFFF），低字节在前。Gen2 空中接口同款。";
            }
        }

        private static string LabelOf(EchoMode v)
        {
            switch (v)
            {
                case EchoMode.CarrierStation: return "核对载体号和工位号";
                case EchoMode.Sequence: return "核对流水号";
                default: return "不核对";
            }
        }

        private static string TipOf(EchoMode v)
        {
            switch (v)
            {
                case EchoMode.CarrierStation: return "应答里必须同时出现本条记录的载体号和工位号，才算是在回答它。旧版口径。";
                case EchoMode.Sequence: return "应答里必须出现本条报文的流水号（{seq}）。服务器只回流水号时用。";
                default: return "任何一行应答都当作当前记录的结果。服务器确实什么都不回显时才用，有迟到回包时会误判。";
            }
        }

        private static string LabelOf(EpcDecodeMode v)
        {
            switch (v)
            {
                case EpcDecodeMode.HexToAscii: return "十六进制转 ASCII";
                case EpcDecodeMode.HexToDecimal: return "十六进制转十进制";
                case EpcDecodeMode.ReverseHexToDecimal: return "字节倒序后转十进制";
                default: return "不解码";
            }
        }

        private static string TipOf(EpcDecodeMode v)
        {
            switch (v)
            {
                case EpcDecodeMode.HexToAscii: return "标签里直接写了可读编码时用，如 30 32 34 34 → 0244。";
                case EpcDecodeMode.HexToDecimal: return "十六进制当整数转十进制文本；「十进制取前 N 字节」大于 0 时只取前段（本线取前 12 字节：0x751 → 1873）。";
                case EpcDecodeMode.ReverseHexToDecimal: return "字节顺序颠倒后当整数转十进制（小端编码的数字标签）。";
                default: return "直接拿十六进制文本去做下一步提取。";
            }
        }

        private static string LabelOf(EpcExtractMode v)
        {
            switch (v)
            {
                case EpcExtractMode.LastN: return "取末 N 位";
                case EpcExtractMode.Substring: return "固定位置截取";
                case EpcExtractMode.Whole: return "整串";
                default: return "正则表达式";
            }
        }

        private static string TipOf(EpcExtractMode v)
        {
            switch (v)
            {
                case EpcExtractMode.LastN: return "取解码后文本的最后 N 个字符。";
                case EpcExtractMode.Substring: return "从固定位置截取固定长度。";
                case EpcExtractMode.Whole: return "解码后的整串就是载体号。";
                default: return "正则表达式，取 carrier 命名组。规则复杂时用。";
            }
        }

        private static string LabelOf(ReportMode v)
        {
            switch (v)
            {
                case ReportMode.FirstSeen: return "进入事件";
                case ReportMode.Periodic: return "周期重报";
                case ReportMode.Stable: return "稳定确认";
                case ReportMode.EnterLeave: return "进出事件";
                default: return "时间窗去重";
            }
        }

        private static string TipOf(ReportMode v)
        {
            switch (v)
            {
                case ReportMode.FirstSeen: return "载体进入天线场上报一次，在场期间不重复，离开后再进立即再报。";
                case ReportMode.Periodic: return "载体在场期间每隔 N 秒重复上报一次。";
                case ReportMode.Stable: return "连续读到 N 次才算真正进入（防误读、防串读），之后同进入事件。";
                case ReportMode.EnterLeave: return "进入报一条「进入」，离开报一条「离开」（报文里用 {direction} 区分）。";
                default: return "窗口内同一「载体 + 工位」不重复，窗口过后再报。不看离开，状态落盘、重启不丢。";
            }
        }

        private static string LabelOf(MultiTagPolicy v)
        {
            return v == MultiTagPolicy.Strongest ? "每天线只取最强" : "全部处理";
        }

        private static string TipOf(MultiTagPolicy v)
        {
            return v == MultiTagPolicy.Strongest
                ? "一次盘存里同一根天线读到多张标签时，只保留信号最强的一张。工位上有多张标签、只关心最近那张时用。"
                : "读到的标签全部交给后续流程。";
        }

        private static string LabelOf(RouteAction v)
        {
            return v == RouteAction.Block ? "拦截不上报" : "只告警";
        }

        private static string TipOf(RouteAction v)
        {
            return v == RouteAction.Block
                ? "路线不对的记录不发给 MES，记一条告警。"
                : "照常上报，只记一条告警。";
        }

        private static string LabelOf(MesTransport v)
        {
            switch (v)
            {
                case MesTransport.TcpServer: return "TCP 服务端";
                case MesTransport.Serial: return "串口";
                case MesTransport.Http: return "HTTP";
                case MesTransport.None: return "不上报";
                default: return "TCP 客户端";
            }
        }

        private static string TipOf(MesTransport v)
        {
            switch (v)
            {
                case MesTransport.TcpServer: return "上位机监听端口，等 MES 主动来连。";
                case MesTransport.Serial: return "串口直连或经串口服务器。";
                case MesTransport.Http: return "每条记录发一个 GET / POST 请求，响应体按关键字判定成败。";
                case MesTransport.None: return "只采集与记录，不向任何服务器上报。";
                default: return "上位机主动连 MES 的 TCP 端口，一行一条报文。最常见。";
            }
        }

        private static string LabelOf(TextEncodingName v)
        {
            switch (v)
            {
                case TextEncodingName.UTF8: return "UTF-8";
                case TextEncodingName.GBK: return "GBK";
                default: return "ASCII";
            }
        }

        private static string TipOf(TextEncodingName v)
        {
            switch (v)
            {
                case TextEncodingName.UTF8: return "报文含中文时用。";
                case TextEncodingName.GBK: return "报文含中文、且 MES 按国标编码收时用。";
                default: return "纯英文数字。旧版口径。";
            }
        }

        private static string LabelOf(ResultSound v)
        {
            switch (v)
            {
                case ResultSound.Success: return "成功时响";
                case ResultSound.Failure: return "失败时响";
                case ResultSound.Both: return "成功失败都响";
                default: return "不响";
            }
        }

        private static string TipOf(ResultSound v)
        {
            switch (v)
            {
                case ResultSound.Success: return "MES 接收成功响一声提示音。";
                case ResultSound.Failure: return "被拒绝或判死时响警示音。默认：不响 = 正常，响了 = 要处理。";
                case ResultSound.Both: return "成功提示音、失败警示音。";
                default: return "不放任何声音。";
            }
        }
    }
}
