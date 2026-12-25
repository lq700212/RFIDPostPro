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

            // 分类规则在 native（GuardOk 门禁）；这里只把集合展开成数组传参
            int[] ends = ToIntArray(tag.EndLengths);
            int[] errs = ToIntArray(tag.ErrorLengths);
            int kind;
            int rc = ProtocolNative.TagClassify(frame.Data, frame.Command, format.ReplyCommandXor,
                tag.LeadBytes, tag.TailBytes, tag.EpcLengthFromPc ? 1 : 0, tag.PcByte,
                tag.MinTagDataLength, tag.TagDataLengthEven ? 1 : 0,
                ends, errs, inventoryCommand, fastInventoryCommand, out kind);
            if (rc != ProtocolNative.Ok) return InventoryReplyKind.NotInventory;
            return (InventoryReplyKind)kind;
        }

        private static int[] ToIntArray(HashSet<int> set)
        {
            if (set == null || set.Count == 0) return null;
            int[] arr = new int[set.Count];
            set.CopyTo(arr);
            return arr;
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
            string epcHex;
            int antenna, rssi;
            int rc = ProtocolNative.TagParse(data,
                tag.LeadBytes, tag.TailBytes, tag.EpcLengthFromPc ? 1 : 0, tag.PcByte,
                tag.AntennaByte, tag.AntennaMask, tag.AntennaOffset,
                tag.RssiByte, tag.RssiHighBitSelectsAntennaGroup ? 1 : 0, tag.RssiBase,
                currentAntenna, out epcHex, out antenna, out rssi);
            if (rc == -1)
            {
                error = LocCore.F("数据区长度 {0} 算不出合法的 EPC 长度，请检查「前导 / 尾部字节数」", data.Length);
                return false;
            }
            if (rc != ProtocolNative.Ok)
            {
                error = LocCore.T("运行环境校验未通过");
                return false;
            }

            TagReply result = new TagReply();
            result.Frame = frame;
            result.Epc = epcHex ?? "";
            result.Antenna = antenna;
            result.RssiDbm = rssi;
            reply = result;
            return true;
        }
    }
}
