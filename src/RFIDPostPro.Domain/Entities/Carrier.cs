using System;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 载体（Carrier）——产线上流动的料车/托盘，贴着 RFID 标签。
    ///
    /// <para>
    /// 【业务含义】旧版报文 <c>@X{载体4位}&amp;工位4位}:OK</c> 的第一段就是载体号。
    /// 实测取值 <c>0241</c>~<c>8653</c>，共 503 个不同值（Docs/01 §3.2）。
    /// </para>
    ///
    /// <para>
    /// 【前导零红线】载体号必须按**字符串**保存且保留前导零：<c>"0244"</c> ≠ <c>"244"</c>。
    /// 旧版有一次现场事故就是把载体号转成 int 再拼报文，<c>0244</c> 变成 <c>244</c>，
    /// 服务器按 4 位定长解析直接判错。本类因此**不提供** int 类型的载体号属性。
    /// </para>
    ///
    /// <para>
    /// 【为什么是可变类而不是不可变结构】<br/>
    /// 载体对象在界面列表里需要更新 LastSeenAt / 今日读取次数，用可变属性省掉
    /// 每次刷新都重建对象（1000+ 载体 × 每秒刷新会明显吃 GC）。业务键
    /// <see cref="CarrierId"/> 只在构造时确定，之后只读。
    /// </para>
    /// </summary>
    public class Carrier
    {
        /// <summary>载体编号，固定 4 位数字字符串（保留前导零）。业务唯一键。</summary>
        public string CarrierId { get; private set; }

        /// <summary>最近一次读到的原始 EPC（十六进制大写字符串，如 <c>E28011606000020B5A1F2C3D</c>）。</summary>
        public string RawEpc { get; set; }

        /// <summary>首次读到时间（进程内首次，不落盘）。</summary>
        public DateTime FirstSeenAt { get; set; }

        /// <summary>最后一次读到时间。</summary>
        public DateTime LastSeenAt { get; set; }

        /// <summary>本进程内累计读取次数（用于界面"今日读取"与热点分析）。</summary>
        public int ReadCount { get; set; }

        /// <summary>
        /// 构造载体。参数为 null 或空白时抛异常——载体号是业务键，
        /// 让它以空值流进管道只会在下游报更隐蔽的错（宁可入口就炸）。
        /// </summary>
        /// <param name="carrierId">4 位数字载体号（保留前导零）</param>
        public Carrier(string carrierId)
        {
            if (string.IsNullOrWhiteSpace(carrierId))
                throw new ArgumentException(LocCore.T("载体号不能为空"), nameof(carrierId));

            CarrierId = carrierId;
            FirstSeenAt = DateTime.Now;
            LastSeenAt = FirstSeenAt;
        }

        /// <summary>报文里展示用的载体号（带 <c>X</c> 前缀，如 <c>X1351</c>）。</summary>
        public string DisplayId
        {
            get { return "X" + CarrierId; }
        }

        public override string ToString()
        {
            return DisplayId;
        }
    }
}
