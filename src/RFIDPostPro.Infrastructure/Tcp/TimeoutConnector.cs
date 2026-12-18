using System;
using System.Net.Sockets;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 带手动超时的 TCP 连接器。
    ///
    /// <para>
    /// 【为什么绝不能直接 <c>new TcpClient().Connect(ip, port)</c>】<br/>
    /// 对不可达的 IP，Windows 的 TCP 栈要重传 SYN，默认阻塞 <b>30~75 秒</b>
    /// 才抛异常。现场有 6 台设备，一台断电就能让采集线程卡死一分钟以上；
    /// 如果这个调用发生在 UI 线程（很多人图省事就这么写），界面直接假死，
    /// 操作员以为程序崩了（Docs/03 §3.2 开头就是这个警告）。
    /// </para>
    ///
    /// <para>
    /// 【三条现场血泪，缺一不可】<br/>
    /// ① <b>无回调式 BeginConnect</b>：注册回调会让 EndConnect 跑在回调线程，
    ///    超时后主线程 Close 了 socket，回调里 EndConnect 直接 NRE。<br/>
    /// ② <b>WaitOne 手动超时</b>：异步等待句柄可控，不受系统重传策略影响。<br/>
    /// ③ <b>EndConnect 前检查 <c>tcp.Client</c> 是否为 null</b>：并发清理可能已经把
    ///    内部 socket 置 null，此时调 EndConnect 必崩（NullReferenceException）。
    /// </para>
    ///
    /// <para>
    /// 【本类不抛异常】失败一律返回 false + <c>error</c> 输出。
    /// 通讯热路径上抛异常会被上层 catch 掉，反而丢失调用栈，不如显式返回。
    /// </para>
    /// </summary>
    public static class TimeoutConnector
    {
        /// <summary>
        /// 带超时的 TCP 连接。不抛异常，返回 false 并给出原因。
        /// </summary>
        /// <param name="tcp">已构造的 TcpClient（本方法负责连接，不负责释放）</param>
        /// <param name="ip">目标 IP</param>
        /// <param name="port">目标端口</param>
        /// <param name="timeoutMs">连接超时（毫秒）</param>
        /// <param name="error">失败原因（成功时为 null）</param>
        /// <returns>连接成功 true</returns>
        public static bool TryConnect(TcpClient tcp, string ip, int port, int timeoutMs, out string error)
        {
            error = null;
            if (tcp == null)
            {
                error = LocCore.T("TcpClient 未初始化");
                return false;
            }

            try
            {
                // 关键 1：无回调式 BeginConnect（不注册回调线程）
                IAsyncResult ar = tcp.BeginConnect(ip, port, null, null);
                if (ar == null)
                {
            error = LocCore.T("连接器已释放");
                    return false;
                }

                try
                {
                    // 关键 2：手动超时（不受系统 SYN 重传策略影响）
                    if (!ar.AsyncWaitHandle.WaitOne(Math.Max(100, timeoutMs)))
                    {
            error = LocCore.F("连接超时（{0}ms）", timeoutMs);
                        return false;
                    }
                }
                finally
                {
                    try { ar.AsyncWaitHandle.Close(); } catch { /* 句柄关闭失败无关紧要 */ }
                }

                // 关键 3：并发清理可能已把内部 socket 置 null，此时绝不能调 EndConnect
                if (tcp.Client == null)
                {
            error = LocCore.T("连接已被主动释放");
                    return false;
                }

                tcp.EndConnect(ar);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
