using System;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Storage;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 上报调度器：消费待发队列 → 发 MES → 处理 REC/ERR → 失败重发。
    ///
    /// <para>
    /// 【单消费者，保证顺序】Docs/03 §6：上报只用一个后台线程，
    /// 保证"同一批记录按读取顺序发出"。多线程并发上报会让服务器的
    /// 业务判定顺序与现场实际顺序不一致（服务器可能按到达顺序做工艺校验）。
    /// </para>
    ///
    /// <para>
    /// 【发送-等待-判定 的完整链路】<br/>
    /// ① 从队列取队头（状态 → Sent）<br/>
    /// ② 拼报文（legacy / extended）<br/>
    /// ③ 发出，等服务器回包（超时 = <c>mes.sendTimeoutMs</c>）<br/>
    /// ④ 收到 REC → Acked，从队列移除<br/>
    /// ⑤ 收到 ERR → Rejected，从队列移除（ERR 是明确答复，重发无意义）<br/>
    /// ⑥ 超时/发送失败 → 重发次数 +1，回 Pending；用尽 → Failed 并移除
    /// </para>
    ///
    /// <para>
    /// 【为什么"收到 ERR 不重发"】<br/>
    /// 旧版实测 11.3% 的 ERR（Docs/04 §3.1），是服务器<b>业务判定异常</b>
    /// （比如"这个载体不该出现在这个工位"）。重发只会再收到一次 ERR，
    /// 而且会让现场以为"重发能解决"，掩盖真正的工艺问题。
    /// 正确做法是把它作为结果记录下来，让人去看。
    /// </para>
    ///
    /// <para>
    /// 【回包匹配为什么要严格三要素】见 <see cref="MesReply.Matches"/> 注释：
    /// 服务器异步回包 + 重发机制会产生"迟到的旧回包"，只比载体+工位会误判。
    /// </para>
    /// </summary>
    public class ResendScheduler : IDisposable
    {
        private readonly IMesClient _mes;
        private readonly PendingQueue _queue;
        private readonly BusinessSettings _business;
        private readonly MesSettings _mesCfg;
        private readonly Func<long> _sequenceGenerator;

        private readonly object _lock = new object();
        private readonly Dictionary<string, MesReply> _pendingReplies = new Dictionary<string, MesReply>();
        private readonly AutoResetEvent _replySignal = new AutoResetEvent(false);
        private readonly AutoResetEvent _queueSignal = new AutoResetEvent(false);

        private Thread _thread;
        private volatile bool _running;
        private volatile bool _disposed;

        /// <summary>统计：发送总数 / REC / ERR / 超时 / 最终失败。</summary>
        public long SentTotal { get; private set; }
        public long RecTotal { get; private set; }
        public long ErrTotal { get; private set; }
        public long TimeoutTotal { get; private set; }
        public long FailedTotal { get; private set; }

        /// <summary>记录状态变化（界面流水/统计用）。后台线程触发。</summary>
        public event EventHandler<ReadRecord> RecordUpdated;

        /// <summary>告警（重发用尽等）。</summary>
        public event EventHandler<string> Warning;

        /// <summary>MES 收发报文通知（诊断页）。</summary>
        public event EventHandler<CommTraceEventArgs> Trace;

        public ResendScheduler(IMesClient mes, PendingQueue queue, BusinessSettings business,
            MesSettings mesCfg, Func<long> sequenceGenerator)
        {
            if (queue == null) throw new ArgumentNullException(nameof(queue));

            _mes = mes;
            _queue = queue;
            _business = business ?? new BusinessSettings();
            _mesCfg = mesCfg ?? new MesSettings();
            _sequenceGenerator = sequenceGenerator ?? (() => DateTime.Now.Ticks);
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
                        // 队列空：等新记录或 1 秒超时（超时是为了周期性检查重发）
                        _queueSignal.WaitOne(1000);
                        CheckDueResend();
                        continue;
                    }

                    SendOne(head);
                }
                catch (Exception ex)
                {
                    RaiseWarning("上报线程异常：" + ex.Message);
                    try { Thread.Sleep(500); } catch { }
                }
            }
        }

        /// <summary>
        /// 发一条并等待判定。
        /// </summary>
        private void SendOne(ReadRecord record)
        {
            if (_mes == null)
            {
                // 没配服务器：记录留在队列里（断线缓存语义），不丢
                try { _queueSignal.WaitOne(2000); } catch { }
                return;
            }

            if (!_mes.IsConnected && !_mes.EnsureConnected())
            {
                // 服务器断开：记录留在队列里，等重连后补传（FR-04.6）
                try { _queueSignal.WaitOne(1000); } catch { }
                return;
            }

            // 标记为在途
            ReadRecord inFlight = _queue.DequeueForSend();
            if (inFlight == null) return;

            string line = BuildLine(inFlight);
            string key = ReplyKey(inFlight.CarrierId, inFlight.StationId, inFlight.HasResendSuffix);

            // 清掉可能残留的旧回包（同 key 的上一次尝试）
            lock (_lock) { _pendingReplies.Remove(key); }
            _replySignal.Reset();

            RaiseTrace(true, line, "上报 " + inFlight.CarrierId + "&" + inFlight.StationId);

            if (!_mes.SendLine(line))
            {
                // 发送失败：算一次失败，进重发流程
                TimeoutTotal++;
                HandleSendFailure(inFlight, "发送失败：" + _mes.LastError);
                return;
            }

            SentTotal++;

            // 等回包（或超时）
            int timeout = Math.Max(500, _mesCfg.SendTimeoutMs);
            bool got = _replySignal.WaitOne(timeout);

            MesReply reply = null;
            if (got)
            {
                lock (_lock)
                {
                    if (_pendingReplies.TryGetValue(key, out reply))
                        _pendingReplies.Remove(key);
                }
            }

            if (reply == null)
            {
                TimeoutTotal++;
                HandleSendFailure(inFlight, "等待服务器回复超时（" + timeout + "ms）");
                return;
            }

            // 收到明确判定
            ApplyReply(inFlight, reply);
        }

        /// <summary>把服务器的 REC/ERR 写回记录并出队。</summary>
        private void ApplyReply(ReadRecord record, MesReply reply)
        {
            record.MesResult = reply.Result;
            record.AckedAt = DateTime.Now;

            if (reply.Result == MesResult.Rec)
            {
                record.Status = ReadStatus.Acked;
                RecTotal++;
            }
            else
            {
                record.Status = ReadStatus.Rejected;
                ErrTotal++;
            }

            _queue.Complete(record.Id);
            RaiseRecordUpdated(record);
        }

        /// <summary>发送失败/超时：决定重发还是判死。</summary>
        private void HandleSendFailure(ReadRecord record, string reason)
        {
            bool canRetry = _business.EnableResend
                && _queue.MarkFailedForRetry(record.Id, _business.ResendMaxTimes);

            if (canRetry)
            {
                RaiseRecordUpdated(record);
                // 等重发间隔（但不超过 5 秒就轮询一次，便于及时响应其他记录）
                int waitMs = Math.Max(500, _business.ResendIntervalSeconds * 1000);
                long deadline = Environment.TickCount + waitMs;
                while (_running && unchecked(Environment.TickCount - deadline) < 0)
                {
                    if (_queueSignal.WaitOne(500)) break;
                }
                return;
            }

            // 重发用尽：判死并移除
            FailedTotal++;
            _queue.DropFailed(record.Id);
            RaiseRecordUpdated(record);
            RaiseWarning("记录 " + record.CarrierId + "&" + record.StationId
                + " 上报失败（" + reason + "），已重发 " + record.ResendCount + " 次仍无有效回复，放弃。");
        }

        /// <summary>
        /// 周期性检查"到了重发时间"的记录并重发。
        /// 主要处理"设备在途但没等到回包"的情况（SendOne 里已经处理了同步等待）。
        /// </summary>
        private void CheckDueResend()
        {
            if (!_business.EnableResend) return;

            TimeSpan interval = TimeSpan.FromSeconds(Math.Max(1, _business.ResendIntervalSeconds));
            List<ReadRecord> due = _queue.TakeDueForResend(interval, _business.ResendMaxTimes);
            if (due == null || due.Count == 0) return;

            // 一次只处理一条，避免长时间占住循环（下个周期继续）
            ReadRecord r = due[0];
            if (r == null) return;

            string line = BuildLine(r);
            RaiseTrace(true, line, "重发 " + r.CarrierId + "&" + r.StationId);

            if (_mes == null || !_mes.SendLine(line))
            {
                HandleSendFailure(r, "重发失败");
            }
        }

        /// <summary>拼上行报文（legacy / extended 两种模式）。</summary>
        private string BuildLine(ReadRecord record)
        {
            string ending = string.IsNullOrEmpty(_mesCfg.LineEnding)
                ? MesMessageCodec.DefaultLineEnding
                : _mesCfg.LineEnding;

            if (_mesCfg.IsExtended)
            {
                return MesMessageCodec.BuildExtendedUpLine(
                    record.CarrierId, record.StationId, record.HasResendSuffix,
                    record.ReadAt, record.ReaderId, record.Antenna,
                    _sequenceGenerator(), ending);
            }

            return MesMessageCodec.BuildUpLine(record.CarrierId, record.StationId, record.HasResendSuffix, ending);
        }

        private void OnMesReply(object sender, MesReplyEventArgs e)
        {
            if (e == null) return;

            RaiseTrace(false, e.RawLine,
                e.Reply == null ? "未识别回包" : ("服务器回复 " + e.Reply.Result),
                e.Reply == null);

            if (e.Reply == null) return;    // 认不出的行只记诊断，不影响判定

            string key = ReplyKey(e.Reply.CarrierId, e.Reply.StationId, e.Reply.IsResend);

            lock (_lock)
            {
                _pendingReplies[key] = e.Reply;
            }

            try { _replySignal.Set(); } catch { }
        }

        private static string ReplyKey(string carrierId, string stationId, bool resend)
        {
            return (carrierId ?? "") + "|" + (stationId ?? "") + "|" + (resend ? "1" : "0");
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

        private void RaiseTrace(bool isSend, string text, string note, bool abnormal = false)
        {
            EventHandler<CommTraceEventArgs> handler = Trace;
            if (handler == null) return;

            CommTraceEventArgs e = new CommTraceEventArgs();
            e.IsSend = isSend;
            e.Channel = "MES";
            e.Raw = System.Text.Encoding.ASCII.GetBytes(text ?? "");
            e.Note = note;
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
