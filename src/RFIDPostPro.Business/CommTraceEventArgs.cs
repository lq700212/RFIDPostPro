using System;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 通讯日志的独立出口（诊断页"报文流"用）。
    ///
    /// <para>
    /// 【为什么不复用 DailyFileLogger】<br/>
    /// 报文是<b>高频</b>的（每 200ms 一轮 × 6 设备 × 8 天线），写进运行日志会把
    /// 日志量放大约 20 倍（Docs/07 §系统设置里就写了这个数），
    /// 现场排障结束后没人清理，磁盘很快满。
    /// 所以报文只在<b>抓包开关打开时</b>进内存环形缓冲 + 可选写单独的报文日志文件，
    /// 与业务日志完全分开。
    /// </para>
    ///
    /// <para>
    /// 【线程】所有事件在通讯后台线程触发，订阅方自己封送 UI。
    /// </para>
    /// </summary>
    public class CommTraceEventArgs : EventArgs
    {
        /// <summary>方向：<c>→</c> 发送 / <c>←</c> 接收。</summary>
        public bool IsSend { get; set; }

        /// <summary>链路标识（设备 Id 如 <c>R1</c>，或 <c>MES</c>）。</summary>
        public string Channel { get; set; }

        /// <summary>原始字节（二进制帧）或 ASCII 文本的字节。</summary>
        public byte[] Raw { get; set; }

        /// <summary>可读注释（如"心跳"/"选天线 1"/"EPC → X1351"）。</summary>
        public string Note { get; set; }

        /// <summary>时刻。</summary>
        public DateTime Time { get; set; }

        /// <summary>是否为异常帧（粘包/校验失败等，界面标红）。</summary>
        public bool IsAbnormal { get; set; }

        /// <summary>是否为校验失败（诊断页"校验失败"KPI 只统计它，不含超时）。</summary>
        public bool IsChecksumFailure { get; set; }

        /// <summary>
        /// 是否为重发（语言无关的结构化标记：运行日志"重发数据"由它决定，
        /// 不能拿中文 Note 前缀判断——切外语后比较会失效）。
        /// </summary>
        public bool IsResend { get; set; }

        public CommTraceEventArgs()
        {
            Time = DateTime.Now;
        }
    }

    /// <summary>抓包统计（诊断页 KPI 条）。</summary>
    public class CommTraceStats
    {
        public long SentFrames { get; set; }
        public long ReceivedFrames { get; set; }
        public long ChecksumFailures { get; set; }
        public long AbnormalFrames { get; set; }

        /// <summary>平均往返毫秒（样本不足时为 0）。</summary>
        public double AverageRoundTripMs { get; set; }
    }
}
