using System;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 读取记录状态机。
    ///
    /// <para>
    /// 【状态流转】<br/>
    /// <c>Pending ──发送成功──► Sent ──收到成功应答──► Acked</c><br/>
    /// <c>&nbsp;&nbsp;&nbsp;│&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;└──收到失败应答──► Rejected</c><br/>
    /// <c>&nbsp;&nbsp;&nbsp;└──重发超次数──► Failed</c><br/>
    /// <c>Pending ──上报闸门关闭──► Skipped</c>
    /// </para>
    ///
    /// <para>
    /// 【为什么"送达"与"业务确认"要分开】旧版只区分"发出去 / 没发出去"，
    /// 服务器回了失败也算成功，现场统计出的成功率永远 100%，
    /// 掩盖了真实的业务异常。拆开后成功率 = Acked / (Acked + Rejected) 才是真的。
    /// </para>
    /// </summary>
    public enum ReadStatus
    {
        /// <summary>已生成、尚未发出（在待发队列里）。</summary>
        Pending = 0,

        /// <summary>已发出，等待服务器回复（在途）。</summary>
        Sent = 1,

        /// <summary>服务器确认接收成功。终态。</summary>
        Acked = 2,

        /// <summary>服务器回复失败（业务拒绝）。终态——拒绝是明确答复，默认不重发。</summary>
        Rejected = 3,

        /// <summary>重发次数用尽仍无有效回复。终态。</summary>
        Failed = 4,

        /// <summary>上报闸门关闭期间产生的记录：只采集与记录，没有发给 MES。终态。</summary>
        Skipped = 5
    }

    /// <summary>
    /// MES 对一条上报的应答结果。
    /// </summary>
    public enum MesResult
    {
        /// <summary>尚未收到回复（对应 ReadStatus.Sent）。</summary>
        None = 0,

        /// <summary>成功（旧版为 <c>REC@...</c>，占 88.7%）。</summary>
        Rec = 1,

        /// <summary>失败（旧版为 <c>ERR@...</c>，业务判定异常，占 11.3%）。</summary>
        Err = 2
    }
}
