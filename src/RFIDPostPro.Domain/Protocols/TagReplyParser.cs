using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>盘存应答里的一张标签。</summary>
    public sealed class TagReply
    {
        /// <summary>EPC，紧凑大写十六进制（如 <c>E20034120133FE000A2C7BD2</c>）。</summary>
        public string Epc { get; set; }

        /// <summary>天线口（0 基，与天线映射的下标一致）。</summary>
        public int Antenna { get; set; }

        /// <summary>信号强度 dBm；<see cref="RssiUnknown"/> 表示应答里没有 RSSI。</summary>
        public int RssiDbm { get; set; }

        /// <summary>来源帧（诊断用）。</summary>
        public ReaderFrame Frame { get; set; }

        /// <summary>"没有 RSSI"的取值（比任何真实 dBm 都小）。</summary>
        public const int RssiUnknown = int.MinValue;

        /// <summary>本软件认识的天线口上限（映射表按 0~7 建）。</summary>
        public const int MaxAntennaIndex = 7;

        public TagReply()
        {
            RssiDbm = RssiUnknown;
        }

        public override string ToString()
        {
            if (RssiDbm == RssiUnknown) return LocCore.F("天线{0} EPC={1}", Antenna, Epc ?? "");
            return LocCore.F("天线{0} EPC={1} {2}dBm", Antenna, Epc ?? "", RssiDbm);
        }
    }

    /// <summary>一帧盘存应答属于哪一类。</summary>
    public enum InventoryReplyKind
    {
        /// <summary>不是盘存应答（命令字对不上）。</summary>
        NotInventory = 0,

        /// <summary>一张标签。</summary>
        Tag = 1,

        /// <summary>盘存结束帧（本轮命令完成）。</summary>
        End = 2,

        /// <summary>错误码帧 / 未接天线帧（数据区首字节是错误码）。</summary>
        Error = 3,

        /// <summary>是盘存命令的应答但长度不在任何已知规则里。</summary>
        Unknown = 4
    }

    /// <summary>
    /// 盘存应答的分类与标签解析（规则来自 <see cref="TagReplyFormat"/>）。
    ///
    /// <para>
    /// 【为什么要先分类再解析】QBG985N 的盘存命令会连发三种应答：标签帧（多条）、
    /// 结束帧（一条）、错误帧（偶发），三者的命令字相同，只能靠数据区长度区分
    /// （手册第 26、27、29、53 页）。不先分类就会把结束帧当标签解析出一串垃圾 EPC。
    /// </para>
    /// </summary>
    public static class TagReplyParser
    {
        /// <summary>
        /// 判断一帧是不是盘存应答、属于哪一类。
        /// </summary>
        /// <param name="frame">已按格式拆好的帧</param>
        /// <param name="format">帧格式（应答命令字的换算）</param>
        /// <param name="tag">应答解析规则</param>
        /// <param name="inventoryCommand">逐口盘存的命令码（-1 = 未配置）</param>
        /// <param name="fastInventoryCommand">快速轮询的命令码（-1 = 未配置）</param>
        public static InventoryReplyKind Classify(ReaderFrame frame, FrameFormatSettings format,
            TagReplyFormat tag, int inventoryCommand, int fastInventoryCommand)
        {
            if (frame == null || tag == null || format == null) return InventoryReplyKind.NotInventory;

            // 两条命令共用同一套应答格式；哪个配置了就认哪个（被动接收模式下两个都要认）
            bool isInventory =
                (inventoryCommand >= 0 && frame.IsReplyTo((byte)inventoryCommand, format))
                || (fastInventoryCommand >= 0 && frame.IsReplyTo((byte)fastInventoryCommand, format));
            if (!isInventory) return InventoryReplyKind.NotInventory;

            int len = frame.Data == null ? 0 : frame.Data.Length;

            // 标签帧：够长、长度奇偶符合、且能算出合法的 EPC 长度
            if (IsTagLength(len, tag) && TryGetEpcLength(frame.Data, tag, out _) >= 2)
                return InventoryReplyKind.Tag;

            if (tag.EndLengths.Contains(len)) return InventoryReplyKind.End;
            if (tag.ErrorLengths.Contains(len)) return InventoryReplyKind.Error;

            return InventoryReplyKind.Unknown;
        }

        /// <summary>
        /// 把一帧标签应答解析成 <see cref="TagReply"/>。
        /// </summary>
        /// <param name="frame">标签应答帧</param>
        /// <param name="tag">应答解析规则</param>
        /// <param name="currentAntenna">
        /// 当前正在轮询的天线口；应答里没有天线号（<see cref="TagReplyFormat.AntennaByte"/> 为 -1）
        /// 或取出的值超出 0~7 时用它。
        /// </param>
        /// <param name="reply">解析结果</param>
        /// <param name="error">失败原因（成功时为 null）</param>
        public static bool TryParseTag(ReaderFrame frame, TagReplyFormat tag, int currentAntenna,
            out TagReply reply, out string error)
        {
            reply = null;
            error = null;

            if (frame == null || tag == null)
            {
                error = LocCore.T("帧或解析规则为空");
                return false;
            }

            byte[] data = frame.Data ?? new byte[0];
            int epcOffset;
            int epcLength = TryGetEpcLength(data, tag, out epcOffset);
            if (epcLength < 2)
            {
                error = LocCore.F("数据区长度 {0} 算不出合法的 EPC 长度，请检查「前导 / 尾部字节数」", data.Length);
                return false;
            }

            TagReply result = new TagReply();
            result.Frame = frame;
            result.Epc = HexTemplate.ToCompactHex(data, epcOffset, epcLength);

            // —— 天线号 ——
            int rssiRaw = RssiUnknownByte;
            int rssiIndex = ResolveRssiIndex(data.Length, tag);
            if (rssiIndex >= 0 && rssiIndex < data.Length) rssiRaw = data[rssiIndex];

            int antenna = currentAntenna;
            if (tag.AntennaByte >= 0 && tag.AntennaByte < data.Length)
            {
                antenna = (data[tag.AntennaByte] & tag.AntennaMask) + tag.AntennaOffset;
                if (tag.RssiHighBitSelectsAntennaGroup && (rssiRaw & 0x80) != 0)
                    antenna += 4;
            }

            // 应答里的天线号不可信时（超出本软件支持的范围）回落到当前轮询的天线
            if (antenna < 0 || antenna > TagReply.MaxAntennaIndex) antenna = currentAntenna;
            result.Antenna = antenna;

            // —— RSSI ——
            if (rssiRaw != RssiUnknownByte)
                result.RssiDbm = (rssiRaw & 0x7F) - tag.RssiBase;     // 最高位只用于选天线组，不计入信号值

            reply = result;
            return true;
        }

        /// <summary>"没有 RSSI 字节"的内部标记。</summary>
        private const int RssiUnknownByte = -1;

        /// <summary>长度是否满足"标签帧"的条件。</summary>
        private static bool IsTagLength(int length, TagReplyFormat tag)
        {
            return length >= tag.MinTagDataLength && (!tag.TagDataLengthEven || (length & 1) == 0);
        }

        /// <summary>
        /// 计算 EPC 在数据区里的起始下标与字节数；算不出（越界或不足 2 字节）时返回 -1。
        /// </summary>
        private static int TryGetEpcLength(byte[] data, TagReplyFormat tag, out int offset)
        {
            offset = tag.LeadBytes;

            int length;
            if (tag.EpcLengthFromPc)
            {
                if (tag.PcByte < 0 || tag.PcByte + 1 >= data.Length) return -1;

                // PC 高 5 位是 EPC 长度（单位：字 = 2 字节）：N = (PC >> 11) * 2
                int pc = (data[tag.PcByte] << 8) | data[tag.PcByte + 1];
                length = ((pc >> 11) & 0x1F) * 2;
            }
            else
            {
                length = data.Length - tag.LeadBytes - tag.TailBytes;
            }

            if (length < 2 || offset < 0 || offset + length > data.Length) return -1;
            return length;
        }

        /// <summary>把 RSSI 位置配置换算成数据区下标（-1 = 没有）。</summary>
        private static int ResolveRssiIndex(int dataLength, TagReplyFormat tag)
        {
            if (tag.RssiByte == -2) return -1;                          // 无 RSSI
            if (tag.RssiByte == -1) return dataLength - 1;              // 末字节
            return tag.RssiByte;
        }
    }
}
