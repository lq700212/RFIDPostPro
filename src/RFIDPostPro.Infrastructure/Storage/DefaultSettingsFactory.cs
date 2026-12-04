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
    /// 【默认值来源】全部对齐 Docs/05 §2 的配置表，以及 Docs/05 §3 的旧版迁移映射。
    /// 设备与工位的默认值取<b>旧版现场实测数据</b>（Docs/04 §1、§3.3）：
    /// 6 台设备 + 9 个工位（<c>0003</c>~<c>0007</c>、<c>0009</c>~<c>0012</c>，跳过 1/2/8）。
    /// </para>
    ///
    /// <para>
    /// 【为什么默认值要用真实 IP】<br/>
    /// 现场第一次打开就能连上，工程师改起来是"微调"而不是"从零填"。
    /// 但要注意：这些 IP 是<b>旧线</b>的（Docs/04 §1 实测），新机台肯定不同，
    /// 所以界面上必须显示"默认值，请按现场修改"的提示，不能让工程师误以为已配好。
    /// </para>
    /// </summary>
    public static class DefaultSettingsFactory
    {
        /// <summary>
        /// 设备默认 IP。
        /// <para>
        /// 【口径】设备一为现场实际在用的读写器（<c>192.168.0.178</c>），
        /// 其余沿用旧线实测值作为占位，现场必须按实际接线改。
        /// </para>
        /// </summary>
        private static readonly string[] DefaultIps =
        {
            "192.168.0.178",
            "10.63.11.250",
            "10.63.11.249",
            "10.63.11.253",
            "192.168.0.174",
            "192.168.0.173"
        };

        private static readonly string[] DefaultNames =
        {
            "设备一", "设备二", "设备三", "设备四", "设备五", "设备六"
        };

        private static readonly string[] DefaultLocations =
        {
            "装配段", "预装段", "焊接段", "检测段", "老化段 · 跨网段", "包装段 · 跨网段"
        };

        /// <summary>新线实测的 9 个工位（Docs/05 §1.2，跳过 0001/0002/0008）。</summary>
        private static readonly string[] DefaultStationIds =
        {
            "0003", "0004", "0005", "0006", "0007", "0009", "0010", "0011", "0012"
        };

        private static readonly string[] DefaultStationNames =
        {
            "装配", "预装", "焊接", "检测", "清洗", "老化", "复检", "包装", "下线"
        };

        /// <summary>生成一份完整的默认配置。</summary>
        public static AppSettings Create()
        {
            AppSettings s = new AppSettings();

            // —— 工位：显式列表，绝不按 1~N 推算（Docs/07 §4.3） ——
            for (int i = 0; i < DefaultStationIds.Length; i++)
            {
                Station st = new Station(DefaultStationIds[i], DefaultStationNames[i], i);
                s.Stations.Add(st);
            }

            // —— 设备：6 台，每台 8 天线 ——
            for (int i = 0; i < DefaultIps.Length; i++)
            {
                ReaderConfig r = new ReaderConfig();
                r.Id = "R" + (i + 1);
                r.Name = DefaultNames[i];
                r.Location = DefaultLocations[i];
                r.Ip = DefaultIps[i];
                r.Port = 4001;
                r.Enabled = true;
                r.AntennaMask = 255;    // 旧版「通道启用 = 255」= 8 个全开

                // 天线映射：默认把 8 个口依次映射到 9 个工位（循环取），
                // 这只是一个能跑起来的占位——现场必须按真实接线改（Docs/05 §3 迁移工具第 4 步）。
                for (int a = 0; a < 8; a++)
                {
                    string stationId = DefaultStationIds[(i * 8 + a) % DefaultStationIds.Length];
                    AntennaMapping m = new AntennaMapping(r.Id, a, stationId, true);
                    r.Antennas.Add(m);
                }

                s.Reader.Devices.Add(r);
            }

            // —— MES 服务器：旧线实测地址 ——
            s.Mes.Ip = "10.63.100.54";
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
            r.AntennaMask = 255;

            for (int a = 0; a < 8; a++)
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
