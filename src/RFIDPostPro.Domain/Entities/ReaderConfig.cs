using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 天线 → 工位 的映射。
    ///
    /// <para>
    /// 【为什么映射要显式配置而不是算法推算】现场实测发现：一台读写器的 8 个天线
    /// 并不总是对应连续工位，而且同一工位可能被多个天线覆盖（相邻工位互相读到，用于冗余）。
    /// 所以是「N 对 N」关系，必须用表。
    /// </para>
    /// </summary>
    public class AntennaMapping
    {
        /// <summary>所属读写器 Id（如 <c>R1</c>）。</summary>
        public string ReaderId { get; set; }

        /// <summary>天线物理口（0~7，0 基）。</summary>
        public int Index { get; set; }

        /// <summary>
        /// 对应读点级工位号（MES 上报口径，如进站 <c>4101</c>、出站 <c>4101_1</c>；
        /// 7/10 号站单读点直接 <c>4107</c>/<c>4110</c>）。空 = 未映射（界面标黄，不参与轮询）。
        /// 站级统计/查找用 <see cref="StationIdFormat.BaseOf"/> 归回基础站号。
        /// </summary>
        public string StationId { get; set; }

        /// <summary>
        /// 工位名称（客户《天线逐口确认表》"工位名称"列原文，如 <c>1_1号站</c> / <c>1_2号站</c>）。
        ///
        /// <para>
        /// 【为什么逐口存】同一站的两个读点名称不同（进站（缓存）1_1号站、出站（人工）1_2号站），
        /// 站级 <see cref="Station.DisplayName"/> 只能存一个名字；2026-12-22 起同一站
        /// 两个读点还分属进站/出站两个上报工位号（41XX / 41XX_1），名称也只能逐口存。
        /// 客户口径就是逐口命名，这里照抄。
        /// </para>
        /// <para>
        /// 只用于界面辨识、设备详情与读取记录的工位名展示，不参与报文
        /// （默认 MES 模板只用工位号）。空 = 界面只显示工位号。
        /// </para>
        /// </summary>
        public string StationName { get; set; }

        /// <summary>是否启用该天线。停用后该口不轮询。</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 读点名称（2026-12-22 客户确认口径：双读点站为"进站（缓存）" / "出站（人工）" /
        /// "出站（螺丝机）"，只有一个启用读点的 7/10 号站保留原工艺名"口子胶" / "重合机进料"，
        /// 空口为"空"）。
        ///
        /// <para>
        /// 【为什么要有这个字段】现场一个站可能接多个读点：产品先经过缓存位（进站）、
        /// 再到人工/设备位（出站），两个点都要读；新口径下两个读点的上报工位号还不同
        /// （41XX / 41XX_1）。名称只用于界面辨识与排障（"到底是缓存位没读到，还是人工位没读到"），
        /// 不进入报文。空 = 界面只显示天线口。
        /// </para>
        /// </summary>
        public string PointName { get; set; }

        /// <summary>
        /// 该读点读到标签后是否生成上报记录。
        ///
        /// <para>
        /// false = 只轮询、只计数，不生成记录也不上报（典型场景：缓存位只做兜底感知，
        /// 由人工位负责过账）。默认 true，保持"映射了天线就上报"的既有行为。
        /// 注意：关掉上报的读点**不占用去重时间窗**，人工位读到时仍会正常上报。
        /// </para>
        /// </summary>
        public bool ReportEnabled { get; set; }

        public AntennaMapping()
        {
            Enabled = true;
            ReportEnabled = true;
            StationName = "";
            PointName = "";
        }

        public AntennaMapping(string readerId, int index, string stationId, bool enabled)
        {
            ReaderId = readerId;
            Index = index;
            StationId = stationId;
            Enabled = enabled;
            ReportEnabled = true;
            StationName = "";
            PointName = "";
        }

        /// <summary>界面显示用的读点名（未命名时回落到"天线N"）。</summary>
        public string PointText
        {
            get
            {
                return string.IsNullOrWhiteSpace(PointName)
                    ? LocCore.F("天线{0}", Index)
                    : PointName.Trim();
            }
        }

        /// <summary>是否已配置工位（未配置的天线在界面上必须标黄，否则现场漏配看不出来）。</summary>
        public bool IsMapped
        {
            get { return !string.IsNullOrWhiteSpace(StationId); }
        }
    }

    /// <summary>
    /// 读写器配置（一台读写器一条）。
    ///
    /// <para>
    /// 【设备数量红线】旧版把设备写死成 ini 里的六个段名，加一台就要改程序。
    /// 这里是列表元素，数量任意。
    /// </para>
    ///
    /// <para>
    /// 【协议参数是全局的】帧格式、命令模板、采集方式在 <c>reader</c> 段全局配置一份，
    /// 所有设备共用；每台设备只单独配置"怎么连"（连接方式、地址、串口）与天线映射。
    /// 同一条产线一般用同一型号读写器；多型号混接时按型号拆成多台配置相同协议即可。
    /// </para>
    /// </summary>
    public class ReaderConfig
    {
        /// <summary>内部唯一标识（如 <c>R1</c>），配置与日志都用它，改名不影响历史数据。</summary>
        public string Id { get; set; }

        /// <summary>显示名（如"设备一"）。</summary>
        public string Name { get; set; }

        /// <summary>位置说明（如"1~4 站"），显示在设备列表名称下方。</summary>
        public string Location { get; set; }

        /// <summary>连接方式，见 <see cref="Configuration.ReaderTransport"/>。</summary>
        public string Transport { get; set; }

        /// <summary>
        /// TCP 客户端模式：读写器的 IP；
        /// TCP 服务端模式：只接受这个来源 IP 的接入（空 = 不限制）；
        /// 串口模式：不用。
        /// </summary>
        public string Ip { get; set; }

        /// <summary>端口（TCP 客户端 = 读写器端口；TCP 服务端 = 本机监听端口）。</summary>
        public int Port { get; set; }

        /// <summary>串口名（如 <c>COM3</c>），仅串口模式。</summary>
        public string SerialPort { get; set; }

        /// <summary>波特率，仅串口模式。8 数据位、1 停止位、无校验固定。</summary>
        public int BaudRate { get; set; }

        /// <summary>
        /// 设备地址（0~254）；-1 = 用全局 <c>reader.address</c>。
        /// RS-485 总线上挂多台读写器时每台必须不同。
        /// </summary>
        public int Address { get; set; }

        /// <summary>是否启用。停用的设备不连接、不轮询。</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 物理天线口数（1~32）。4 口、8 口、16 口、32 口读写器都靠它适配，
        /// 不要再在代码里写死 8——换一台口数不同的设备就得改代码，那就不是通用产品。
        /// </summary>
        public int AntennaCount { get; set; }

        /// <summary>
        /// 天线启用掩码（按位对应物理口，第 <c>i</c> 位 = 第 <c>i</c> 口通电）。
        /// 与 <see cref="Antennas"/> 的 Enabled 是**两个层面**：
        /// 掩码是"物理口通电"，Enabled 是"参与业务"。两者都为真才轮询。
        /// </summary>
        public uint AntennaMask { get; set; }

        /// <summary>天线映射明细（按 <see cref="AntennaCount"/> 每口一条）。</summary>
        public List<AntennaMapping> Antennas { get; set; }

        public ReaderConfig()
        {
            Transport = Configuration.ReaderTransport.TcpClient.ToString();
            Port = 4001;
            SerialPort = "COM1";
            BaudRate = 115200;
            Address = -1;
            Enabled = true;
            AntennaCount = 8;
            AntennaMask = 0xFF;
            Antennas = new List<AntennaMapping>();
        }

        /// <summary>
        /// 生效的天线口数：夹紧到 1~32，配置缺失/写错时回落 8。
        /// 所有"遍历天线口"的代码一律用它，不要用常量。
        /// </summary>
        public int EffectiveAntennaCount
        {
            get
            {
                if (AntennaCount >= 1 && AntennaCount <= 32) return AntennaCount;

                // 旧配置可能没写这个字段（反序列化后为 0）：按已有映射条数推断，再回落 8
                int byList = Antennas == null ? 0 : Antennas.Count;
                if (byList >= 1 && byList <= 32) return byList;
                return 8;
            }
        }

        /// <summary>
        /// 按 <see cref="EffectiveAntennaCount"/> 补齐缺失的天线映射行。
        /// 配置里可能只存了部分口、或 index 不连续（旧配置迁移过来时会出现），
        /// 逐口补齐后界面才不会漏行。补齐的行默认"未映射、未启用"。
        /// </summary>
        public void EnsureAntennaChannels()
        {
            if (Antennas == null) Antennas = new List<AntennaMapping>();

            int count = EffectiveAntennaCount;
            for (int i = 0; i < count; i++)
            {
                if (FindAntenna(i) == null)
                    Antennas.Add(new AntennaMapping(Id, i, "", false));
            }
        }

        /// <summary>生效的连接方式（配置写错时回落 TCP 客户端）。</summary>
        public Configuration.ReaderTransport TransportValue
        {
            get { return Configuration.SettingEnums.Parse(Transport, Configuration.ReaderTransport.TcpClient); }
        }

        /// <summary>地址展示文本（列表页"地址"列，如 <c>192.168.0.171 : 4001</c> 或 <c>COM3 @ 115200</c>）。</summary>
        public string AddressText
        {
            get
            {
                switch (TransportValue)
                {
                    case Configuration.ReaderTransport.Serial:
                        return (string.IsNullOrWhiteSpace(SerialPort) ? "COM?" : SerialPort) + " @ " + Math.Max(300, BaudRate);

                    case Configuration.ReaderTransport.TcpServer:
                        return string.IsNullOrWhiteSpace(Ip) ? LocCore.F("监听 : {0}", Port) : LocCore.F("监听 : {0}（仅 {1}）", Port, Ip);

                    default:
                        return (Ip ?? "") + " : " + Port;
                }
            }
        }

        /// <summary>连接方式的中文名（界面显示用）。</summary>
        public string TransportText
        {
            get
            {
                switch (TransportValue)
                {
                    case Configuration.ReaderTransport.Serial: return LocCore.T("串口");
                    case Configuration.ReaderTransport.TcpServer: return LocCore.T("TCP 服务端");
                    default: return LocCore.T("TCP 客户端");
                }
            }
        }

        /// <summary>
        /// 判断某天线是否应当轮询：掩码位为 1 **且** 映射启用 **且** 已配置工位。
        /// 未配置工位时不轮询是有意的——读了也没有工位号，报不出去。
        /// </summary>
        public bool ShouldPollAntenna(int index)
        {
            if (index < 0 || index >= EffectiveAntennaCount) return false;
            if ((AntennaMask & (1u << index)) == 0) return false;

            if (Antennas == null) return false;
            for (int i = 0; i < Antennas.Count; i++)
            {
                AntennaMapping m = Antennas[i];
                if (m != null && m.Index == index)
                    return m.Enabled && m.IsMapped;
            }
            return false;
        }

        /// <summary>取某天线的映射（没有则返回 null）。</summary>
        public AntennaMapping FindAntenna(int index)
        {
            if (Antennas == null) return null;
            for (int i = 0; i < Antennas.Count; i++)
            {
                if (Antennas[i] != null && Antennas[i].Index == index)
                    return Antennas[i];
            }
            return null;
        }

        /// <summary>本台设备生效的设备地址（全局默认值由调用方传入）。</summary>
        public int EffectiveAddress(int globalAddress)
        {
            return Address >= 0 && Address <= 254 ? Address : globalAddress;
        }

        public override string ToString()
        {
            return (Name ?? Id) + " " + AddressText;
        }
    }
}
