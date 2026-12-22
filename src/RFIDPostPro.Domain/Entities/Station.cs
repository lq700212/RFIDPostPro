namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 工位（Station）——产线上的固定检测点。
    ///
    /// <para>
    /// 【工位号必须显式映射的红线】旧版实测：2022 年旧线是 <c>4071</c>~<c>4094</c>（24 个），
    /// 2024~2026 曾用 <c>0003</c>~<c>0007</c> + <c>0009</c>~<c>0012</c>（跳过 0001/0002/0008）；
    /// 2026-12-09 客户逐口确认表定为 <c>0001</c>~<c>0024</c>（24 个工位）；
    /// **2026-12-22 客户确认加产线前缀 41：站级基础号 <c>4101</c>~<c>4124</c>**
    /// （41 为当前线标识，后续换线可能 42/43；同站两个读点时首读点 41XX 进站、
    /// 次读点 41XX_1 出站；7/10 号站单读点直接 4107/4110）。
    /// 工位号随现场变化，**绝不能**按 <c>1~N</c> 循环生成——那样会凭空多出或漏掉工位，
    /// 现场的载体在这些"幽灵工位"上永远读不到，界面看起来像"设备坏了"。
    /// 新版一律用显式映射表，工位号是用户填的字符串（Docs/07 §4.3）。
    /// </para>
    ///
    /// <para>
    /// 【4 位补零红线】工位号在报文里固定 4 位（出站 41XX_1）：<c>4101</c> ≠ <c>1</c>。
    /// 同载体号一样，这里只存字符串，不存 int。
    /// 注意本表只存站级基础号（总览 24 工位轨道）；读点级出站号（<c>4101_1</c>）
    /// 存在 <see cref="AntennaMapping.StationId"/>，统计/查找前用
    /// <see cref="StationIdFormat.BaseOf"/> 归一。
    /// </para>
    /// </summary>
    public class Station
    {
        /// <summary>站级基础工位编号（如 <c>"4101"</c>）。业务唯一键，不含出站 _n 后缀。</summary>
        public string StationId { get; set; }

        /// <summary>工位显示名（如"装配"），可为空——空时界面只显示编号。</summary>
        public string DisplayName { get; set; }

        /// <summary>是否启用。停用的工位不参与产线轨道展示，但历史记录照常可查。</summary>
        public bool Enabled { get; set; }

        /// <summary>在产线轨道上的排序序号（按真实工艺流程排，不是按工位号大小）。</summary>
        public int SortOrder { get; set; }

        public Station()
        {
            Enabled = true;
        }

        public Station(string stationId, string displayName, int sortOrder)
        {
            StationId = stationId;
            DisplayName = displayName;
            SortOrder = sortOrder;
            Enabled = true;
        }

        /// <summary>界面上"编号 + 名称"的组合文本（如 <c>4101 1号站</c>）。</summary>
        public string DisplayText
        {
            get
            {
                return string.IsNullOrWhiteSpace(DisplayName)
                    ? StationId
                    : StationId + " " + DisplayName;
            }
        }

        public override string ToString()
        {
            return DisplayText;
        }
    }
}
