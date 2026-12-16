using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// 默认配置工厂（首次启动 / 配置损坏重置时用）。
    ///
    /// <para>
    /// 【默认值来源】对齐客户 2026-12-09 填写的《天线逐口确认表》
    ///（<c>Docs/天线逐口确认表-20261209已确认.xlsx</c>）：6 台 QBG985N-8P，IP 按
    /// <c>192.168.0.171</c>~<c>176</c> 顺序编号；每台 8 个天线口，**相邻两口组成一个工位**
    ///（缓存位 + 人工/设备位），共 24 个工位（工位号 <c>0001</c>~<c>0024</c>）。
    /// </para>
    ///
    /// <para>
    /// 【工位名称怎么来的】确认表把每个读点的位置写成「1_1号站 / 1_2号站」，
    /// 其中前半截是站号、后半截是读点序号。工位本身按工位号共享（一站多点），
    /// 名称取「1号站」~「24号站」；读点性质（缓存 / 人工 / 螺丝机 / 口子胶 /
    /// 重合机进料 / 重合机出料 / 空）进 <see cref="AntennaMapping.PointName"/>，
    /// 不参与 MES 报文。
    /// </para>
    ///
    /// <para>
    /// 【为什么默认值要用真实 IP】现场第一次打开就能连上，工程师改起来是"微调"
    /// 而不是"从零填"。换线/换机台后仍需按现场实际修改。
    /// </para>
    ///
    /// <para>
    /// 【出厂即可采集】早期版本默认"未映射、不启用"，要求现场逐口配；逐口表确认后，
    /// 默认值直接按表配好，开箱轮询的就是真实接线。MES 上报闸门仍默认关闭
    ///（见 <see cref="MesSettings.ReportEnabled"/>），不会误发。
    /// </para>
    /// </summary>
    public static class DefaultSettingsFactory
    {
        /// <summary>
        /// 设备默认 IP。
        /// <para>
        /// 【口径】现场 6 台 QBG985N-8P 按设备编号顺序使用 <c>192.168.0.171</c>~<c>176</c>，
        /// 端口统一 4001；换线后按现场实际修改。
        /// </para>
        /// </summary>
        private static readonly string[] DefaultIps =
        {
            "192.168.0.171",
            "192.168.0.172",
            "192.168.0.173",
            "192.168.0.174",
            "192.168.0.175",
            "192.168.0.176"
        };

        private static readonly string[] DefaultNames =
        {
            "设备一", "设备二", "设备三", "设备四", "设备五", "设备六"
        };

        /// <summary>
        /// 设备位置说明。
        /// <para>
        /// 确认表没有"位置"列，这里按每台设备实际负责的工位段推导，
        /// 便于现场在设备列表里一眼对上（设备一接 1~4 号站，以此类推）。
        /// 换线后按现场实际修改。
        /// </para>
        /// </summary>
        private static readonly string[] DefaultLocations =
        {
            "1~4 号站",
            "5~8 号站",
            "9~12 号站",
            "13~16 号站",
            "17~20 号站",
            "21~24 号站"
        };

        /// <summary>
        /// 现场工位：24 个，工位号 <c>0001</c>~<c>0024</c>。
        /// <para>
        /// 【来源】《天线逐口确认表》按「每台设备 8 口 = 4 个工位」展开：
        /// 设备一 1~4 号站、设备二 5~8 号站……设备六 21~24 号站。
        /// 旧口径（2026-12-08 沟通的 1~9 号站）已被逐口表推翻，不要再改回去。
        /// </para>
        /// </summary>
        private static readonly string[] DefaultStationIds =
        {
            "0001", "0002", "0003", "0004", "0005", "0006",
            "0007", "0008", "0009", "0010", "0011", "0012",
            "0013", "0014", "0015", "0016", "0017", "0018",
            "0019", "0020", "0021", "0022", "0023", "0024"
        };

        private static readonly string[] DefaultStationNames =
        {
            "1号站", "2号站", "3号站", "4号站", "5号站", "6号站",
            "7号站", "8号站", "9号站", "10号站", "11号站", "12号站",
            "13号站", "14号站", "15号站", "16号站", "17号站", "18号站",
            "19号站", "20号站", "21号站", "22号站", "23号站", "24号站"
        };

        /// <summary>
        /// 一个天线口的默认配置（《天线逐口确认表》的一行）。
        /// </summary>
        private sealed class AntennaSeed
        {
            public readonly string StationId;
            public readonly string StationName;
            public readonly string PointName;
            public readonly bool ReportEnabled;
            public readonly bool Enabled;

            public AntennaSeed(string stationId, string stationName, string pointName, bool reportEnabled, bool enabled)
            {
                StationId = stationId;
                StationName = stationName;
                PointName = pointName;
                ReportEnabled = reportEnabled;
                Enabled = enabled;
            }
        }

        /// <summary>
        /// 48 个天线口的逐口默认值，按设备顺序（设备一~六）、每台天线口 0~7 排列。
        /// <para>
        /// 【必须逐口照抄确认表，不要按规则推算】"工位名称"列是逐口的
        /// （<c>1_1号站</c> / <c>1_2号站</c> …），读点性质、上报开关、启用开关也不规律
        /// （例如 7_2、10_2 是空口不启用；23 号站两个读点都是缓存且都不上报）。
        /// 按规则生成会把现场接线配错，也会让映射页与客户表格对不上。
        /// </para>
        /// <para>
        /// 【空口为什么保留工位号】确认表给空口也填了所属工位（0007 / 0010），
        /// 保留映射但 <c>Enabled = false</c>，界面能看出"这口属于哪站、只是没接线"，
        /// 不会误报成未配置。
        /// </para>
        /// </summary>
        private static readonly AntennaSeed[][] DeviceAntennas =
        {
            // —— 设备一 192.168.0.171：1~4 号站 ——
            new[]
            {
                new AntennaSeed("0001", "1_1号站", "缓存", false, true),
                new AntennaSeed("0001", "1_2号站", "人工", true, true),
                new AntennaSeed("0002", "2_1号站", "缓存", false, true),
                new AntennaSeed("0002", "2_2号站", "人工", true, true),
                new AntennaSeed("0003", "3_1号站", "缓存", false, true),
                new AntennaSeed("0003", "3_2号站", "人工", true, true),
                new AntennaSeed("0004", "4_1号站", "缓存", false, true),
                new AntennaSeed("0004", "4_2号站", "人工", true, true)
            },

            // —— 设备二 192.168.0.172：5~8 号站 ——
            new[]
            {
                new AntennaSeed("0005", "5_1号站", "缓存", false, true),
                new AntennaSeed("0005", "5_2号站", "人工", true, true),
                new AntennaSeed("0006", "6_1号站", "缓存", false, true),
                new AntennaSeed("0006", "6_2号站", "螺丝机", true, true),
                new AntennaSeed("0007", "7_1号站", "口子胶", true, true),
                new AntennaSeed("0007", "7_2号站", "空", false, false),
                new AntennaSeed("0008", "8_1号站", "缓存", false, true),
                new AntennaSeed("0008", "8_2号站", "人工", true, true)
            },

            // —— 设备三 192.168.0.173：9~12 号站 ——
            new[]
            {
                new AntennaSeed("0009", "9_1号站", "人工", true, true),
                new AntennaSeed("0009", "9_2号站", "缓存", false, true),
                new AntennaSeed("0010", "10_1号站", "重合机进料", true, true),
                new AntennaSeed("0010", "10_2号站", "空", false, false),
                new AntennaSeed("0011", "11_1号站", "缓存", false, true),
                new AntennaSeed("0011", "11_2号站", "重合机出料", true, true),
                new AntennaSeed("0012", "12_1号站", "缓存", false, true),
                new AntennaSeed("0012", "12_2号站", "人工", true, true)
            },

            // —— 设备四 192.168.0.174：13~16 号站 ——
            new[]
            {
                new AntennaSeed("0013", "13_1号站", "缓存", false, true),
                new AntennaSeed("0013", "13_2号站", "人工", true, true),
                new AntennaSeed("0014", "14_1号站", "缓存", false, true),
                new AntennaSeed("0014", "14_2号站", "螺丝机", true, true),
                new AntennaSeed("0015", "15_1号站", "缓存", false, true),
                new AntennaSeed("0015", "15_2号站", "人工", true, true),
                new AntennaSeed("0016", "16_1号站", "缓存", false, true),
                new AntennaSeed("0016", "16_2号站", "人工", true, true)
            },

            // —— 设备五 192.168.0.175：17~20 号站 ——
            new[]
            {
                new AntennaSeed("0017", "17_1号站", "缓存", false, true),
                new AntennaSeed("0017", "17_2号站", "人工", true, true),
                new AntennaSeed("0018", "18_1号站", "缓存", false, true),
                new AntennaSeed("0018", "18_2号站", "人工", true, true),
                new AntennaSeed("0019", "19_1号站", "缓存", false, true),
                new AntennaSeed("0019", "19_2号站", "人工", true, true),
                new AntennaSeed("0020", "20_1号站", "缓存", false, true),
                new AntennaSeed("0020", "20_2号站", "螺丝机", true, true)
            },

            // —— 设备六 192.168.0.176：21~24 号站 ——
            new[]
            {
                new AntennaSeed("0021", "21_1号站", "缓存", false, true),
                new AntennaSeed("0021", "21_2号站", "螺丝机", true, true),
                new AntennaSeed("0022", "22_1号站", "缓存", false, true),
                new AntennaSeed("0022", "22_2号站", "人工", true, true),
                new AntennaSeed("0023", "23_1号站", "缓存", false, true),
                new AntennaSeed("0023", "23_2号站", "缓存", false, true),
                new AntennaSeed("0024", "24_1号站", "缓存", false, true),
                new AntennaSeed("0024", "24_2号站", "人工", true, true)
            }
        };

        /// <summary>生成一份完整的默认配置。</summary>
        public static AppSettings Create()
        {
            AppSettings s = new AppSettings();

            // —— 工位：显式列表，绝不按 1~N 推算 ——
            for (int i = 0; i < DefaultStationIds.Length; i++)
            {
                Station st = new Station(DefaultStationIds[i], DefaultStationNames[i], i);
                s.Stations.Add(st);
            }

            // —— 设备与逐口映射：6 台，每台 8 天线 ——
            for (int i = 0; i < DefaultIps.Length; i++)
            {
                ReaderConfig r = new ReaderConfig();
                r.Id = "R" + (i + 1);
                r.Name = DefaultNames[i];
                r.Location = DefaultLocations[i];
                r.Ip = DefaultIps[i];
                r.Port = 4001;
                r.Enabled = true;
                r.AntennaCount = 8;
                r.AntennaMask = 0xFF;

                AntennaSeed[] seeds = DeviceAntennas[i];
                for (int a = 0; a < seeds.Length; a++)
                {
                    AntennaSeed seed = seeds[a];
                    AntennaMapping m = new AntennaMapping(r.Id, a, seed.StationId, seed.Enabled);
                    m.StationName = seed.StationName;
                    m.PointName = seed.PointName;
                    m.ReportEnabled = seed.ReportEnabled;
                    r.Antennas.Add(m);
                }

                s.Reader.Devices.Add(r);
            }

            // —— MES 服务器：现场确认地址（上报闸门默认关闭，见 MesSettings）——
            s.Mes.Ip = "10.254.0.12";
            s.Mes.Port = 6001;

            return s;
        }

        /// <summary>新建一台设备的默认值（界面"添加读写器"弹窗用）。</summary>
        /// <param name="existing">已有设备列表（用来算下一个 Id 与默认 IP）</param>
        public static ReaderConfig CreateNewReader(IList<ReaderConfig> existing)
        {
            int n = existing == null ? 1 : existing.Count + 1;

            ReaderConfig r = new ReaderConfig();
            r.Id = "R" + n;
            r.Name = "设备" + ChineseNumber(n);
            r.Location = "";
            r.Ip = "192.168.0." + (200 + n);    // 明显是占位，提醒工程师必须改
            r.Port = 4001;
            r.Enabled = true;
            r.AntennaCount = 8;
            r.AntennaMask = 0xFF;

            for (int a = 0; a < r.EffectiveAntennaCount; a++)
                r.Antennas.Add(new AntennaMapping(r.Id, a, "", false));   // 未映射：界面标黄

            return r;
        }

        /// <summary>把 1~99 转成中文数字（设备一、设备十二…），仅用于默认显示名。</summary>
        public static string ChineseNumber(int n)
        {
            if (n <= 0) return n.ToString();

            string[] digits = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九" };
            if (n < 10) return digits[n];
            if (n == 10) return "十";
            if (n < 20) return "十" + digits[n % 10];
            if (n < 100)
            {
                int tens = n / 10;
                int ones = n % 10;
                return digits[tens] + "十" + (ones == 0 ? "" : digits[ones]);
            }
            return n.ToString();
        }
    }
}
