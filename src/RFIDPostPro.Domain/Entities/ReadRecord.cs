using System;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Entities
{
    /// <summary>
    /// 读取记录（ReadRecord）——一次「某载体在某工位被读到」的业务事件。
    ///
    /// <para>
    /// 【与旧版的关系】旧版一行日志 = 一条记录，例如：
    /// <c>2026-11-30 10:15:31  上传数据 @X1351&amp;4106_1:OK</c>。
    /// 新版把这一行结构化，并补上旧版日志里缺失的字段（来源设备/天线、原始标签、
    /// 信号强度、服务器判定、重发次数、确认时间），使"数据查询"页可以按任意维度筛选。
    /// </para>
    ///
    /// <para>
    /// 【Id 为什么是 long 自增】记录量级：单日峰值约 3 万条（2026-06-15 实测 29,525 条），
    /// 保留 90 天约 10^6~10^7 条，long 自增足够，且比 Guid 省 12 字节/条、排序更快、日志里可读。
    /// </para>
    ///
    /// <para>
    /// 【报文不在这里拼】实际上行的报文由 MES 模板在发送时生成
    /// （<see cref="Protocols.MesMessageCodec.BuildUpText"/>），生成后存进
    /// <see cref="MessageText"/> 供界面预览与导出。模板改了以后，历史记录里仍是不变的那份报文。
    /// </para>
    /// </summary>
    public class ReadRecord
    {
        /// <summary>自增序列号（进程内唯一，用于界面定位与日志关联）。</summary>
        public long Id { get; set; }

        /// <summary>载体号（保留前导零）。</summary>
        public string CarrierId { get; set; }

        /// <summary>工位编号（保留前导零）。</summary>
        public string StationId { get; set; }

        /// <summary>工位显示名（冗余存一份，历史记录查询时不必再查映射表）。</summary>
        public string StationName { get; set; }

        /// <summary>来源读写器 Id（如 <c>R1</c>）。</summary>
        public string ReaderId { get; set; }

        /// <summary>来源读写器显示名（如"设备一"），冗余存一份便于日志可读。</summary>
        public string ReaderName { get; set; }

        /// <summary>来源天线物理口（0 基）。</summary>
        public int Antenna { get; set; }

        /// <summary>读取时刻（本地时间，含毫秒）。</summary>
        public DateTime ReadAt { get; set; }

        /// <summary>
        /// 天线感应时刻（本地时间，含毫秒）：标签应答帧被接收并分帧的时刻
        /// （<see cref="Protocols.ReaderFrame.ReceivedAt"/>）。
        /// 只在内存里用于排查「感应 → 生成记录」的延时（运行日志附在读到标签行），
        /// 不落 SQLite、不进 CSV 导出；离开记录与合成记录为 null。
        /// </summary>
        public DateTime? ObservedAt { get; set; }

        /// <summary>过账方向：进入（默认）或离开（进出事件模式）。</summary>
        public ReadDirection Direction { get; set; }

        /// <summary>原始标签数据（十六进制文本）。载体号解析规则改了以后靠它追溯。</summary>
        public string RawEpc { get; set; }

        /// <summary>信号强度 dBm（应答里没有 RSSI 时为 null）。</summary>
        public int? RssiDbm { get; set; }

        /// <summary>已重发次数（0 = 首发）。</summary>
        public int ResendCount { get; set; }

        /// <summary>当前状态。</summary>
        public ReadStatus Status { get; set; }

        /// <summary>服务器判定结果（未收到回复时为 <see cref="MesResult.None"/>）。</summary>
        public MesResult MesResult { get; set; }

        /// <summary>收到服务器确认的时刻（未确认时为 null）。</summary>
        public DateTime? AckedAt { get; set; }

        /// <summary>最后一次发送/等待失败的原因（null = 没失败过）。</summary>
        public string LastError { get; set; }

        /// <summary>实际发出的上行报文（不含行结束符；未发出过时为空）。</summary>
        public string MessageText { get; set; }

        /// <summary>最后一次发出时用的流水号（模板的 <c>{seq}</c>）。按流水号核对应答时用。</summary>
        public long Sequence { get; set; }

        /// <summary>来源描述（日志/诊断页用，如 <c>设备一/天线0</c>）。</summary>
        public string SourceText
        {
            get
            {
                string name = string.IsNullOrWhiteSpace(ReaderName) ? ReaderId : ReaderName;
                return LocCore.F("{0}/天线{1}", name, Antenna);
            }
        }

        /// <summary>
        /// 报文预览：已发出的用实际报文，没发过的按默认模板现拼一份。
        /// 真正发送一定走 MES 模板，这里只给界面与日志看。
        /// </summary>
        public string ToMesText()
        {
            if (!string.IsNullOrEmpty(MessageText)) return MessageText;

            Configuration.MesSettings settings = new Configuration.MesSettings();
            return Protocols.MesMessageCodec.BuildUpText(this, settings, 0);
        }

        public override string ToString()
        {
            return ReadAt.ToString("HH:mm:ss.fff") + " " + ToMesText() + " [" + Status + "]";
        }
    }
}
