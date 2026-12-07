using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// 待发队列（断线缓存 + 上报失败重发，Docs/02 FR-04.5/FR-04.6/FR-04.7）。
    ///
    /// <para>
    /// 【旧版怎么丢数据的】旧版"发不出去就丢了"（Docs/03 §4.3 注释）。
    /// 服务器断线期间读到的标签全部丢失，且没有任何提示——
    /// 现场第二天对账才发现少了几百件。
    /// 本类把发不出去的记录全部留在队列里，重连后按时间顺序补传（FR-04.6）。
    /// </para>
    ///
    /// <para>
    /// 【满了怎么办】默认上限 10,000 条，满了<b>丢最旧的</b>并记告警（FR-04.7）。
    /// 为什么丢最旧而不是丢最新：最新的记录代表"当前产线上的物料"，
    /// 现场更关心刚刚发生的事；最旧的记录即使补传上去，服务器业务上可能也已过期。
    /// 丢最旧与 <c>BoundedChannelFullMode.DropOldest</c> 的取舍一致（Docs/03 §4.3）。
    /// </para>
    ///
    /// <para>
    /// 【为什么不用 Channel&lt;T&gt;】<br/>
    /// 那个 API 在 net472 上要引 System.Threading.Channels 包，而且它不提供
    /// "按载体+工位找回来改状态"的能力——上报流程需要拿到在途记录、
    /// 收到 REC/ERR 后回写结果，所以需要一个可遍历、可查找的列表。
    /// </para>
    ///
    /// <para>
    /// 【线程模型】所有公开方法内部加锁。上报线程是<b>单消费者</b>，
    /// 保证同一时刻只有一个上报动作（顺序性，Docs/03 §6）。
    /// </para>
    /// </summary>
    public class PendingQueue : IDisposable
    {
        private readonly object _lock = new object();

        /// <summary>队列主体（按入队顺序，队头最旧）。</summary>
        private readonly List<ReadRecord> _items = new List<ReadRecord>(1024);

        private readonly int _maxPending;
        private readonly string _snapshotPath;
        private Timer _snapshotTimer;
        private volatile bool _disposed;

        /// <summary>累计因超上限被丢弃的记录数（界面必须显示，否则现场不知道丢了数据）。</summary>
        public long DroppedCount { get; private set; }

        /// <summary>累计入队 / 成功出队（已确认）数量。</summary>
        public long EnqueuedCount { get; private set; }
        public long CompletedCount { get; private set; }

        /// <summary>队列上限。</summary>
        public int MaxPending { get { return _maxPending; } }

        public string SnapshotPath { get { return _snapshotPath; } }

        public PendingQueue(int maxPending, string snapshotPath, int snapshotIntervalSeconds)
        {
            _maxPending = Math.Max(1, maxPending);
            _snapshotPath = snapshotPath;

            LoadSnapshot();

            if (!string.IsNullOrEmpty(_snapshotPath) && snapshotIntervalSeconds > 0)
            {
                int period = snapshotIntervalSeconds * 1000;
                _snapshotTimer = new Timer(OnSnapshotTick, null, period, period);
            }
        }

        /// <summary>当前队列深度（界面页脚"队列 N"）。</summary>
        public int Count
        {
            get { lock (_lock) { return _items.Count; } }
        }

        /// <summary>入队。超过上限时丢最旧并计 <see cref="DroppedCount"/>。</summary>
        public void Enqueue(ReadRecord record)
        {
            if (record == null) return;

            lock (_lock)
            {
                // 满了：丢最旧（队头），保留最新的现场状态
                while (_items.Count >= _maxPending)
                {
                    _items.RemoveAt(0);
                    DroppedCount++;
                }

                _items.Add(record);
                EnqueuedCount++;
            }
        }

        /// <summary>
        /// 取队头一条<b>不改状态</b>的副本引用（上报线程用）。
        /// 返回 null 表示队列空。
        /// </summary>
        public ReadRecord PeekHead()
        {
            lock (_lock)
            {
                return _items.Count == 0 ? null : _items[0];
            }
        }

        /// <summary>
        /// 取队头一条并标记为已发送（状态 Pending → Sent）。
        /// 返回 null 表示队列空。
        /// </summary>
        public ReadRecord DequeueForSend()
        {
            lock (_lock)
            {
                if (_items.Count == 0) return null;

                ReadRecord r = _items[0];
                r.Status = ReadStatus.Sent;
                return r;
            }
        }

        /// <summary>
        /// 上报成功（收到 REC/ERR），从队列移除。
        /// </summary>
        public bool Complete(long recordId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (_items[i].Id == recordId)
                    {
                        _items.RemoveAt(i);
                        CompletedCount++;
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// 上报失败：重发次数 +1，并保持/回退为 Pending 以便下次重试。
        /// </summary>
        /// <returns>true = 还能重发；false = 次数已用尽（已标记 Failed，调用方应移除）</returns>
        public bool MarkFailedForRetry(long recordId, int maxResendTimes)
        {
            lock (_lock)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    ReadRecord r = _items[i];
                    if (r.Id != recordId) continue;

                    r.ResendCount++;
                    if (r.ResendCount > maxResendTimes)
                    {
                        r.Status = ReadStatus.Failed;
                        return false;
                    }

                    r.Status = ReadStatus.Pending;
                    return true;
                }
                return false;
            }
        }

        /// <summary>把某条记录标记为最终失败并移除（重发用尽）。</summary>
        public void DropFailed(long recordId)
        {
            lock (_lock)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (_items[i].Id == recordId)
                    {
                        _items[i].Status = ReadStatus.Failed;
                        _items.RemoveAt(i);
                        return;
                    }
                }
            }
        }

        /// <summary>取当前所有记录的快照（界面/导出用，返回副本列表）。</summary>
        public List<ReadRecord> Snapshot()
        {
            lock (_lock)
            {
                return new List<ReadRecord>(_items);
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _items.Clear();
            }
            SaveSnapshot();
        }

        private void OnSnapshotTick(object state)
        {
            if (_disposed) return;
            SaveSnapshot();
        }

        /// <summary>写快照（异常静默）。</summary>
        public void SaveSnapshot()
        {
            if (string.IsNullOrEmpty(_snapshotPath)) return;

            try
            {
                List<ReadRecord> copy;
                lock (_lock)
                {
                    copy = new List<ReadRecord>(_items);
                }

                // 只存必要字段（用轻量 DTO 避免序列化整个实体带来兼容负担）。
                // 报文原文也存：模板以后改了，重启后补发的仍然是当初那一条（与服务器对账时口径一致）
                List<PendingItemDto> dtos = new List<PendingItemDto>(copy.Count);
                for (int i = 0; i < copy.Count; i++)
                {
                    ReadRecord r = copy[i];
                    PendingItemDto d = new PendingItemDto();
                    d.Id = r.Id;
                    d.CarrierId = r.CarrierId;
                    d.StationId = r.StationId;
                    d.StationName = r.StationName;
                    d.ReaderId = r.ReaderId;
                    d.ReaderName = r.ReaderName;
                    d.Antenna = r.Antenna;
                    d.ReadAt = r.ReadAt;
                    d.Direction = (int)r.Direction;
                    d.RawEpc = r.RawEpc;
                    d.RssiDbm = r.RssiDbm;
                    d.ResendCount = r.ResendCount;
                    d.Sequence = r.Sequence;
                    d.LastError = r.LastError;
                    d.MessageText = r.MessageText;
                    dtos.Add(d);
                }

                string dir = Path.GetDirectoryName(_snapshotPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(dtos);
                string tmp = _snapshotPath + ".tmp";
                File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));

                if (File.Exists(_snapshotPath)) File.Delete(_snapshotPath);
                File.Move(tmp, _snapshotPath);
            }
            catch { }
        }

        private void LoadSnapshot()
        {
            if (string.IsNullOrEmpty(_snapshotPath) || !File.Exists(_snapshotPath)) return;

            try
            {
                string json = File.ReadAllText(_snapshotPath, System.Text.Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;

                List<PendingItemDto> dtos = JsonSerializer.Deserialize<List<PendingItemDto>>(json);
                if (dtos == null) return;

                lock (_lock)
                {
                    for (int i = 0; i < dtos.Count; i++)
                    {
                        PendingItemDto d = dtos[i];
                        if (d == null || string.IsNullOrEmpty(d.CarrierId)) continue;

                        ReadRecord r = new ReadRecord();
                        r.Id = d.Id;
                        r.CarrierId = d.CarrierId;
                        r.StationId = d.StationId;
                        r.StationName = d.StationName;
                        r.ReaderId = d.ReaderId;
                        r.ReaderName = d.ReaderName;
                        r.Antenna = d.Antenna;
                        r.ReadAt = d.ReadAt;
                        r.Direction = (ReadDirection)d.Direction;
                        r.RawEpc = d.RawEpc;
                        r.RssiDbm = d.RssiDbm;
                        r.ResendCount = d.ResendCount;
                        r.Sequence = d.Sequence;
                        r.LastError = d.LastError;
                        r.MessageText = d.MessageText;
                        r.MesResult = MesResult.None;
                        // 恢复时一律回到 Pending：上次进程退出时可能在途，
                        // 不能假设服务器收到了（宁可重发一次，也不能丢）
                        r.Status = ReadStatus.Pending;
                        _items.Add(r);
                    }
                }
            }
            catch
            {
                // 快照坏了当空队列——最多丢一批未上报记录，比启动失败好
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { if (_snapshotTimer != null) _snapshotTimer.Dispose(); } catch { }
            _snapshotTimer = null;

            SaveSnapshot();
        }

        /// <summary>快照 DTO（落盘格式，字段名就是 JSON 键名）。</summary>
        private class PendingItemDto
        {
            public long Id { get; set; }
            public string CarrierId { get; set; }
            public string StationId { get; set; }
            public string StationName { get; set; }
            public string ReaderId { get; set; }
            public string ReaderName { get; set; }
            public int Antenna { get; set; }
            public DateTime ReadAt { get; set; }
            public int Direction { get; set; }
            public string RawEpc { get; set; }
            public int? RssiDbm { get; set; }
            public int ResendCount { get; set; }
            public long Sequence { get; set; }
            public string LastError { get; set; }
            public string MessageText { get; set; }
        }
    }
}
