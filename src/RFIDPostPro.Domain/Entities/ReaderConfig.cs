using System.Collections.Generic;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 天线 → 工位 的映射（Docs/05_数据字典与配置规范.md §1.4）。
    ///
    /// <para>
    /// 【为什么映射要显式配置而不是算法推算】<br/>
    /// 现场实测发现：一台读写器的 8 个天线并不总是对应连续工位，
    /// 而且同一工位可能被多个天线覆盖（相邻工位互相读到，用于冗余）。
    /// 所以是「N 对 N」关系，必须用表（Docs/07 §4.3）。
    /// </para>
    /// </summary>
    public class AntennaMapping
    {
        /// <summary>所属读写器 Id（如 <c>R1</c>）。</summary>
        public string ReaderId { get; set; }

        /// <summary>天线物理口（0~7）。</summary>
        public int Index { get; set; }

        /// <summary>对应工位编号（4 位）。空 = 未映射（界面上标黄提醒）。</summary>
        public string StationId { get; set; }

        /// <summary>是否启用该天线。停用后该口不轮询。</summary>
        public bool Enabled { get; set; }

        public AntennaMapping()
        {
            Enabled = true;
        }

        public AntennaMapping(string readerId, int index, string stationId, bool enabled)
        {
            ReaderId = readerId;
            Index = index;
            StationId = stationId;
            Enabled = enabled;
        }

        /// <summary>是否已配置工位（未配置的天线在界面上必须标黄，否则现场漏配看不出来）。</summary>
        public bool IsMapped
        {
            get { return !string.IsNullOrWhiteSpace(StationId); }
        }
    }

    /// <summary>
    /// 读写器配置（Docs/05 §1.3）。
    ///
    /// <para>
    /// 【设备数量红线】旧版把设备写死成 ini 里的 <c>[设备一信息]</c>~<c>[设备六信息]</c>
    /// 六个段名，加一台就要改程序（Docs/01 §5 缺陷 #6）。
    /// 新版这里是**列表元素**，数量任意（Docs/02 FR-01.1）。
    /// </para>
    ///
    /// <para>
    /// 【跨网段红线】旧版设备五、六在 <c>192.168.0.x</c>，设备一~四在 <c>10.63.11.x</c>；
    /// 现场现已统一到 <c>192.168.0.171</c>~<c>176</c>，但代码仍不能假定同一子网，
    /// 每台设备独立 IP，路由由操作系统负责（Docs/04 §1）。
    /// </para>
    /// </summary>
    public class ReaderConfig
    {
        /// <summary>内部唯一标识（如 <c>R1</c>），配置与日志都用它，改名不影响历史数据。</summary>
        public string Id { get; set; }

        /// <summary>显示名（如"设备一"）。</summary>
        public string Name { get; set; }

        /// <summary>位置说明（如"装配段"），显示在设备列表名称下方。</summary>
        public string Location { get; set; }

        /// <summary>IP 地址（IPv4）。</summary>
        public string Ip { get; set; }

        /// <summary>端口（默认 4001）。</summary>
        public int Port { get; set; }

        /// <summary>是否启用。停用的设备不连接、不轮询。</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// 天线启用掩码（8 位，<c>255</c> = 8 个全开）。
        /// 与 <see cref="Antennas"/> 的 Enabled 是**两个层面**：
        /// 掩码是"物理口通电"，Enabled 是"参与业务"。两者都为真才轮询。
        /// 旧版只有掩码（<c>通道启用 = 255</c>），新版拆开是为了能单独停用某口做维护。
        /// </summary>
        public byte AntennaMask { get; set; }

        /// <summary>天线映射明细（每台默认 8 个口）。</summary>
        public List<AntennaMapping> Antennas { get; set; }

        public ReaderConfig()
        {
            Port = 4001;
            Enabled = true;
            AntennaMask = 255;
            Antennas = new List<AntennaMapping>();
        }

        /// <summary>地址展示文本（列表页"地址"列，如 <c>192.168.0.171 : 4001</c>）。</summary>
        public string AddressText
        {
            get { return Ip + " : " + Port; }
        }

        /// <summary>
        /// 判断某天线是否应当轮询：掩码位为 1 **且** 映射启用 **且** 已配置工位。
        /// 未配置工位时不轮询是有意的——读了也没有工位号，报不出去。
        /// </summary>
        public bool ShouldPollAntenna(int index)
        {
            if (index < 0 || index > 7) return false;
            if ((AntennaMask & (1 << index)) == 0) return false;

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

        public override string ToString()
        {
            return (Name ?? Id) + " " + AddressText;
        }
    }
}
