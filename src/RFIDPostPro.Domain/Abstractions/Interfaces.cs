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
    /// 【为什么每台一个实例】旧版所有设备共用一个连接管理，一台卡死会拖住全部
    /// （Docs/02 FR-02.4 要求"单天线读取失败不影响其他天线"）。
    /// 每台独立实例后，A 设备超时不影响 B 设备轮询。
    /// </para>
    ///
    /// <para>
    /// 【线程契约】<b>所有方法必须在后台线程调用</b>，UI 线程禁止直接调
    /// （Docs/03 §1 铁律 3）。<see cref="ConnectionChanged"/> 在通讯线程触发，
    /// 订阅方（VM）自己 Dispatcher 封送。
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
        /// 在通讯线程触发，订阅方自行封送。
        /// </summary>
        event EventHandler<ReaderFrameIssueEventArgs> FrameIssue;

        /// <summary>
        /// 确保连接可用（幂等、内部锁串行化、失败即清理）。
        /// 调用方在后台线程调；内部有界阻塞（≤ ConnectTimeoutMs）。
        /// </summary>
        bool EnsureConnected();

        /// <summary>
        /// 发送一帧并等待应答（帧级重试）。
        /// </summary>
        /// <param name="frame">完整帧字节</param>
        /// <param name="timeoutMs">等待应答超时</param>
        /// <returns>应答帧；失败返回 null（并已标记断开）</returns>
        ReaderFrame Transact(byte[] frame, int timeoutMs);

        /// <summary>
        /// 只发不收（心跳等不需要应答的命令）。
        /// </summary>
        bool SendOnly(byte[] frame);

        /// <summary>主动断开（重连前、热更前调用）。</summary>
        void Disconnect();

        /// <summary>最近一次失败原因（界面"详情"弹窗展示，null = 无）。</summary>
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

        /// <summary>可读原因（如"校验失败（算法 X）"）。</summary>
        public string Note { get; set; }

        /// <summary>
        /// true = 校验失败（计入诊断页"校验失败"KPI）；
        /// false = 其他帧级异常（结构不合法等，标红但不计入校验失败）。
        /// </summary>
        public bool IsChecksumFailure { get; set; }
    }

    /// <summary>
    /// MES 服务器客户端（单例）。
    /// </summary>
    public interface IMesClient : IDisposable
    {
        bool IsConnected { get; }

        /// <summary>连接状态变化（边沿触发）。</summary>
        event EventHandler<bool> ConnectionChanged;

        /// <summary>收到服务器回包（已在后台线程，订阅方自己封送）。</summary>
        event EventHandler<MesReplyEventArgs> ReplyReceived;

        bool EnsureConnected();

        /// <summary>发送一行报文（内部自动追加行结束符）。</summary>
        bool SendLine(string line);

        void Disconnect();

        string LastError { get; }
    }

    /// <summary>收到 MES 回包的事件参数。</summary>
    public class MesReplyEventArgs : EventArgs
    {
        /// <summary>解析出的回包（null = 收到但认不出，见 RawLine）。</summary>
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
    /// 去重表 / 待发队列的存储契约（实现：内存 + 落盘）。
    /// </summary>
    public interface IRecordStore
    {
        /// <summary>
        /// 去重判定：窗口内已出现过则拒绝。
        /// </summary>
        /// <param name="carrierId">载体号</param>
        /// <param name="stationId">工位号</param>
        /// <param name="window">去重窗口</param>
        /// <returns>true = 允许通过（首次或已过窗口）</returns>
        bool TryAccept(string carrierId, string stationId, TimeSpan window);

        /// <summary>清空（危险操作，需二次确认）。</summary>
        void Clear();

        /// <summary>当前表内条目数（界面"队列/缓存"指标）。</summary>
        int Count { get; }
    }
}
