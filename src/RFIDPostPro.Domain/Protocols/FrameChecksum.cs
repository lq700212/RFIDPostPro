using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 帧校验算法：对"参与校验的字节"算出校验位（1 或 2 字节）。
    /// </summary>
    /// <remarks>
    /// 【范围与位置由谁定】本接口只负责"给一段字节、算出校验位"。
    /// 从帧的哪个下标开始算、校验位放在哪里，由
    /// <see cref="Configuration.FrameFormatSettings"/> 统一决定——这样算法与帧结构互不耦合，
    /// 同一个 Sum8 可以用在"含帧头"或"不含帧头"两种口径上。
    /// 【算法实现位置】v0.0.76 起计算在 KxSecurityNative.dll（协议核心下沉 + GuardOk 门禁），
    /// 托管类只保留算法名/字节数并转发；不要在托管里补一份算法实现。
    /// </remarks>
    public interface IFrameChecksum
    {
        /// <summary>算法名（与配置里的取值一致）。</summary>
        string Name { get; }

        /// <summary>校验字节数（1 或 2）。</summary>
        int Size { get; }

        /// <summary>是否不做实际校验（<see cref="Verify"/> 恒为 true，<see cref="Compute"/> 返回全 0）。</summary>
        bool IsNone { get; }

        /// <summary>对参与校验的字节计算校验位。</summary>
        byte[] Compute(byte[] body, int offset, int count);

        /// <summary>比较计算结果与帧里实际带的校验位。</summary>
        bool Verify(byte[] body, int offset, int count, byte[] actual, int actualOffset);
    }

    /// <summary>算法实现的公共基类：单字节校验算法转发 native（失败抛异常，不静默返回错值）。</summary>
    public abstract class SingleByteChecksum : IFrameChecksum
    {
        public abstract string Name { get; }
        public int Size { get { return 1; } }
        public bool IsNone { get { return false; } }

        /// <summary>native 算法号（与 ChecksumAlgorithm 枚举一致）。</summary>
        internal abstract int AlgoId { get; }

        public byte ComputeByte(byte[] body, int offset, int count)
        {
            byte[] outTwo = new byte[2];
            int sz = ProtocolNative.Checksum(AlgoId, body, offset, count, outTwo);
            if (sz != 1) throw new InvalidOperationException(LocCore.T("运行环境校验未通过"));
            return outTwo[0];
        }

        public byte[] Compute(byte[] body, int offset, int count)
        {
            return new[] { ComputeByte(body, offset, count) };
        }

        public bool Verify(byte[] body, int offset, int count, byte[] actual, int actualOffset)
        {
            return actual != null && actualOffset >= 0 && actualOffset < actual.Length
                && ComputeByte(body, offset, count) == actual[actualOffset];
        }
    }

    /// <summary>累加和取反加一：<c>(~sum + 1) &amp; 0xFF</c>。QBG985N / R2000 系口径（手册第 44 页）。</summary>
    public sealed class ChecksumNegSum8 : SingleByteChecksum
    {
        public override string Name { get { return "NegSum8"; } }
        internal override int AlgoId { get { return 0; } }
    }

    /// <summary>累加和取低 8 位。</summary>
    public sealed class ChecksumSum8 : SingleByteChecksum
    {
        public override string Name { get { return "Sum8"; } }
        internal override int AlgoId { get { return 1; } }
    }

    /// <summary>全部字节异或。</summary>
    public sealed class ChecksumXor8 : SingleByteChecksum
    {
        public override string Name { get { return "Xor8"; } }
        internal override int AlgoId { get { return 2; } }
    }

    /// <summary>
    /// CRC16/Modbus（多项式 0xA001、初值 0xFFFF），两字节，低字节在前。
    /// 不少国产读写器用这个口径。
    /// </summary>
    public sealed class ChecksumCrc16Modbus : IFrameChecksum
    {
        public string Name { get { return "Crc16Modbus"; } }
        public int Size { get { return 2; } }
        public bool IsNone { get { return false; } }
        internal int AlgoId { get { return 4; } }

        public byte[] Compute(byte[] body, int offset, int count)
        {
            byte[] outTwo = new byte[2];
            int sz = ProtocolNative.Checksum(AlgoId, body, offset, count, outTwo);
            if (sz != 2) throw new InvalidOperationException(LocCore.T("运行环境校验未通过"));
            return new[] { outTwo[0], outTwo[1] };
        }

        public bool Verify(byte[] body, int offset, int count, byte[] actual, int actualOffset)
        {
            if (actual == null || actualOffset < 0 || actualOffset + 1 >= actual.Length) return false;
            byte[] expected = Compute(body, offset, count);
            return expected[0] == actual[actualOffset] && expected[1] == actual[actualOffset + 1];
        }
    }

    /// <summary>
    /// CRC16/MCRF4XX：多项式 0x8408（反射形式）、初值 0xFFFF，两字节，低字节在前。
    /// 与 Gen2 空中接口的 CRC 同款，不少国产读写器用它做帧校验。
    /// </summary>
    public sealed class ChecksumCrc16Mcrf4xx : IFrameChecksum
    {
        public string Name { get { return "Crc16Mcrf4xx"; } }
        public int Size { get { return 2; } }
        public bool IsNone { get { return false; } }
        internal int AlgoId { get { return 5; } }

        public byte[] Compute(byte[] body, int offset, int count)
        {
            byte[] outTwo = new byte[2];
            int sz = ProtocolNative.Checksum(AlgoId, body, offset, count, outTwo);
            if (sz != 2) throw new InvalidOperationException(LocCore.T("运行环境校验未通过"));
            return new[] { outTwo[0], outTwo[1] };
        }

        public bool Verify(byte[] body, int offset, int count, byte[] actual, int actualOffset)
        {
            if (actual == null || actualOffset < 0 || actualOffset + 1 >= actual.Length) return false;
            byte[] expected = Compute(body, offset, count);
            return expected[0] == actual[actualOffset] && expected[1] == actual[actualOffset + 1];
        }
    }

    /// <summary>不校验：校验位填 0、收帧即认。只在设备算法实在对不上时临时使用。</summary>
    public sealed class ChecksumNone : IFrameChecksum
    {
        public string Name { get { return "None"; } }
        public int Size { get { return 1; } }
        public bool IsNone { get { return true; } }

        public byte[] Compute(byte[] body, int offset, int count)
        {
            return new byte[] { 0 };
        }

        public bool Verify(byte[] body, int offset, int count, byte[] actual, int actualOffset)
        {
            return true;
        }
    }

    /// <summary>按配置取算法实例。</summary>
    public static class FrameChecksum
    {
        /// <summary>按枚举创建算法实例（每次新建一个轻量对象，由调用方长期持有）。</summary>
        public static IFrameChecksum Create(ChecksumAlgorithm algorithm)
        {
            switch (algorithm)
            {
                case ChecksumAlgorithm.Sum8: return new ChecksumSum8();
                case ChecksumAlgorithm.Xor8: return new ChecksumXor8();
                case ChecksumAlgorithm.Crc16Modbus: return new ChecksumCrc16Modbus();
                case ChecksumAlgorithm.Crc16Mcrf4xx: return new ChecksumCrc16Mcrf4xx();
                case ChecksumAlgorithm.None: return new ChecksumNone();
                default: return new ChecksumNegSum8();
            }
        }

        /// <summary>把校验对象映射成 native 算法号（非内置实现抛异常，不静默当成 NegSum8）。</summary>
        internal static int AlgorithmId(IFrameChecksum checksum)
        {
            if (checksum == null) throw new ArgumentNullException(nameof(checksum));
            SingleByteChecksum single = checksum as SingleByteChecksum;
            if (single != null) return single.AlgoId;
            ChecksumCrc16Modbus modbus = checksum as ChecksumCrc16Modbus;
            if (modbus != null) return modbus.AlgoId;
            ChecksumCrc16Mcrf4xx mcrf = checksum as ChecksumCrc16Mcrf4xx;
            if (mcrf != null) return mcrf.AlgoId;
            ChecksumNone none = checksum as ChecksumNone;
            if (none != null) return 3;
            throw new InvalidOperationException(LocCore.T("运行环境校验未通过"));
        }

        /// <summary>算法的中文名（界面下拉显示用）。</summary>
        public static string Caption(ChecksumAlgorithm algorithm)
        {
            switch (algorithm)
            {
                case ChecksumAlgorithm.NegSum8: return LocCore.T("累加和取反加一（QBG985N / R2000 系）");
                case ChecksumAlgorithm.Sum8: return LocCore.T("累加和低 8 位");
                case ChecksumAlgorithm.Xor8: return LocCore.T("异或");
                case ChecksumAlgorithm.Crc16Modbus: return LocCore.T("CRC16/Modbus（两字节）");
                case ChecksumAlgorithm.Crc16Mcrf4xx: return LocCore.T("CRC16/MCRF4XX（两字节）");
                default: return LocCore.T("不校验");
            }
        }
    }
}
