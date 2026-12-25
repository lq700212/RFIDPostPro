using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Abstractions
{
    /// <summary>
    /// 一台读写器的通讯客户端（Domain 只定义契约，实现在 Infrastructure）。
    ///
    /// <para>
    /// 【为什么每台一个实例】旧版所有设备共用一个连接管理，一台卡死会拖住全部。
    /// 每台独立实例后，A 设备超时不影响 B 设备轮询。
    /// </para>
    ///
    /// <para>
    /// 【线程契约】<b>所有方法必须在后台线程调用</b>，UI 线程禁止直接调。
    /// 事件在通讯线程触发，订阅方（VM）自己 Dispatcher 封送。
    /// </para>
    ///
    /// <para>
    /// 【一问一答与一问多答】盘存命令会连发多条应答（每张标签一条 + 结束帧），
    /// 所以除了 <see cref="Transact"/> 还要有 <see cref="TransactMulti"/>；
    /// 读写器工作在自动上传模式时，上位机只收不发，用 <see cref="FrameArrived"/> 取帧。
    /// </para>
    /// </summary>
    public interface IReaderClient : IDisposable
    {
        /// <summary>配置快照（只读；改配置 = 重建实例）。</summary>
        ReaderConfig Config { get; }

        /// <summary>当前是否已连接。</summary>
        bool IsConnected { get; }

        /// <summary>连接状态变化（边沿触发：只在状态翻转时抛一次，不刷屏）。</summary>
        event EventHandler<bool> ConnectionChanged;

        /// <summary>
        /// 帧级异常（校验失败 / 结构不合法）。连接不断开，但诊断页要能看见。
        /// </summary>
        event EventHandler<ReaderFrameIssueEventArgs> FrameIssue;

        /// <summary>
        /// 任何一帧合法到达（不论是不是当前命令的应答）。被动接收模式靠它取标签帧，
        /// 诊断页靠它显示接收方向。
        /// </summary>
        event EventHandler<ReaderFrameEventArgs> FrameArrived;

        /// <summary>
        /// 需要写进运行日志的提示（初始化命令失败等）。在通讯线程触发。
        /// </summary>
        event EventHandler<string> Notice;

        /// <summary>
        /// 确保连接可用（幂等、内部锁串行化、失败即清理）。
        /// 内部有界阻塞（≤ ConnectTimeoutMs）。
        /// </summary>
        bool EnsureConnected();

        /// <summary>
        /// 发送一帧并等待它的一条应答（帧级重试）。
        /// 只认"命令字与本次请求匹配"的帧，别的帧（迟到的旧应答）会被跳过。
        /// </summary>
        /// <param name="frame">完整帧字节</param>
        /// <param name="timeoutMs">等待应答超时</param>
        /// <param name="command">本次请求的命令字（用来认应答）</param>
        /// <returns>应答帧；失败返回 null</returns>
        ReaderFrame Transact(byte[] frame, byte command, int timeoutMs);

        /// <summary>
        /// 发送一帧并收集它的全部应答，直到 <paramref name="endPredicate"/> 返回 true 或超时。
        /// 盘存命令用：标签帧多条 + 结束帧一条。
        /// </summary>
        /// <param name="frame">完整帧字节</param>
        /// <param name="command">本次请求的命令字</param>
        /// <param name="timeoutMs">从发送起算的总超时</param>
        /// <param name="endPredicate">收到这一帧后是否结束（收到结束帧）</param>
        /// <param name="onFrame">
        /// 每收到一帧立即回调（流式消费用：盘存标签帧一到就能交给业务，不必等结束帧/超时）。
        /// null = 只收集；回调抛出的异常被吞掉，不影响收发。
        /// </param>
        /// <returns>收到的全部应答帧（含结束帧）；一条都没收到时为空列表</returns>
        List<ReaderFrame> TransactMulti(byte[] frame, byte command, int timeoutMs,
            Func<ReaderFrame, bool> endPredicate, Action<ReaderFrame> onFrame = null);

        /// <summary>只发不收（不需要应答的命令）。</summary>
        bool SendOnly(byte[] frame);

        /// <summary>主动断开（重连前、热更前调用）。</summary>
        void Disconnect();

        /// <summary>最近一次失败原因（界面"详情"弹窗展示，null = 无）。必须无锁读。</summary>
        string LastError { get; }
    }

    /// <summary>
    /// 读写器帧级异常（诊断页"只显示异常"与"校验失败"KPI 的数据源）。
    ///
    /// <para>
    /// 【为什么单独一个事件】校验失败不一定导致本次收发改判失败（重试可能成功），
    /// 也不改变连接状态；若只靠 Transact 返回 null 再读 LastError，
    /// 重试成功的校验失败会完全丢失，现场就看不到协议对不上的早期信号。
    /// </para>
    /// </summary>
    public class ReaderFrameIssueEventArgs : EventArgs
    {
        /// <summary>出问题的原始字节（可能为 null）。</summary>
        public byte[] Raw { get; set; }

        /// <summary>可读原因（如"校验失败（算法 NegSum8）"）。</summary>
        public string Note { get; set; }

        /// <summary>
        /// true = 校验失败（计入诊断页"校验失败"KPI）；
        /// false = 其他帧级异常（结构不合法等，标红但不计入校验失败）。
        /// </summary>
        public bool IsChecksumFailure { get; set; }
    }

    /// <summary>一帧到达的事件参数。</summary>
    public class ReaderFrameEventArgs : EventArgs
    {
        public ReaderFrame Frame { get; set; }

        public ReaderFrameEventArgs(ReaderFrame frame)
        {
            Frame = frame;
        }
    }

    /// <summary>
    /// MES 对接客户端（单例）。传输方式可以是 TCP / 串口 / HTTP，对上层表现一致：
    /// <see cref="SendLine"/> 发一段文本，应答通过 <see cref="ReplyReceived"/> 交回。
    /// </summary>
    public interface IMesClient : IDisposable
    {
        bool IsConnected { get; }

        /// <summary>当前传输方式的中文名（界面显示用）。</summary>
        string TransportText { get; }

        /// <summary>
        /// 是否需要连接监控代为重连。长连接类传输（TCP / 串口）为 true；
        /// HTTP（每条记录一个独立请求）与"不上报"为 false——监控它们只会刷无意义的重连失败。
        /// </summary>
        bool NeedsReconnect { get; }

        /// <summary>连接状态变化（边沿触发）。</summary>
        event EventHandler<bool> ConnectionChanged;

        /// <summary>收到应答（已在后台线程，订阅方自己封送）。</summary>
        event EventHandler<MesReplyEventArgs> ReplyReceived;

        bool EnsureConnected();

        /// <summary>
        /// 发送一行报文正文（不含行结束符）。TCP / 串口按 <c>mes.lineEnding</c>
        /// 自动补行结束符，HTTP 只发正文；传输层失败返回 false。
        /// </summary>
        bool SendLine(string line);

        void Disconnect();

        string LastError { get; }
    }

    /// <summary>收到 MES 应答的事件参数。</summary>
    public class MesReplyEventArgs : EventArgs
    {
        /// <summary>粗判的应答（null = 认不出关键字，见 RawLine）。业务判定由上报调度做。</summary>
        public MesReply Reply { get; set; }

        /// <summary>原始行文本（认不出时排障用）。</summary>
        public string RawLine { get; set; }

        public MesReplyEventArgs(MesReply reply, string rawLine)
        {
            Reply = reply;
            RawLine = rawLine;
        }
    }

    /// <summary>
    /// 去重表的存储契约（实现：内存 + 落盘）。
    /// </summary>
    public interface IRecordStore
    {
        /// <summary>
        /// 去重判定：窗口内已出现过则拒绝。
        /// </summary>
        /// <returns>true = 允许通过（首次或已过窗口）</returns>
        bool TryAccept(string carrierId, string stationId, TimeSpan window);

        /// <summary>清空（危险操作，需二次确认）。</summary>
        void Clear();

        /// <summary>当前表内条目数（界面"队列/缓存"指标）。</summary>
        int Count { get; }
    }
}
