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
    /// 【默认值来源】对齐客户《天线逐口确认表》及 2026-12-22 新口径：
    /// 6 台 QBG985N-8P，IP 按 <c>192.168.0.171</c>~<c>176</c> 顺序编号；每台 8 个天线口，
    /// **相邻两口组成一个工位**，共 24 个工位（站级工位号 <c>4101</c>~<c>4124</c>，
    /// 41 为当前产线标识，后续换线可能为 42/43）。
    /// </para>
    ///
    /// <para>
    /// 【工位号怎么来的】动作 2026-12-22 客户确认：客户 MES 要的"芯片号"就是确认表的
    /// 工位号，整张表在原 4 位站号前加产线前缀 <c>41</c>（<c>0001</c> → <c>4101</c>）。
    /// 同一个站有两个读点时：第 1 个读点（进站）=<c>41XX</c>，第 2 个读点（出站）=<c>41XX_1</c>；
    /// 只有一个启用读点的站（7 号站口子胶、10 号站重合机进料；另一行是"空/停用"）没有进站/出站，
    /// 整站直接用 <c>4107</c> / <c>4110</c>（见 <see cref="AntennaMapping.StationId"/>，用于 MES 上报）。
    /// </para>
    ///
    /// <para>
    /// 【站级表与读点级映射分开】工位表 <see cref="Station.StationId"/> 只存站级基础号
    /// <c>4101</c>~<c>4124</c>，用于总览 24 工位轨道/统计；带 <c>_1</c> 的出站读点号只放在
    /// 对应天线映射的 <see cref="AntennaMapping.StationId"/>，由
    /// <see cref="StationIdFormat.BaseOf"/> 归回站级，避免总览出现 48 行。
    /// 工位名称（<c>1_1号站</c> / <c>1_2号站</c>）仍逐口照抄确认表，不参与 MES 报文。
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
        /// 现场工位：24 个站级基础工位号 <c>4101</c>~<c>4124</c>（41 为当前产线标识）。
        /// <para>
        /// 【来源】《天线逐口确认表》按「每台设备 8 口 = 4 个工位」展开 + 2026-12-22
        /// 客户确认加产线前缀 <c>41</c>：设备一 1~4 号站、设备二 5~8 号站……设备六 21~24 号站。
        /// 换线（42/43）时改映射/批量建线起始工位号，不要把 <c>41</c> 写进判断逻辑。
        /// </para>
        /// </summary>
        private static readonly string[] DefaultStationIds =
        {
            "4101", "4102", "4103", "4104", "4105", "4106",
            "4107", "4108", "4109", "4110", "4111", "4112",
            "4113", "4114", "4115", "4116", "4117", "4118",
            "4119", "4120", "4121", "4122", "4123", "4124"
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
        /// 【必须逐口照抄确认表，不要按规则推算】站内第 1 个读点用基础站号（<c>4101</c>），
        /// 第 2 个读点用出站号（<c>4101_1</c>）；但 7_2、10_2 是"空"且停用，对应站只有
        /// 一个启用读点，没有进站/出站，两个读点行都写基础号 <c>4107</c> / <c>4110</c>（不带 _1）。
        /// 读点性质不规律（缓存/人工/螺丝机/重合机），但上报与启用开关口径统一：
        /// 所有启用读点都上报（含缓存位与 23 号站两个缓存读点）；
        /// 只有 7_2、10_2 两个空口 <c>Enabled = false, ReportEnabled = false</c>。
        /// 按规则生成会把现场接线配错，也会让映射页与客户表格对不上。
        /// </para>
        /// <para>
        /// 【读点名称 2026-12-22 客户确认口径】双读点站按进/出站命名：
        /// 第 1 个（进站）为 <c>进站（原读点类型）</c>、第 2 个（出站）为 <c>出站（原读点类型）</c>
        /// （如 <c>进站（缓存）</c> / <c>出站（人工）</c> / <c>出站（螺丝机）</c>）；
        /// 只有一个启用读点的 7/10 号站没有进站/出站，保留原工艺名（<c>口子胶</c> / <c>重合机进料</c>）；
        /// 空口行为 <c>空</c>。同一口径同步写在《天线逐口确认表》F 列。
        /// </para>
        /// <para>
        /// 【空口为什么保留工位号】确认表给空口也填了所属站号（4107 / 4110），
        /// 保留映射但 <c>Enabled = false</c>，界面能看出"这口属于哪站、只是没接线"，
        /// 不会误报成未配置。
        /// </para>
        /// </summary>
        private static readonly AntennaSeed[][] DeviceAntennas =
        {
            // —— 设备一 192.168.0.171：1~4 号站 ——
            new[]
            {
                new AntennaSeed("4101", "1_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4101_1", "1_2号站", "出站（人工）", true, true),
                new AntennaSeed("4102", "2_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4102_1", "2_2号站", "出站（人工）", true, true),
                new AntennaSeed("4103", "3_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4103_1", "3_2号站", "出站（人工）", true, true),
                new AntennaSeed("4104", "4_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4104_1", "4_2号站", "出站（人工）", true, true)
            },

            // —— 设备二 192.168.0.172：5~8 号站 ——
            new[]
            {
                new AntennaSeed("4105", "5_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4105_1", "5_2号站", "出站（人工）", true, true),
                new AntennaSeed("4106", "6_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4106_1", "6_2号站", "出站（螺丝机）", true, true),
                // 7 号站只有口子胶一个启用读点：没有进站/出站，整站 4107 不带 _1，读点名保留原工艺名
                new AntennaSeed("4107", "7_1号站", "口子胶", true, true),
                new AntennaSeed("4107", "7_2号站", "空", false, false),
                new AntennaSeed("4108", "8_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4108_1", "8_2号站", "出站（人工）", true, true)
            },

            // —— 设备三 192.168.0.173：9~12 号站 ——
            new[]
            {
                new AntennaSeed("4109", "9_1号站", "进站（人工）", true, true),
                new AntennaSeed("4109_1", "9_2号站", "出站（缓存）", true, true),
                // 10 号站只有重合机进料一个启用读点：整站 4110 不带 _1，读点名保留原工艺名
                new AntennaSeed("4110", "10_1号站", "重合机进料", true, true),
                new AntennaSeed("4110", "10_2号站", "空", false, false),
                new AntennaSeed("4111", "11_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4111_1", "11_2号站", "出站（重合机出料）", true, true),
                new AntennaSeed("4112", "12_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4112_1", "12_2号站", "出站（人工）", true, true)
            },

            // —— 设备四 192.168.0.174：13~16 号站 ——
            new[]
            {
                new AntennaSeed("4113", "13_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4113_1", "13_2号站", "出站（人工）", true, true),
                new AntennaSeed("4114", "14_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4114_1", "14_2号站", "出站（螺丝机）", true, true),
                new AntennaSeed("4115", "15_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4115_1", "15_2号站", "出站（人工）", true, true),
                new AntennaSeed("4116", "16_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4116_1", "16_2号站", "出站（人工）", true, true)
            },

            // —— 设备五 192.168.0.175：17~20 号站 ——
            new[]
            {
                new AntennaSeed("4117", "17_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4117_1", "17_2号站", "出站（人工）", true, true),
                new AntennaSeed("4118", "18_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4118_1", "18_2号站", "出站（人工）", true, true),
                new AntennaSeed("4119", "19_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4119_1", "19_2号站", "出站（人工）", true, true),
                new AntennaSeed("4120", "20_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4120_1", "20_2号站", "出站（螺丝机）", true, true)
            },

            // —— 设备六 192.168.0.176：21~24 号站 ——
            new[]
            {
                new AntennaSeed("4121", "21_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4121_1", "21_2号站", "出站（螺丝机）", true, true),
                new AntennaSeed("4122", "22_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4122_1", "22_2号站", "出站（人工）", true, true),
                new AntennaSeed("4123", "23_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4123_1", "23_2号站", "出站（缓存）", true, true),
                new AntennaSeed("4124", "24_1号站", "进站（缓存）", true, true),
                new AntennaSeed("4124_1", "24_2号站", "出站（人工）", true, true)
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
