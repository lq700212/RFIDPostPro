using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 读写器帧格式（<c>reader.frame</c>）。
    ///
    /// <para>
    /// 【帧布局】本软件按下面这一种布局理解读写器帧，各家的差异靠参数表达：
    /// <code>
    /// [Head] | Len | [Address] | Cmd | Data... | Check
    /// </code>
    /// 方括号里的部分可以没有，地址与命令的先后可以对调。国产 UHF 模块大多是这一族
    /// （QBG985N / R2000 兼容协议、各类 A0 系与 Len-CRC16 系），差异只在帧头值、
    /// 有没有帧头、LEN 的口径、校验算法、应答帧头、地址与命令的顺序。
    /// </para>
    ///
    /// <para>
    /// 【默认值 = QBG985N 手册 V4.2.0】帧头 A0；LEN 是"LEN 之后的字节数"，整帧 = LEN + 2；
    /// 校验 = 累加和取反加一，覆盖除校验位外的全部字节（含帧头）；应答帧头与命令字都与请求相同；
    /// 应答数据区首字节 0x10 表示成功。
    /// 示例：<c>A0 03 01 72 EA</c>（读固件）、<c>A0 04 01 74 00 E7</c>（设 1 号天线）。
    /// </para>
    ///
    /// <para>
    /// 【其它两类常见国产协议怎么配】
    /// <list type="bullet">
    /// <item><b>A0 系（如 DFRobot TEL0081 一类）</b>：请求帧头 A0、应答帧头 E4、主动上报帧头 E0；
    ///   LEN 是其后的字节数（整帧 = LEN + 1）；地址在命令字之后。
    ///   → HasHeader=true、ReplyHeaders="E4,E0"、LengthOffset=1、CommandBeforeAddress=true。</item>
    /// <item><b>Len-CRC16 系</b>：没有帧头，帧以 LEN 开头，CRC16/MCRF4XX（两字节、低字节在前）。
    ///   → HasHeader=false、Checksum=Crc16Mcrf4xx。</item>
    /// </list>
    /// 以上两类取自公开资料的结构描述，未在本软件上用真机验证过，现场以实测为准。
    /// </para>
    /// </summary>
    public sealed class FrameFormatSettings
    {
        private string _replyHeaders = "";
        private HashSet<byte> _headerSet;

        public FrameFormatSettings()
        {
            HasHeader = true;
            Header = 0xA0;
            LengthOffset = 2;
            HasAddress = true;
            CommandBeforeAddress = false;
            Checksum = ChecksumAlgorithm.NegSum8.ToString();
            ChecksumStart = 0;
            ReplyCommandXor = 0;
            SuccessCode = 0x10;
        }

        /// <summary>帧是否以一个帧头字节开始（false = 帧直接以 LEN 开头）。</summary>
        public bool HasHeader { get; set; }

        /// <summary>帧头（0~255），发送时用。帧没有帧头时忽略。</summary>
        public int Header { get; set; }

        /// <summary>
        /// LEN 口径：整帧长度 = LEN + 该值。
        /// <list type="bullet">
        /// <item><c>2</c> = LEN 是"LEN 之后的字节数"（QBG985N，默认）</item>
        /// <item><c>1</c> = LEN 是"帧头之后的字节数"</item>
        /// <item><c>0</c> = LEN 就是整帧长度</item>
        /// <item><c>3</c> = LEN 只含数据区与校验位（不含地址与命令）</item>
        /// </list>
        /// </summary>
        public int LengthOffset { get; set; }

        /// <summary>LEN 之后、命令字之前是否有 1 字节设备地址。</summary>
        public bool HasAddress { get; set; }

        /// <summary>true = 命令字在地址之前（Len Cmd Address）；false = 地址在命令字之前（Len Address Cmd）。</summary>
        public bool CommandBeforeAddress { get; set; }

        /// <summary>校验算法名，见 <see cref="ChecksumAlgorithm"/>。</summary>
        public string Checksum { get; set; }

        /// <summary>校验从第几个字节开始算：0 = 从帧头起（QBG985N）；1 = 从 LEN 起。</summary>
        public int ChecksumStart { get; set; }

        /// <summary>
        /// 应答帧头（十六进制，逗号分隔，如 <c>E4,E0</c>）。
        /// 留空 = 应答帧头与请求相同。有些读写器主动上传的帧用另一个帧头，填在这里才认得。
        /// </summary>
        public string ReplyHeaders
        {
            get { return _replyHeaders; }
            set { _replyHeaders = value ?? ""; _headerSet = null; }
        }

        /// <summary>
        /// 应答命令字 = 请求命令字 XOR 该值。
        /// QBG985N 的应答命令字与请求相同（0）；有些协议的应答会把最高位置 1（0x80）。
        /// </summary>
        public int ReplyCommandXor { get; set; }

        /// <summary>
        /// 应答数据区首字节等于该值表示命令成功（QBG985N 为 0x10）；
        /// -1 = 不检查状态码。
        /// </summary>
        public int SuccessCode { get; set; }

        /// <summary>生效的校验算法（配置写错时回落默认 NegSum8）。</summary>
        public ChecksumAlgorithm ChecksumAlgorithm
        {
            get { return SettingEnums.Parse(Checksum, Domain.Configuration.ChecksumAlgorithm.NegSum8); }
        }

        /// <summary>校验字节数（CRC 类两字节，其余一字节）。</summary>
        public int ChecksumSize
        {
            get { return ChecksumAlgorithm == Domain.Configuration.ChecksumAlgorithm.Crc16Modbus
                             || ChecksumAlgorithm == Domain.Configuration.ChecksumAlgorithm.Crc16Mcrf4xx
                             ? 2 : 1; }
        }

        /// <summary>帧头字节数（0 或 1）。</summary>
        public int HeaderSize
        {
            get { return HasHeader ? 1 : 0; }
        }

        /// <summary>LEN 字段在帧里的下标。</summary>
        public int LengthIndex
        {
            get { return HeaderSize; }
        }

        /// <summary>帧头 + LEN + 地址 + 命令 的字节数（即数据区的起始下标）。</summary>
        public int PrefixLength
        {
            get { return HeaderSize + 1 + (HasAddress ? 1 : 0) + 1; }
        }

        /// <summary>命令字在帧里的下标（紧挨着数据区之前）。</summary>
        public int CommandIndex
        {
            get { return PrefixLength - 1; }
        }

        /// <summary>地址在帧里的下标（没有地址字节时为 -1）。</summary>
        public int AddressIndex
        {
            get
            {
                if (!HasAddress) return -1;
                return CommandBeforeAddress ? CommandIndex - 1 : LengthIndex + 1;
            }
        }

        /// <summary>最短合法帧长（不含数据区）。</summary>
        public int MinFrameLength
        {
            get { return PrefixLength + ChecksumSize; }
        }

        /// <summary>收帧时认哪些帧头：请求帧头本身，加上 <see cref="ReplyHeaders"/> 里列出的。</summary>
        public HashSet<byte> HeaderSet
        {
            get
            {
                if (_headerSet != null) return _headerSet;

                HashSet<byte> set = new HashSet<byte>();
                if (HasHeader) set.Add((byte)Header);

                string[] parts = SettingEnums.ParseList(ReplyHeaders);
                byte[] parsed;
                for (int i = 0; i < parts.Length; i++)
                {
                    if (HexTemplate.TryParseBytes(parts[i], out parsed) && parsed.Length == 1)
                        set.Add(parsed[0]);
                }

                _headerSet = set;
                return set;
            }
        }

        /// <summary>按 LEN 字段算整帧应有长度。</summary>
        public int TotalLength(byte len)
        {
            return len + LengthOffset;
        }

        /// <summary>期望的应答命令字。</summary>
        public byte ExpectedReplyCommand(byte requestCommand)
        {
            return (byte)(requestCommand ^ ReplyCommandXor);
        }

        /// <summary>创建校验算法实例。</summary>
        public IFrameChecksum CreateChecksum()
        {
            return FrameChecksum.Create(ChecksumAlgorithm);
        }

        /// <summary>
        /// 自检：参数互相矛盾时返回原因（界面保存前调用）。
        /// </summary>
        public string Validate()
        {
            if (Header < 0 || Header > 255) return LocCore.T("帧头必须是 0~255");
            if (LengthOffset < 0 || LengthOffset > 8) return LocCore.T("LEN 口径偏移必须是 0~8");
            if (ChecksumStart < 0 || ChecksumStart > 2) return LocCore.T("校验起始位置必须是 0~2（0 帧头 / 1 LEN / 2 地址或命令）");
            if (ChecksumStart > HeaderSize + 1 && ChecksumStart != 0)
                return LocCore.T("没有帧头的协议，校验起始位置只能是 0 或 1");
            if (ReplyCommandXor < 0 || ReplyCommandXor > 255) return LocCore.T("应答命令异或值必须是 0~255");
            if (SuccessCode < -1 || SuccessCode > 255) return LocCore.T("成功状态码必须是 -1 或 0~255");

            // 最短帧必须能容纳帧头 + LEN + 地址 + 命令 + 校验，且 LEN 算出来在 0~255
            int minLenValue = MinFrameLength - LengthOffset;
            if (minLenValue < 0) return LocCore.T("按这个 LEN 口径，最短一帧的 LEN 会是负数，请检查口径偏移");

            string[] parts = SettingEnums.ParseList(ReplyHeaders);
            byte[] parsed;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!HexTemplate.TryParseBytes(parts[i], out parsed) || parsed.Length != 1)
                    return LocCore.F("应答帧头「{0}」不是一位字节的十六进制（如 E4）", parts[i]);
            }

            return null;
        }

        public FrameFormatSettings Clone()
        {
            return (FrameFormatSettings)MemberwiseClone();
        }

        /// <summary>从另一份配置复制全部字段。</summary>
        public void CopyFrom(FrameFormatSettings source)
        {
            if (source == null) return;

            HasHeader = source.HasHeader;
            Header = source.Header;
            LengthOffset = source.LengthOffset;
            HasAddress = source.HasAddress;
            CommandBeforeAddress = source.CommandBeforeAddress;
            Checksum = source.Checksum;
            ChecksumStart = source.ChecksumStart;
            ReplyHeaders = source.ReplyHeaders;
            ReplyCommandXor = source.ReplyCommandXor;
            SuccessCode = source.SuccessCode;
        }

        /// <summary>给人看的口径摘要（体检报告与诊断页用）。</summary>
        public override string ToString()
        {
            string head = HasHeader ? LocCore.F("帧头 {0}", Header.ToString("X2")) : LocCore.T("无帧头");
            return LocCore.F("{0} · LEN+{1} · {2} · 校验{3}字节", head, LengthOffset, ChecksumAlgorithm, ChecksumSize);
        }
    }
}
