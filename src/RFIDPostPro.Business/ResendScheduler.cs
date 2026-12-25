using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Kaleidoscope.Security;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Storage;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 上报调度器：消费待发队列 → 发 MES → 处理应答 → 失败重发。
    ///
    /// <para>
    /// 【单消费者，保证顺序】上报只用一个后台线程，
    /// 保证"同一批记录按读取顺序发出"。多线程并发上报会让服务器的
    /// 业务判定顺序与现场实际顺序不一致（服务器可能按到达顺序做工艺校验）。
    /// 队头记录没拿到结果之前，后面的记录一律等着——所以重发间隔的等待
    /// <b>不会</b>被"有新记录入队"打断。
    /// </para>
    ///
    /// <para>
    /// 【发送-等待-判定 的完整链路】<br/>
    /// ① 从队列取队头（状态 → Sent）<br/>
    /// ② 按模板拼报文（<see cref="MesMessageCodec.BuildUpText"/>），存进记录供界面预览<br/>
    /// ③ 发出，等服务器回包（超时 = <c>mes.sendTimeoutMs</c>）；应答方式配成"无应答"时发出即成功<br/>
    /// ④ 收到成功应答 → Acked，出队<br/>
    /// ⑤ 收到失败应答 → Rejected，出队（拒绝是明确答复，默认不重发；
    ///    现场要求"拒绝也重试"时打开 <c>business.retryOnReject</c>）<br/>
    /// ⑥ 超时/发送失败 → 重发次数 +1，回 Pending；用尽 → Failed 并出队
    /// </para>
    ///
    /// <para>
    /// 【为什么"收到拒绝默认不重发"】
    /// 旧版实测 11.3% 的 ERR 是服务器<b>业务判定异常</b>
    /// （比如"这个载体不该出现在这个工位"）。重发只会再收到一次拒绝，
    /// 而且会让现场以为"重发能解决"，掩盖真正的工艺问题。
    /// 正确做法是把它作为结果记录下来，让人去看。
    /// </para>
    ///
    /// <para>
    /// 【回包匹配】判定走 <see cref="MesMessageCodec.ClassifyReply"/>：先按关键字判成败，
    /// 再按 <c>mes.echoMode</c> 核对这行应答确实是在回答<b>在途的那条</b>记录。
    /// 服务器异步回包 + 重发会产生"迟到的旧回包"，对不上的只进诊断、不参与判定。
    /// </para>
    ///
    /// <para>
    /// 【HTTP 等同步传输】<see cref="IMesClient.SendLine"/> 内部就可能把应答通过
    /// <c>ReplyReceived</c> 交回来，所以"在途记录"与"清旧回包"必须在 <c>SendLine</c>
    /// <b>之前</b>做完，之后的等待自然立即返回。
    /// </para>
    /// </summary>
    public class ResendScheduler : IDisposable
    {
        private readonly IMesClient _mes;
        private readonly PendingQueue _queue;
        private readonly BusinessSettings _business;
        private readonly MesSettings _mesCfg;
        private readonly Func<long> _sequenceGenerator;
        private readonly Encoding _encoding;

        private readonly object _lock = new object();

        /// <summary>正在等应答的记录（回显校验用）。volatile：读线程与上报线程都会访问。</summary>
        private volatile ReadRecord _inFlight;

        /// <summary>读线程交回的、与在途记录匹配的应答。</summary>
        private MesReply _reply;

        private readonly AutoResetEvent _replySignal = new AutoResetEvent(false);
        private readonly AutoResetEvent _queueSignal = new AutoResetEvent(false);

        private Thread _thread;
        private volatile bool _running;
        private volatile bool _disposed;

        /// <summary>
        /// 暂停上报发送（MES 报文对照诊断期间用）：暂停后不再取队头、不碰 MES 连接；
        /// 正在等应答的那一发最多自然超时收尾。
        /// </summary>
        private volatile bool _paused;

        /// <summary>统计：发送总数 / 成功 / 拒绝 / 超时 / 最终失败。</summary>
        public long SentTotal { get; private set; }
        public long RecTotal { get; private set; }
        public long ErrTotal { get; private set; }
        public long TimeoutTotal { get; private set; }
        public long FailedTotal { get; private set; }

        /// <summary>记录状态变化（界面流水/统计/现场反馈用）。后台线程触发。</summary>
        public event EventHandler<ReadRecord> RecordUpdated;

        /// <summary>告警（重发用尽等）。</summary>
        public event EventHandler<string> Warning;

        /// <summary>MES 收发报文通知（诊断页）。</summary>
        public event EventHandler<CommTraceEventArgs> Trace;

        /// <param name="mes">MES 客户端（null = 没配，记录留在队列里）</param>
        /// <param name="queue">待发队列</param>
        /// <param name="business">业务段（重发策略）</param>
        /// <param name="mesCfg">MES 段（超时、模板、应答判定）</param>
        /// <param name="sequenceGenerator">流水号生成器（模板的 <c>{seq}</c>）</param>
        public ResendScheduler(IMesClient mes, PendingQueue queue, BusinessSettings business,
            MesSettings mesCfg, Func<long> sequenceGenerator)
        {
            if (queue == null) throw new ArgumentNullException(nameof(queue));

            _mes = mes;
            _queue = queue;
            _business = business ?? new BusinessSettings();
            _mesCfg = mesCfg ?? new MesSettings();
            _sequenceGenerator = sequenceGenerator ?? (() => DateTime.Now.Ticks);
            _encoding = MesMessageCodec.ResolveEncoding(_mesCfg);
        }

        public void Start()
        {
            if (_running || _disposed) return;

            if (_mes != null)
                _mes.ReplyReceived += OnMesReply;

            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "ResendScheduler";
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;

            // 唤醒可能阻塞在 WaitOne 上的线程
            try { _queueSignal.Set(); } catch { }
            try { _replySignal.Set(); } catch { }

            Thread t = _thread;
            _thread = null;
            if (t != null)
            {
                try { t.Join(2000); } catch { }
            }

            if (_mes != null)
                _mes.ReplyReceived -= OnMesReply;
        }

        /// <summary>
        /// 暂停/恢复上报发送（MES 报文对照诊断期间用）。
        /// 暂停时保持线程活着但不再调用 MES 客户端（避免与诊断的独立连接抢连接）。
        /// </summary>
        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (!paused)
            {
                // 恢复时立刻唤醒线程，不必等下一轮 500ms 轮询
                try { _queueSignal.Set(); } catch { }
            }
        }

        /// <summary>
        /// 是否启用多头授权校验（feature 3）。由 AppHost 装配后设为 true；
        /// 默认 false 供单元测试（golden 用例）在无授权状态下直接验证上报/重发逻辑。
        /// </summary>
        public bool EnforceLicense { get; set; }

        /// <summary>有新记录入队时调用，唤醒上报线程（不必等轮询周期）。</summary>
        public void NotifyEnqueued()
        {
            try { _queueSignal.Set(); } catch { }
        }

        private void Loop()
        {
            while (_running && !_disposed)
            {
                try
                {
                    ReadRecord head = _queue.PeekHead();
                    if (head == null)
                    {
                        _queueSignal.WaitOne(500);
                        continue;
                    }

                    // 多点授权校验（feature 3 = 上报发送）：由 AppHost 装配时打开（EnforceLicense=true），
                    // 单元测试直接构造 ResendScheduler 时默认关闭、不依赖授权状态。
                    // 失败时不取出队头记录，数据不丢。
                    // v0.0.76：这里不仅判 bool，还把 16 字节令牌 + nonce 交给组帧调用消费
                    // （native 校验 HMAC 且一次性使用；patch 掉这里的判定拿不到合法令牌也拼不出报文）。
                    if (EnforceLicense)
                    {
                        ulong licNonce;
                        byte[] licToken;
                        if (!LicenseGate.TryCheckFeatureWithToken(3, out licNonce, out licToken))
                        {
                            try { _queueSignal.WaitOne(500); } catch { }
                            continue;
                        }
                        SendOne(head, licNonce, licToken);
                    }
                    else
                    {
                        SendOne(head, 0, null);
                    }
                }
                catch (Exception ex)
                {
                    RaiseWarning(LocCore.F("上报线程异常：{0}", ex.Message));
                    try { Thread.Sleep(500); } catch { }
                }
            }
        }

        /// <summary>
        /// 发一条并等待判定。
        /// </summary>
        private void SendOne(ReadRecord head, ulong licNonce, byte[] licToken)
        {
            // 诊断暂停期间不碰连接（后面会走 EnsureConnected），安静等着恢复
            if (_paused)
            {
                try { _queueSignal.WaitOne(200); } catch { }
                return;
            }

            if (_mes == null)
            {
                // 没配服务器：记录留在队列里（断线缓存语义），不丢
                try { _queueSignal.WaitOne(1000); } catch { }
                return;
            }

            if (!_mes.IsConnected && !_mes.EnsureConnected())
            {
                // 服务器断开：记录留在队列里，等重连后补传
                try { _queueSignal.WaitOne(1000); } catch { }
                return;
            }

            // 标记为在途
            ReadRecord inFlight = _queue.DequeueForSend();
            if (inFlight == null) return;

            // 拼报文：流水号在每次发送时重新取，报文存进记录（界面预览/导出/应答核对都用它）
            inFlight.Sequence = _sequenceGenerator();
            string line;
            if (EnforceLicense)
            {
#if DEBUG
                // Debug 开发自动授权兜底没有 native 令牌，开发构建退回普通组帧（Release 编译期剥除）
                line = licToken != null
                    ? MesMessageCodec.BuildUpTextForReport(inFlight, _mesCfg, inFlight.Sequence, licNonce, licToken)
                    : MesMessageCodec.BuildUpText(inFlight, _mesCfg, inFlight.Sequence);
#else
                line = MesMessageCodec.BuildUpTextForReport(inFlight, _mesCfg, inFlight.Sequence, licNonce, licToken);
                if (string.IsNullOrEmpty(line))
                {
                    // 令牌消费失败（授权失效 / 完整性校验失败）：不发空报文，不消耗重发次数，
                    // 记录仍在队列头，等下一轮重新取令牌。
                    try { _queueSignal.WaitOne(300); } catch { }
                    return;
                }
#endif
            }
            else
            {
                line = MesMessageCodec.BuildUpText(inFlight, _mesCfg, inFlight.Sequence);
            }
            inFlight.MessageText = line;

            // 必须在 SendLine 之前：清掉上一次尝试残留的回包，登记在途记录
            lock (_lock)
            {
                _reply = null;
            }
            _inFlight = inFlight;
            _replySignal.Reset();

            RaiseTrace(true, line, inFlight.ResendCount > 0
                ? LocCore.F("重发 {0}&{1}", inFlight.CarrierId, inFlight.StationId)
                : LocCore.F("上报 {0}&{1}", inFlight.CarrierId, inFlight.StationId),
                inFlight.ResendCount > 0);

            if (!_mes.SendLine(line))
            {
                TimeoutTotal++;
                FinishAttempt(inFlight, LocCore.F("发送失败：{0}", _mes.LastError), MesResult.None);
                return;
            }

            SentTotal++;

            // 无应答协议：发出即视为成功
            if (_mesCfg.NoReply)
            {
                MesReply ok = new MesReply();
                ok.Result = MesResult.Rec;
                ok.CarrierId = inFlight.CarrierId;
                ok.StationId = inFlight.StationId;
                ok.RawText = LocCore.T("（无应答模式：发出即成功）");
                ApplyReply(inFlight, ok);
                return;
            }

            // 等回包（或超时）
            int timeout = Math.Max(500, _mesCfg.SendTimeoutMs);
            bool got = _replySignal.WaitOne(timeout);

            MesReply reply = null;
            lock (_lock)
            {
                if (got && _reply != null)
                {
                    reply = _reply;
                    _reply = null;
                }
            }
            _inFlight = null;

            if (reply == null)
            {
                TimeoutTotal++;
                FinishAttempt(inFlight, LocCore.F("等待服务器回复超时（{0}ms）", timeout), MesResult.None);
                return;
            }

            ApplyReply(inFlight, reply);
        }

        /// <summary>收到明确判定：写回记录并出队。</summary>
        private void ApplyReply(ReadRecord record, MesReply reply)
        {
            if (reply.Result == MesResult.Rec)
            {
                record.MesResult = MesResult.Rec;
                record.Status = ReadStatus.Acked;
                record.AckedAt = DateTime.Now;
                record.LastError = null;
                RecTotal++;
                _queue.Complete(record.Id);
                RaiseRecordUpdated(record);
                return;
            }

            ErrTotal++;

            if (_business.RetryOnReject)
            {
                FinishAttempt(record, LocCore.F("服务器拒绝：{0}", reply.RawText), MesResult.Err);
                return;
            }

            record.MesResult = MesResult.Err;
            record.Status = ReadStatus.Rejected;
            record.AckedAt = DateTime.Now;
            record.LastError = LocCore.F("服务器拒绝：{0}", reply.RawText);
            _queue.Complete(record.Id);
            RaiseRecordUpdated(record);

            // 收到 ERR 后到下一条出队前按配置节流（默认 1 秒）。
            // 12-21 日志实测：RetryOnReject=false 时这里立刻返回取下一队头，
            // 5.5 秒清空 2604 条积压后被服务端持续 FIN/RST；旧线正常节奏约每秒 1 条。
            WaitErrThrottle();
        }

        /// <summary>
        /// ERR 后的发送间隔（<see cref="MesSettings.ErrThrottleMs"/>，0 = 不节流）。
        /// 响应停止与诊断暂停，不让一次节流拖住退出/诊断切连接。
        /// </summary>
        private void WaitErrThrottle()
        {
            int waitMs = _mesCfg.ErrThrottleMs;
            if (waitMs <= 0) return;

            long deadline = Environment.TickCount + waitMs;
            while (_running && !_disposed && !_paused
                && unchecked(Environment.TickCount - deadline) < 0)
            {
                try { Thread.Sleep(50); } catch { }
            }
        }

        /// <summary>
        /// 这一发没有得到成功结果（没发出去 / 超时 / 拒绝后要重试）：
        /// 决定重发还是判死。<paramref name="finalResult"/> 是已经拿到的服务器判定
        /// （重试用尽时保留它，拒绝的记录最终仍是 Rejected 而不是 Failed）。
        /// </summary>
        private void FinishAttempt(ReadRecord record, string reason, MesResult finalResult)
        {
            record.LastError = reason;

            bool canRetry = _business.EnableResend
                && _queue.MarkFailedForRetry(record.Id, _business.ResendMaxTimes);

            if (canRetry)
            {
                RaiseRecordUpdated(record);
                WaitResendInterval();
                return;
            }

            // 重发用尽：判死并出队
            if (finalResult != MesResult.None) record.MesResult = finalResult;

            FailedTotal++;
            _queue.DropFailed(record.Id);

            if (finalResult == MesResult.Err)
            {
                record.Status = ReadStatus.Rejected;
                record.AckedAt = DateTime.Now;
            }

            RaiseRecordUpdated(record);
            RaiseWarning(LocCore.F("记录 {0}&{1} 上报失败（{2}），已重发 {3} 次仍无有效回复，放弃。",
                record.CarrierId, record.StationId, reason, record.ResendCount));
        }

        /// <summary>
        /// 等重发间隔。故意<b>不看</b>入队通知：队头这条没拿到结果之前后面的不能越过它，
        /// 被唤醒只会把同一条再发一遍，间隔就失去了意义。只响应"停止"。
        /// </summary>
        private void WaitResendInterval()
        {
            int waitMs = Math.Max(500, _business.ResendIntervalSeconds * 1000);
            long deadline = Environment.TickCount + waitMs;

            while (_running && unchecked(Environment.TickCount - deadline) < 0)
            {
                try { Thread.Sleep(200); } catch { }
            }
        }

        private void OnMesReply(object sender, MesReplyEventArgs e)
        {
            if (e == null || e.Reply == null) return;

            // 与在途记录无关的行（迟到的旧回包、别人的应答）：只进诊断，不参与判定
            MesReply reply = MesMessageCodec.ClassifyReply(e.RawLine, _mesCfg, _inFlight);
            if (reply == null) return;

            lock (_lock) { _reply = reply; }

            try { _replySignal.Set(); } catch { }
        }

        private void RaiseRecordUpdated(ReadRecord record)
        {
            EventHandler<ReadRecord> handler = RecordUpdated;
            if (handler == null) return;
            try { handler(this, record); }
            catch { }
        }

        private void RaiseWarning(string message)
        {
            EventHandler<string> handler = Warning;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }

        private void RaiseTrace(bool isSend, string text, string note, bool isResend, bool abnormal = false)
        {
            EventHandler<CommTraceEventArgs> handler = Trace;
            if (handler == null) return;

            CommTraceEventArgs e = new CommTraceEventArgs();
            e.IsSend = isSend;
            e.Channel = "MES";
            e.Raw = _encoding.GetBytes(text ?? "");
            e.Note = note;
            e.IsResend = isResend;
            e.IsAbnormal = abnormal;

            try { handler(this, e); }
            catch { }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();

            try { _replySignal.Dispose(); } catch { }
            try { _queueSignal.Dispose(); } catch { }
        }
    }
}
