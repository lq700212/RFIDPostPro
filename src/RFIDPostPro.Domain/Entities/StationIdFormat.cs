using System;
using System.Globalization;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 读点级工位号（MES 上报口径的工位号）与站级工位号的换算。
    ///
    /// <para>
    /// 【新口径 2026-12-22 客户确认】41 是当前产线标识（后续换线可能是 42/43）：
    /// 工位号 = 产线标识 + 站号（如 4101~4124）。同一站接两个读点时，
    /// 第 1 个读点（进站读点）上报基础站号 <c>41XX</c>；
    /// 第 2 个读点（出站读点）上报 <c>41XX_1</c>。
    /// 只有一个启用读点的站（如 7 / 10 号站）没有进站/出站之分，直接 <c>41XX</c>。
    /// </para>
    ///
    /// <para>
    /// 【为什么需要本类】设备映射 / 上报用读点级工位号（可能带 <c>_1</c> 后缀），
    /// 但工位表、总览 24 工位轨道、站级统计/筛选仍以**站**为单位（基础站号）。
    /// 所有"按工位号找站 / 统计 / 判断离线 / 校验一站多点"都必须先归一为站级号，
    /// 否则出站读点 <c>4101_1</c> 会被当成另一个不存在的工位：总览漏计、站永远空闲、
    /// 映射页保存时还会凭空补出 24 个重复站。
    /// </para>
    ///
    /// <para>
    /// 【规则不写死 41】只剥离末尾的 <c>_数字</c> 出站后缀，前缀原样保留，
    /// 所以 4201_1 / 4301_1 或换线后的其它 4 位格式都走同一段逻辑；
    /// 换线只改映射/批量建线的起始工位号，不改代码。
    /// </para>
    /// </summary>
    public static class StationIdFormat
    {
        /// <summary>
        /// 取站级基础工位号：去掉末尾的 <c>_数字</c> 出站后缀（<c>4101_1</c> → <c>4101</c>）。
        /// 没有后缀（<c>4101</c> / <c>4107</c>）或最后一段不是数字时原样返回（去首尾空白）。
        /// </summary>
        public static string BaseOf(string stationId)
        {
            string s = (stationId ?? "").Trim();
            int us = s.LastIndexOf('_');
            if (us <= 0 || us == s.Length - 1) return s;

            for (int i = us + 1; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return s;
            }

            return s.Substring(0, us);
        }

        /// <summary>
        /// 按站内读点顺序拼读点级工位号：第 1 个读点（<paramref name="pointIndex"/> = 0）
        /// 用基础站号，第 2 个读点起依次加 <c>_1</c>、<c>_2</c>…（与客户逐口表口径一致）。
        /// </summary>
        public static string ForReadPoint(string baseStationId, int pointIndex)
        {
            string b = (baseStationId ?? "").Trim();
            if (pointIndex <= 0) return b;
            return b + "_" + pointIndex.ToString(CultureInfo.InvariantCulture);
        }
    }
}
