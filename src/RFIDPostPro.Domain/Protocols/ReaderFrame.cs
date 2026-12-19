using System;
using System.Text;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器协议帧——结构 <c>Head | Len | [Address] | Cmd | Data... | Check</c>。
    ///
    /// <para>
    /// 【帧布局由配置决定】帧头、LEN 口径、有无地址、校验算法全部来自
    /// <see cref="FrameFormatSettings"/>，本类只负责"按格式拆"与"按格式拼"。
    /// 默认格式是 QBG985N 手册 V4.2.0 的口径（整帧 = LEN + 2，校验为累加和取反加一）。
    /// </para>
    ///
    /// <para>
    /// 【解析不等于校验】<see cref="Parse"/> 只按格式拆字段，不验校验位；
    /// 校验由通讯层调 <see cref="VerifyChecksum"/>，这样"结构对但校验错"的帧
    /// 也能带着原始字节进诊断页，现场看一眼就知道是分帧错了还是算法错了。
    /// </para>
    /// </summary>
    public class ReaderFrame
    {
        /// <summary>允许的最大帧长（防御：对端异常时不要无限攒缓冲）。</summary>
        public const int MaxFrameLength = 4096;

        /// <summary>LEN 字段原始值。</summary>
        public byte Length { get; set; }

        /// <summary>设备地址（帧里没有地址字节时为 0）。</summary>
        public byte Address { get; set; }

        /// <summary>命令字。</summary>
        public byte Command { get; set; }

        /// <summary>数据区（不含帧头/长度/地址/命令/校验）。</summary>
        public byte[] Data { get; set; }

        /// <summary>校验位原始字节（1 或 2 字节）。</summary>
        public byte[] Checksum { get; set; }

        /// <summary>整帧原始字节（含校验），诊断页展示用。</summary>
        public byte[] Raw { get; set; }

        /// <summary>到达时刻（开机毫秒数），用来区分"本次命令的应答"与"上一条的迟到应答"。</summary>
        public long ReceivedTick { get; set; }

        /// <summary>到达时刻（墙钟，日志显示用）。</summary>
        public DateTime ReceivedAt { get; set; }

        public ReaderFrame()
        {
            Data = new byte[0];
            Checksum = new byte[] { 0 };
            Raw = new byte[0];
        }

        /// <summary>校验位首字节。</summary>
        public byte Check
        {
            get { return Checksum != null && Checksum.Length > 0 ? Checksum[0] : (byte)0; }
        }

        /// <summary>
        /// 应答数据区首字节（状态码）；没有数据区时为 -1。
        /// QBG985N 用它表示命令结果：0x10 成功，其余是错误码（手册第 40 页）。
        /// </summary>
        public int StatusCode
        {
            get { return Data != null && Data.Length > 0 ? Data[0] : -1; }
        }

        /// <summary>按 LEN 字段算整帧应有长度。</summary>
        public static int TotalLength(byte len, FrameFormatSettings format)
        {
            return len + format.LengthOffset;
        }

        /// <summary>
        /// 按格式拆一整帧（调用方保证长度已由分帧器校验过）。
        /// 帧头不符或长度对不上时返回 null，不抛异常（通讯热路径不抛）。
        /// </summary>
        public static ReaderFrame Parse(byte[] frame, FrameFormatSettings format)
        {
            if (frame == null || format == null) return null;
            if (frame.Length < format.MinFrameLength) return null;

            // 有帧头的协议：帧头必须是"请求帧头或任一应答帧头"之一
            if (format.HasHeader && !format.HeaderSet.Contains(frame[0])) return null;

            int total = TotalLength(frame[format.LengthIndex], format);
            if (total != frame.Length) return null;

            int dataLen = total - format.PrefixLength - format.ChecksumSize;
            if (dataLen < 0) return null;

            ReaderFrame f = new ReaderFrame();
            f.Length = frame[format.LengthIndex];
            f.Address = format.AddressIndex >= 0 ? frame[format.AddressIndex] : (byte)0;
            f.Command = frame[format.CommandIndex];

            f.Data = new byte[dataLen];
            if (dataLen > 0) Array.Copy(frame, format.PrefixLength, f.Data, 0, dataLen);

            f.Checksum = new byte[format.ChecksumSize];
            Array.Copy(frame, total - format.ChecksumSize, f.Checksum, 0, format.ChecksumSize);

            f.Raw = frame;
            return f;
        }

        /// <summary>
        /// 组一帧命令（自动算 LEN 与校验位）。
        /// </summary>
        /// <param name="address">设备地址（帧格式没有地址字节时忽略）</param>
        /// <param name="command">命令字</param>
        /// <param name="data">数据区（可为 null）</param>
        /// <param name="format">帧格式</param>
        /// <param name="checksum">校验算法（null = 不校验，校验位填 0）</param>
        public static byte[] Build(byte address, byte command, byte[] data,
            FrameFormatSettings format, IFrameChecksum checksum)
        {
            if (format == null) throw new ArgumentNullException(nameof(format));

            byte[] d = data ?? new byte[0];
            IFrameChecksum algo = ResolveChecksum(format, checksum);
            int total = format.PrefixLength + d.Length + algo.Size;

            byte[] frame = new byte[total];
            WriteHeaderAndLength(frame, total, format);
            if (format.AddressIndex >= 0) frame[format.AddressIndex] = address;
            frame[format.CommandIndex] = command;
            if (d.Length > 0) Array.Copy(d, 0, frame, format.PrefixLength, d.Length);

            WriteChecksum(frame, format, algo);
            return frame;
        }

        /// <summary>
        /// 给"还没带校验位的整帧"补上校验位并返回完整帧。
        /// <paramref name="prefix"/> 里必须已放好命令码、地址与数据区（按帧格式的位置）；
        /// 帧头与 LEN 不用写，这里按实际字节数自动填。
        /// </summary>
        public static byte[] Complete(byte[] prefix, FrameFormatSettings format, IFrameChecksum checksum)
        {
            if (prefix == null) throw new ArgumentNullException(nameof(prefix));
            if (format == null) throw new ArgumentNullException(nameof(format));

            IFrameChecksum algo = ResolveChecksum(format, checksum);
            if (prefix.Length < format.PrefixLength)
                throw new ArgumentException(LocCore.T("命令模板太短：至少要有 LEN 与命令码"));

            int total = prefix.Length + algo.Size;
            if (total - format.LengthOffset < 0 || total - format.LengthOffset > 255)
                throw new ArgumentException(LocCore.T("命令模板太长：按 LEN 口径算出的长度超出 0~255"));

            byte[] frame = new byte[total];
            Array.Copy(prefix, frame, prefix.Length);
            WriteHeaderAndLength(frame, total, format);

            WriteChecksum(frame, format, algo);
            return frame;
        }

        /// <summary>按帧格式写入帧头与 LEN。</summary>
        private static void WriteHeaderAndLength(byte[] frame, int total, FrameFormatSettings format)
        {
            frame[format.LengthIndex] = (byte)(total - format.LengthOffset);
            if (format.HasHeader) frame[0] = (byte)format.Header;
        }

        /// <summary>把校验位写进 <paramref name="frame"/> 末尾（数组必须已含校验位的位置）。</summary>
        private static void WriteChecksum(byte[] frame, FrameFormatSettings format, IFrameChecksum algo)
        {
            int bodyLength = frame.Length - algo.Size - format.ChecksumStart;
            byte[] check = algo.Compute(frame, format.ChecksumStart, bodyLength);
            Array.Copy(check, 0, frame, frame.Length - algo.Size, algo.Size);
        }

        /// <summary>
        /// 确定实际使用的算法：没传就用格式自带的；传了但校验字节数与格式不符的，
        /// 以格式为准（避免"格式说两字节、算法只算一字节"把帧拼错）。
        /// </summary>
        private static IFrameChecksum ResolveChecksum(FrameFormatSettings format, IFrameChecksum checksum)
        {
            return checksum != null && checksum.Size == format.ChecksumSize
                ? checksum
                : format.CreateChecksum();
        }

        /// <summary>校验本帧（按格式与算法）。不校验的算法恒为 true。</summary>
        public bool VerifyChecksum(FrameFormatSettings format, IFrameChecksum checksum)
        {
            if (Raw == null || format == null) return false;

            IFrameChecksum algo = ResolveChecksum(format, checksum);
            int bodyLength = Raw.Length - algo.Size - format.ChecksumStart;
            if (bodyLength < 0) return false;

            return algo.Verify(Raw, format.ChecksumStart, bodyLength, Raw, Raw.Length - algo.Size);
        }

        /// <summary>
        /// 是否"命令成功"的应答：数据区首字节等于成功状态码
        /// （<see cref="FrameFormatSettings.SuccessCode"/> 为 -1 时不检查，恒成功）。
        /// </summary>
        public bool IsSuccess(FrameFormatSettings format)
        {
            if (format == null || format.SuccessCode < 0) return true;
            return StatusCode == format.SuccessCode;
        }

        /// <summary>本帧是否是对 <paramref name="requestCommand"/> 这条命令的应答。</summary>
        public bool IsReplyTo(byte requestCommand, FrameFormatSettings format)
        {
            return format != null && Command == format.ExpectedReplyCommand(requestCommand);
        }

        /// <summary>十六进制展示（空格分隔大写，如 <c>A0 04 01 74 10 D7</c>）。</summary>
        public static string ToHex(byte[] bytes)
        {
            return HexTemplate.ToHex(bytes);
        }

        /// <summary>本帧的十六进制文本。</summary>
        public string ToHexText()
        {
            return HexTemplate.ToHex(Raw);
        }

        public override string ToString()
        {
            return ToHexText();
        }
    }
}
