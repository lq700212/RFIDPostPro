using System;
using System.Collections.Generic;
using System.Text;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器协议帧（TCP 4001）——结构 <c>A0 | LEN | ADDR | CMD | DATA... | CHECK</c>。
    ///
    /// <para>
    /// 【证据等级】帧结构是 A 级（二进制直接确认）：从旧版 1,053 条"返回数据"原始字节里
    /// 切出 1,255 个自洽帧，**全部满足 <c>LEN = 总长 − 1</c>**（Docs/01 §3.6、Docs/04 §2.1）。
    /// 校验算法是 C 级（未确认）：穷举 10 种常见算法在 1,255 帧上最高命中 7.6%，
    /// 等于随机（Docs/04 §2.3）——所以校验走插件接口，不写死算法。
    /// </para>
    ///
    /// <para>
    /// 【为什么 LEN 语义要单独强调】<br/>
    /// <c>LEN = 总长 − 1</c> 而不是"数据长度"也不是"总长"，这是现场最容易写错的一处。
    /// 写错的表现是：帧能切出来但每次都差一个字节，校验永远不过，看起来像"校验算法不对"，
    /// 实际是分帧错位。分帧计算统一走 <see cref="TotalLength"/>，禁止各处自己加 1。
    /// </para>
    /// </summary>
    public class ReaderFrame
    {
        /// <summary>帧头固定值。</summary>
        public const byte Header = 0xA0;

        /// <summary>最小合法帧长（A0 + LEN + ADDR + CMD + CHECK = 5 字节）。</summary>
        public const int MinFrameLength = 5;

        /// <summary>最大允许帧长（防御：对端异常时不要无限攒缓冲）。</summary>
        public const int MaxFrameLength = 4096;

        /// <summary>LEN 字段原始值（= 总长 − 1）。</summary>
        public byte Length { get; set; }

        /// <summary>设备地址（实测恒为 0x01，单机场景）。</summary>
        public byte Address { get; set; }

        /// <summary>命令字（0x74 心跳 / 0x8B 选天线读标签 / 0xA0 等）。</summary>
        public byte Command { get; set; }

        /// <summary>数据区（不含帧头/长度/地址/命令/校验）。</summary>
        public byte[] Data { get; set; }

        /// <summary>校验字节（算法待厂家确认，见 IReaderChecksum）。</summary>
        public byte Check { get; set; }

        /// <summary>整帧原始字节（含校验），诊断页十六进制展示与重发都直接用它。</summary>
        public byte[] Raw { get; set; }

        public ReaderFrame()
        {
            Data = new byte[0];
            Raw = new byte[0];
        }

        /// <summary>按 LEN 字段算整帧应有长度（<c>LEN + 1</c>）。</summary>
        public static int TotalLength(byte len)
        {
            return len + 1;
        }

        /// <summary>
        /// 解析一整帧（调用方保证长度已由分帧器校验过）。
        /// 解析失败返回 null——上层只记诊断日志，不抛异常（通讯热路径不抛）。
        /// </summary>
        public static ReaderFrame Parse(byte[] frame)
        {
            if (frame == null || frame.Length < MinFrameLength) return null;
            if (frame[0] != Header) return null;

            byte len = frame[1];
            int total = TotalLength(len);
            if (total != frame.Length) return null;
            if (total < MinFrameLength || total > MaxFrameLength) return null;

            int dataLen = total - MinFrameLength;   // 去掉 A0/LEN/ADDR/CMD/CHECK 五个字节
            byte[] data = new byte[Math.Max(0, dataLen)];
            if (dataLen > 0)
                Array.Copy(frame, 4, data, 0, dataLen);

            ReaderFrame f = new ReaderFrame();
            f.Length = len;
            f.Address = frame[2];
            f.Command = frame[3];
            f.Data = data;
            f.Check = frame[total - 1];
            f.Raw = frame;
            return f;
        }

        /// <summary>十六进制展示（诊断页用，空格分隔大写，如 <c>A0 04 01 74 10</c>）。</summary>
        public static string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            StringBuilder sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("X2"));
            }
            return sb.ToString();
        }

        /// <summary>本帧的十六进制文本。</summary>
        public string ToHexText()
        {
            return ToHex(Raw);
        }

        /// <summary>
        /// 组一帧（用于发命令）。校验字节由调用方传入的算法计算。
        /// </summary>
        /// <param name="address">设备地址</param>
        /// <param name="command">命令字</param>
        /// <param name="data">数据区（可为 null）</param>
        /// <param name="checksum">校验算法（null = 校验位填 0）</param>
        public static byte[] Build(byte address, byte command, byte[] data, IReaderChecksum checksum)
        {
            byte[] d = data ?? new byte[0];
            int total = MinFrameLength + d.Length;      // A0+LEN+ADDR+CMD+DATA+CHECK
            byte[] frame = new byte[total];
            frame[0] = Header;
            frame[1] = (byte)(total - 1);               // LEN = 总长 - 1（红线）
            frame[2] = address;
            frame[3] = command;
            if (d.Length > 0)
                Array.Copy(d, 0, frame, 4, d.Length);

            // 校验：算法对"不含校验位的前 total-1 字节"计算
            byte chk = 0;
            if (checksum != null)
            {
                byte[] body = new byte[total - 1];
                Array.Copy(frame, 0, body, 0, total - 1);
                chk = checksum.Compute(body);
            }
            frame[total - 1] = chk;
            return frame;
        }
    }
}
