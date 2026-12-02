using System;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 读取记录（ReadRecord）——一次「某载体在某工位被读到」的业务事件。
    ///
    /// <para>
    /// 【与旧版的关系】旧版一行日志 = 一条记录，例如：
    /// <c>2026-11-30 10:15:31  上传数据 @X1351&amp;0003:OK</c>。
    /// 新版把这一行结构化，并补上旧版日志里缺失的字段（来源设备/天线、
    /// 服务器判定、重发次数、确认时间），使"数据查询"页可以按任意维度筛选。
    /// </para>
    ///
    /// <para>
    /// 【为什么 Id 是 long 而不是 Guid】<br/>
    /// 记录量级：旧版 254 个生产日共 26.8 万条，单日峰值约 1,300 条，
    /// 但新版要保留 90 天且含重发，估算单机生命周期内 &lt; 10^7 条。
    /// long 自增足够，且比 Guid 省 12 字节/条、排序更快、日志里可读。
    /// 跨机合并的场景本项目不存在（单机采集），不需要全局唯一。
    /// </para>
    ///
    /// <para>
    /// 【ResendCount 与报文 _1 后缀的关系】<br/>
    /// 旧版重发时在载体号后追加 <c>_1</c>（实测占 57%，Docs/01 §3.2）。
    /// 新版严格保持：<c>ResendCount = 0</c> 时不加后缀，<c>&gt;= 1</c> 时加 <c>_1</c>。
    /// 注意旧版**无论重发多少次都只加一个 _1**（日志里从未出现 _2），
    /// 所以这里虽然记录次数，报文后缀仍按"有无重发"二值化，保证与旧版逐字节兼容。
    /// </para>
    /// </summary>
    public class ReadRecord
    {
        /// <summary>自增序列号（进程内唯一，用于界面定位与日志关联）。</summary>
        public long Id { get; set; }

        /// <summary>载体编号（4 位，保留前导零）。</summary>
        public string CarrierId { get; set; }

        /// <summary>工位编号（4 位，保留前导零）。</summary>
        public string StationId { get; set; }

        /// <summary>工位显示名（冗余存一份，历史记录查询时不必再查映射表）。</summary>
        public string StationName { get; set; }

        /// <summary>来源读写器 Id（如 <c>R1</c>）。</summary>
        public string ReaderId { get; set; }

        /// <summary>来源读写器显示名（如"设备一"），冗余存一份便于日志可读。</summary>
        public string ReaderName { get; set; }

        /// <summary>来源天线物理口（0~7）。</summary>
        public int Antenna { get; set; }

        /// <summary>读取时刻（本地时间，含毫秒）。</summary>
        public DateTime ReadAt { get; set; }

        /// <summary>已重发次数（0 = 首发）。</summary>
        public int ResendCount { get; set; }

        /// <summary>当前状态。</summary>
        public ReadStatus Status { get; set; }

        /// <summary>服务器判定结果（未收到回复时为 <see cref="MesResult.None"/>）。</summary>
        public MesResult MesResult { get; set; }

        /// <summary>收到服务器确认的时刻（未确认时为 null）。</summary>
        public DateTime? AckedAt { get; set; }

        /// <summary>
        /// 是否按重发报文格式发送（载体号后加 <c>_1</c>）。
        /// 与 <see cref="ResendCount"/> 分开是因为"重发次数"是统计值，
        /// "报文是否带后缀"是协议值——旧版只加一次后缀，两者不能混用。
        /// </summary>
        public bool HasResendSuffix
        {
            get { return ResendCount > 0; }
        }

        /// <summary>来源描述（日志/诊断页用，如 <c>设备一/天线0</c>）。</summary>
        public string SourceText
        {
            get
            {
                string name = string.IsNullOrWhiteSpace(ReaderName) ? ReaderId : ReaderName;
                return name + "/天线" + Antenna;
            }
        }

        /// <summary>
        /// 生成上行的 MES 报文（不含行结束符）。
        /// 这里只是方便日志与界面展示，**真正发送必须走 MesMessageCodec**，
        /// 保证编码规则只有一处（Docs/04 §5 golden file 回归的要求）。
        /// </summary>
        public string ToMesText()
        {
            return MesMessageText.Build(CarrierId, StationId, HasResendSuffix);
        }

        public override string ToString()
        {
            return ReadAt.ToString("HH:mm:ss.fff") + " " + ToMesText() + " [" + Status + "]";
        }
    }

    /// <summary>
    /// MES 报文文本的唯一拼装口（Domain 内公开，供 ReadRecord / MesMessageCodec 共用）。
    ///
    /// <para>
    /// 【为什么单独抽出来】报文格式是**对外契约**，一旦有两处拼接代码就可能漂移
    /// （一处加了 _1、另一处忘了）。Docs/04 §5 要求用 golden file 做逐字节回归，
    /// 前提就是编码只有一处实现。
    /// </para>
    /// </summary>
    public static class MesMessageText
    {
        /// <summary>上行报文前缀（固定 <c>@X</c>）。</summary>
        public const string UpPrefix = "@X";

        /// <summary>下行 REC 前缀。</summary>
        public const string DownRecPrefix = "REC@X";

        /// <summary>下行 ERR 前缀。</summary>
        public const string DownErrPrefix = "ERR@X";

        /// <summary>报文结尾（固定 <c>:OK</c>）。</summary>
        public const string Suffix = ":OK";

        /// <summary>
        /// 拼上行报文主体（不含 CRLF）。
        /// </summary>
        /// <param name="carrierId">4 位载体号（保留前导零）</param>
        /// <param name="stationId">4 位工位号（保留前导零）</param>
        /// <param name="resend">是否带 <c>_1</c> 重发后缀</param>
        public static string Build(string carrierId, string stationId, bool resend)
        {
            return UpPrefix + carrierId + "&" + stationId + (resend ? "_1" : "") + Suffix;
        }

        /// <summary>拼下行报文主体（不含 CRLF），用于与服务器回包逐字节比对。</summary>
        /// <param name="result">REC 或 ERR</param>
        /// <param name="carrierId">4 位载体号</param>
        /// <param name="stationId">4 位工位号</param>
        /// <param name="resend">是否带 <c>_1</c> 后缀</param>
        public static string BuildDown(MesResult result, string carrierId, string stationId, bool resend)
        {
            string prefix = result == MesResult.Err ? DownErrPrefix : DownRecPrefix;
            return prefix + carrierId + "&" + stationId + (resend ? "_1" : "") + Suffix;
        }
    }
}
