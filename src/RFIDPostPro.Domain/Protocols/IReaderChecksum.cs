using System;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器帧校验算法插件接口（Docs/03 §3.5、Docs/04 §2.3）。
    ///
    /// <para>
    /// 【为什么做成插件】<br/>
    /// 逆向阶段在 1,255 个真实帧上穷举了 sum8 / ~sum8 / xor8 / xor全帧 /
    /// CRC16-Modbus(LE/BE) / CRC16-CCITT(LE/BE) / 任意起止区间 sum / xor 共 10 类算法，
    /// <b>全部未命中</b>（最高 7.6%，随机命中率约 0.4%）——说明是厂家自定义（可能含密钥或查表）。
    /// 拿不到协议文档就无法 100% 确认（Docs/04 §2.3、§6 待确认 #2）。
    /// </para>
    ///
    /// <para>
    /// 【拿到文档后怎么改】只写一个实现本接口的类，在配置里把 <c>reader.checksum</c>
    /// 改成它的 <see cref="Name"/>，通讯框架一行都不用动。
    /// 如果新算法需要密钥/查表，密钥从配置文件读，<b>不要硬编码进源码</b>。
    /// </para>
    ///
    /// <para>
    /// 【为什么用 byte[] 而不是 ReadOnlySpan】<br/>
    /// net472 的 BCL 没有 ReadOnlySpan，要用得额外引入 System.Memory 包。
    /// 校验调用频率是"每帧一次"，数组拷贝的开销可以忽略（帧最长 19 字节），
    /// 不值得为它引入一个额外依赖。
    /// </para>
    /// </summary>
    public interface IReaderChecksum
    {
        /// <summary>插件名（配置里用这个名字选择实现，如 <c>"Xor8"</c>）。</summary>
        string Name { get; }

        /// <summary>
        /// 计算校验字节。
        /// </summary>
        /// <param name="frameWithoutChecksum">不含校验位的整帧字节（A0 起到 DATA 末字节）</param>
        byte Compute(byte[] frameWithoutChecksum);

        /// <summary>
        /// 校验一整帧（含校验位）。
        /// 帧长不足或校验不符返回 false，不抛异常。
        /// </summary>
        /// <param name="fullFrame">完整帧（含末字节校验位）</param>
        bool Verify(byte[] fullFrame);
    }

    /// <summary>
    /// 校验插件基类：提供"对全帧除末字节算、与末字节比"的通用 Verify。
    /// </summary>
    public abstract class ReaderChecksumBase : IReaderChecksum
    {
        public abstract string Name { get; }

        public abstract byte Compute(byte[] frameWithoutChecksum);

        /// <summary>
        /// 校验一整帧（含校验位）：对前 N−1 字节算校验，与末字节比较。
        /// 帧长不足时返回 false，不抛异常。
        /// </summary>
        public virtual bool Verify(byte[] fullFrame)
        {
            if (fullFrame == null || fullFrame.Length < ReaderFrame.MinFrameLength) return false;

            int bodyLen = fullFrame.Length - 1;
            byte[] body = new byte[bodyLen];
            Array.Copy(fullFrame, 0, body, 0, bodyLen);
            return Compute(body) == fullFrame[fullFrame.Length - 1];
        }
    }

    /// <summary>
    /// XOR8 校验：全部字节异或。旧版最可能的候选之一（逆向时命中率 0.1%，
    /// 即基本可以确定不是它，但作为算法实现保留，等厂家文档确认后启用）。
    /// </summary>
    public sealed class ReaderChecksumXor8 : ReaderChecksumBase
    {
        public override string Name { get { return "Xor8"; } }

        public override byte Compute(byte[] frameWithoutChecksum)
        {
            if (frameWithoutChecksum == null) return 0;
            byte x = 0;
            for (int i = 0; i < frameWithoutChecksum.Length; i++)
                x ^= frameWithoutChecksum[i];
            return x;
        }
    }

    /// <summary>累加和校验：全部字节求和取低 8 位。</summary>
    public sealed class ReaderChecksumSum8 : ReaderChecksumBase
    {
        public override string Name { get { return "Sum8"; } }

        public override byte Compute(byte[] frameWithoutChecksum)
        {
            if (frameWithoutChecksum == null) return 0;
            int sum = 0;
            for (int i = 0; i < frameWithoutChecksum.Length; i++)
                sum += frameWithoutChecksum[i];
            return (byte)(sum & 0xFF);
        }
    }

    /// <summary>
    /// "不校验"插件：Compute 恒返回 0、Verify 只判帧长。
    ///
    /// <para>
    /// 【为什么需要它】校验算法未确认前（当前状态），如果强行用 Xor8 校验，
    /// 真实设备的每一帧都会被判"校验失败"丢弃，等于完全不能通讯。
    /// 现场联调阶段先用 <c>None</c>（收帧即认，只靠 LEN 分帧保证不粘包），
    /// 拿到文档后再切成真实算法。<b>这是有意的降级，不是偷懒</b>——
    /// LEN 分帧已能挡住旧版 1,524 次"定长读错位"的问题（Docs/01 §5 缺陷 #2）。
    /// </para>
    /// </summary>
    public sealed class ReaderChecksumNone : ReaderChecksumBase
    {
        public override string Name { get { return "None"; } }

        public override byte Compute(byte[] frameWithoutChecksum)
        {
            return 0;
        }

        public override bool Verify(byte[] fullFrame)
        {
            return fullFrame != null && fullFrame.Length >= ReaderFrame.MinFrameLength;
        }
    }

    /// <summary>
    /// 校验算法注册表：按配置名取实现。
    ///
    /// <para>
    /// 【新增算法三步】①写一个继承 <see cref="ReaderChecksumBase"/> 的类；
    /// ②在 <see cref="Create"/> 的 switch 里加一个 case；③配置里写名字。
    /// 不在这里加 case 的话，配置里写了名字也只会回退到 None 并记警告。
    /// </para>
    /// </summary>
    public static class ReaderChecksumRegistry
    {
        /// <summary>
        /// 按名字创建校验器。未知名字返回 <see cref="ReaderChecksumNone"/>（不抛异常：
        /// 配置写错不应该让程序起不来，但必须让上层能提示工程师）。
        /// </summary>
        /// <param name="name">配置里的插件名</param>
        /// <param name="warning">名字无法识别时的警告文本（null = 识别成功）</param>
        public static IReaderChecksum Create(string name, out string warning)
        {
            warning = null;
            if (string.IsNullOrWhiteSpace(name))
                return new ReaderChecksumNone();

            switch (name.Trim().ToLowerInvariant())
            {
                case "none":
                case "off":
                    return new ReaderChecksumNone();

                case "xor8":
                case "xor":
                    return new ReaderChecksumXor8();

                case "sum8":
                case "sum":
                    return new ReaderChecksumSum8();

                default:
                    warning = "未知的校验算法配置「" + name + "」，已按 None（不校验）运行。"
                            + "可选值：None / Xor8 / Sum8。";
                    return new ReaderChecksumNone();
            }
        }
    }
}
