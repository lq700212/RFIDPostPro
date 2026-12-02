using System;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 读取记录状态机（Docs/05_数据字典与配置规范.md §1.5）。
    ///
    /// <para>
    /// 【状态流转】<br/>
    /// <c>Pending ──发送成功──► Sent ──收到 REC──► Acked</c><br/>
    /// <c>&nbsp;&nbsp;&nbsp;│&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;└──收到 ERR──► Rejected</c><br/>
    /// <c>&nbsp;&nbsp;&nbsp;&nbsp;└──重发超次数──► Failed</c>
    /// </para>
    ///
    /// <para>
    /// 【为什么要有 Sent 和 Acked 两个状态】<br/>
    /// 旧版 LabVIEW 只区分"发出去/没发出去"，导致服务器回了 ERR 也当成功，
    /// 现场统计出的成功率永远是 100%，掩盖了 11.3% 的业务异常（Docs/01 §3.2 实测）。
    /// 新版把"送达"（Sent）与"业务确认"（Acked/Rejected）拆开，
    /// 才能算出真实成功率 = Acked / (Acked + Rejected)。
    /// </para>
    /// </summary>
    public enum ReadStatus
    {
        /// <summary>已生成、尚未发出（在待发队列里）。</summary>
        Pending = 0,

        /// <summary>已发出，等待服务器回复（在途）。</summary>
        Sent = 1,

        /// <summary>服务器回复 REC，业务接收成功。终态。</summary>
        Acked = 2,

        /// <summary>服务器回复 ERR，业务判定异常。终态（不再重发——ERR 是明确答复，重发无意义）。</summary>
        Rejected = 3,

        /// <summary>重发次数用尽仍无有效回复。终态。</summary>
        Failed = 4
    }

    /// <summary>
    /// MES 服务器对一条上报的判定结果（Docs/04_通讯协议规范.md §3.1）。
    /// </summary>
    public enum MesResult
    {
        /// <summary>尚未收到回复（对应 ReadStatus.Sent）。</summary>
        None = 0,

        /// <summary><c>REC@...</c>：服务器正常接收。实测占 88.7%。</summary>
        Rec = 1,

        /// <summary><c>ERR@...</c>：服务器业务异常。实测占 11.3%。</summary>
        Err = 2
    }
}
