using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 盘存标签应答的解析规则（<c>reader.tagReply</c>）。
    ///
    /// <para>
    /// 【应答长什么样】标签应答的数据区按下面的布局理解，各家的差异靠数字表达：
    /// <code>
    /// [前导 LeadBytes 字节] [EPC 若干字节] [尾部 TailBytes 字节]
    /// </code>
    /// 天线号、RSSI 分别指定"取数据区的第几个字节"，取不到时天线号回落为
    /// "当前正在轮询的那一口"。
    /// </para>
    ///
    /// <para>
    /// 【默认值 = QBG985N 手册 V4.2.0】数据区 = <c>FreqAnt | PC(2) | EPC(N) | RSSI</c>
    /// （第 26、29、52 页）：<br/>
    /// · EPC 长度由 PC 的高 5 位决定：N = (PC &gt;&gt; 11) × 2 字节；<br/>
    /// · 天线号 = FreqAnt 低 2 位，RSSI 最高位为 1 时再加 4（八通道 0~7）；<br/>
    /// · RSSI(dBm) = (RSSI &amp; 0x7F) − 129（第 43 页）；<br/>
    /// · 数据区长度 7 的是"盘存结束帧"、1 的是"错误码帧"，都不是标签。
    /// </para>
    ///
    /// <para>
    /// 【现场怎么定这几个数】调试助手的报文流里能看到一帧原始应答，
    /// 通用配置页有"应答试算"：贴进去一帧，改这几个数字直到 EPC / 天线 / 信号
    /// 三项都对。定下来保存即可，不用改代码。
    /// </para>
    /// </summary>
    public sealed class TagReplyFormat
    {
        public TagReplyFormat()
        {
            LeadBytes = 3;
            TailBytes = 1;
            EpcLengthFromPc = true;
            PcByte = 1;
            AntennaByte = 0;
            AntennaMask = 0x03;
            AntennaOffset = 0;
            RssiByte = -1;
            RssiHighBitSelectsAntennaGroup = true;
            RssiBase = 129;
            MinTagDataLength = 6;
            TagDataLengthEven = true;
            EndFrameDataLengths = "7";
            ErrorFrameDataLengths = "1,2";
        }

        /// <summary>EPC 之前的数据区字节数（QBG985N：FreqAnt + PC 两字节 = 3）。</summary>
        public int LeadBytes { get; set; }

        /// <summary>EPC 之后的数据区字节数（QBG985N：RSSI = 1）。EPC 长度取自 PC 时忽略。</summary>
        public int TailBytes { get; set; }

        /// <summary>EPC 长度是否由 PC 字段推算（true）还是由"数据区长 − 前导 − 尾部"推算（false）。</summary>
        public bool EpcLengthFromPc { get; set; }

        /// <summary>PC 第一字节在数据区里的下标（<see cref="EpcLengthFromPc"/> 为 true 时用）。</summary>
        public int PcByte { get; set; }

        /// <summary>
        /// 天线号在数据区里的下标；-1 = 应答里没有天线号，用当前正在轮询的那一口
        /// （逐口轮询模式、单口读写器都适用）。
        /// </summary>
        public int AntennaByte { get; set; }

        /// <summary>天线号位掩码（QBG985N 四通道取低 2 位 = 0x03；八通道只取低 2 位、高位另算）。</summary>
        public int AntennaMask { get; set; }

        /// <summary>天线号偏移量。应答里给 1 基天线号（1~8）而本软件用 0 基时填 -1。</summary>
        public int AntennaOffset { get; set; }

        /// <summary>
        /// RSSI 字节在数据区里的下标：-1 = 数据区最后一个字节，-2 = 没有 RSSI。
        /// </summary>
        public int RssiByte { get; set; }

        /// <summary>八通道读写器：RSSI 最高位为 1 表示天线 4~7（天线号再加 4）。</summary>
        public bool RssiHighBitSelectsAntennaGroup { get; set; }

        /// <summary>RSSI 换算基准：dBm = (RSSI &amp; 0x7F) − 该值（QBG985N 为 129）。</summary>
        public int RssiBase { get; set; }

        /// <summary>短于这么多字节的数据区不可能是标签应答。</summary>
        public int MinTagDataLength { get; set; }

        /// <summary>标签应答的数据区长度必须是偶数（用来把长度 7 的结束帧区分开）。</summary>
        public bool TagDataLengthEven { get; set; }

        private string _endFrameDataLengths = "7";
        private string _errorFrameDataLengths = "1,2";
        private HashSet<int> _endLengths;
        private HashSet<int> _errorLengths;

        /// <summary>这些数据区长度代表"盘存结束帧"（逗号分隔）。</summary>
        public string EndFrameDataLengths
        {
            get { return _endFrameDataLengths; }
            set { _endFrameDataLengths = value; _endLengths = null; }
        }

        /// <summary>这些数据区长度代表"错误码帧 / 未接天线帧"（逗号分隔）。</summary>
        public string ErrorFrameDataLengths
        {
            get { return _errorFrameDataLengths; }
            set { _errorFrameDataLengths = value; _errorLengths = null; }
        }

        /// <summary>结束帧数据区长度集合（按需解析并缓存；每帧都要查，不能每次重新分配）。</summary>
        public HashSet<int> EndLengths
        {
            get { return _endLengths ?? (_endLengths = ToSet(_endFrameDataLengths)); }
        }

        /// <summary>错误帧数据区长度集合。</summary>
        public HashSet<int> ErrorLengths
        {
            get { return _errorLengths ?? (_errorLengths = ToSet(_errorFrameDataLengths)); }
        }

        /// <summary>
        /// 自检：参数互相矛盾时返回原因。
        /// </summary>
        public string Validate()
        {
            if (LeadBytes < 0 || LeadBytes > 32) return LocCore.T("EPC 前导字节数必须是 0~32");
            if (TailBytes < 0 || TailBytes > 32) return LocCore.T("EPC 尾部字节数必须是 0~32");
            if (AntennaByte < -1 || AntennaByte > 63) return LocCore.T("天线号位置必须是 -1（用当前天线）或 0~63");
            if (AntennaMask < 0 || AntennaMask > 255) return LocCore.T("天线号掩码必须是 0~255");
            if (RssiByte < -2 || RssiByte > 63) return LocCore.T("RSSI 位置必须是 -2（无）/-1（末字节）/0~63");
            if (MinTagDataLength < 2) return LocCore.T("标签应答最短长度至少为 2");
            if (EpcLengthFromPc && (PcByte < 0 || PcByte + 1 >= Math.Max(MinTagDataLength, LeadBytes)))
                return LocCore.T("PC 位置越界：PC 占两个字节，必须落在前导区内");

            HashSet<int> end = EndLengths;
            HashSet<int> err = ErrorLengths;
            foreach (int n in end)
            {
                if (err.Contains(n)) return LocCore.F("结束帧长度 {0} 与错误帧长度重复", n);
            }
            return null;
        }

        public void CopyFrom(TagReplyFormat source)
        {
            if (source == null) return;
            LeadBytes = source.LeadBytes;
            TailBytes = source.TailBytes;
            EpcLengthFromPc = source.EpcLengthFromPc;
            PcByte = source.PcByte;
            AntennaByte = source.AntennaByte;
            AntennaMask = source.AntennaMask;
            AntennaOffset = source.AntennaOffset;
            RssiByte = source.RssiByte;
            RssiHighBitSelectsAntennaGroup = source.RssiHighBitSelectsAntennaGroup;
            RssiBase = source.RssiBase;
            MinTagDataLength = source.MinTagDataLength;
            TagDataLengthEven = source.TagDataLengthEven;
            EndFrameDataLengths = source.EndFrameDataLengths;
            ErrorFrameDataLengths = source.ErrorFrameDataLengths;
        }

        private static HashSet<int> ToSet(string text)
        {
            HashSet<int> set = new HashSet<int>();
            string[] parts = SettingEnums.ParseList(text);
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (int.TryParse(parts[i], out n) && n >= 0) set.Add(n);
            }
            return set;
        }
    }
}
