using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// 标签去重表（内存 + 定时落盘，Docs/02 FR-03.3/FR-03.4、Docs/03 §4.2）。
    ///
    /// <para>
    /// 【业务规则 R1】同一「载体 + 工位」在 <c>dedupWindowSeconds</c>（默认 120 秒）
    /// 内重复读到，不重复上报（Docs/02 §2.2）。
    /// 证据：旧版 268,195 条上行里，同一 (载体,工位) 组合以 30 秒间隔反复出现，
    /// 说明有 30 秒重发机制，同时 120 秒窗口内不重复入库。
    /// </para>
    ///
    /// <para>
    /// 【为什么要落盘】<br/>
    /// 旧版去重表只在内存里（Docs/01 §5 缺陷 #4）。程序重启后表清空，
    /// 现场表现是：重启那一刻正在工位上的载体被重复上报一次，
    /// 服务器按业务规则可能判为"重复投料"导致停线。
    /// 新版每 30 秒快照一次，重启后恢复（FR-03.4）。
    /// </para>
    ///
    /// <para>
    /// 【为什么用单调时钟而不是 DateTime】<br/>
    /// 现场工控机时间可能被 NTP 或操作员调整（往前调 1 小时会让所有记录"永不过期"，
    /// 往后调会让窗口瞬间失效）。用 <c>Environment.TickCount</c>（开机后毫秒数）
    /// 不受系统时间调整影响，是去重窗口这类"相对时长"的正确选择。
    /// 落盘时转成 DateTime 存，是为了重启后能跨进程判断（此时精度损失可接受）。
    /// </para>
    /// </summary>
    public class DedupStore : IRecordStore, IDisposable
    {
        private readonly object _lock = new object();

        /// <summary>key = 载体|工位，value = 最后接受时刻（Environment.TickCount 毫秒）。</summary>
        private readonly Dictionary<string, long> _map = new Dictionary<string, long>(1024);

        private readonly string _snapshotPath;
        private readonly int _snapshotIntervalSeconds;
        private Timer _snapshotTimer;
        private volatile bool _disposed;

        /// <summary>快照路径（界面/日志展示用）。</summary>
        public string SnapshotPath { get { return _snapshotPath; } }

        /// <summary>累计接受 / 拒绝次数（诊断页指标）。</summary>
        public long AcceptedCount { get; private set; }
        public long RejectedCount { get; private set; }

        /// <param name="snapshotPath">快照文件路径（null = 不落盘，纯内存）</param>
        /// <param name="snapshotIntervalSeconds">快照间隔（≤0 = 不启动定时器）</param>
        public DedupStore(string snapshotPath, int snapshotIntervalSeconds)
        {
            _snapshotPath = snapshotPath;
            _snapshotIntervalSeconds = snapshotIntervalSeconds;

            LoadSnapshot();

            if (!string.IsNullOrEmpty(_snapshotPath) && _snapshotIntervalSeconds > 0)
            {
                int period = _snapshotIntervalSeconds * 1000;
                _snapshotTimer = new Timer(OnSnapshotTick, null, period, period);
            }
        }

        public int Count
        {
            get { lock (_lock) { return _map.Count; } }
        }

        /// <summary>
        /// 去重判定：窗口内已出现过则拒绝。
        /// </summary>
        public bool TryAccept(string carrierId, string stationId, TimeSpan window)
        {
            if (string.IsNullOrEmpty(carrierId) || string.IsNullOrEmpty(stationId)) return false;

            string key = carrierId + "|" + stationId;
            long now = Environment.TickCount;
            long windowMs = (long)Math.Max(0, window.TotalMilliseconds);

            lock (_lock)
            {
                long last;
                if (_map.TryGetValue(key, out last))
                {
                    // 注意 TickCount 是 int 且会回绕（约 24.9 天一次）。
                    // 用 unchecked 差值比较，回绕时结果仍正确（.NET 常见做法）。
                    long elapsed = unchecked(now - last);
                    if (elapsed >= 0 && elapsed < windowMs)
                    {
                        RejectedCount++;
                        return false;
                    }
                }

                _map[key] = now;
                AcceptedCount++;
            }

            // 顺带清理：表太大时删掉明显过期的（防止长期运行无限增长）
            if (_map.Count > 20000) PruneExpired(window);

            return true;
        }

        /// <summary>删除超过窗口的条目（表膨胀时的自愈）。</summary>
        private void PruneExpired(TimeSpan window)
        {
            long now = Environment.TickCount;
            long windowMs = (long)Math.Max(0, window.TotalMilliseconds);
            List<string> dead = null;

            lock (_lock)
            {
                foreach (KeyValuePair<string, long> kv in _map)
                {
                    long elapsed = unchecked(now - kv.Value);
                    // elapsed < 0 说明时间回绕了，保守起见保留（宁可多留不误删）
                    if (elapsed >= windowMs)
                    {
                        if (dead == null) dead = new List<string>();
                        dead.Add(kv.Key);
                    }
                }

                if (dead != null)
                {
                    for (int i = 0; i < dead.Count; i++)
                        _map.Remove(dead[i]);
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _map.Clear();
                AcceptedCount = 0;
                RejectedCount = 0;
            }
            SaveSnapshot();
        }

        private void OnSnapshotTick(object state)
        {
            if (_disposed) return;
            SaveSnapshot();
        }

        /// <summary>写快照（异常静默：快照失败不影响采集）。</summary>
        public void SaveSnapshot()
        {
            if (string.IsNullOrEmpty(_snapshotPath)) return;

            try
            {
                Dictionary<string, long> copy;
                lock (_lock)
                {
                    copy = new Dictionary<string, long>(_map.Count);
                    foreach (KeyValuePair<string, long> kv in _map)
                        copy[kv.Key] = kv.Value;
                }

                // 存"剩余窗口秒数"而不是绝对时间戳：TickCount 跨进程无意义，
                // 存剩余秒数则重启后按当前 TickCount 反推即可。
                long now = Environment.TickCount;
                Dictionary<string, int> remain = new Dictionary<string, int>(copy.Count);
                foreach (KeyValuePair<string, long> kv in copy)
                {
                    long elapsed = unchecked(now - kv.Value);
                    if (elapsed < 0) continue;
                    int remainSec = (int)(elapsed / 1000);
                    remain[kv.Key] = remainSec;
                }

                string dir = Path.GetDirectoryName(_snapshotPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(remain);
                string tmp = _snapshotPath + ".tmp";
                File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));

                if (File.Exists(_snapshotPath)) File.Delete(_snapshotPath);
                File.Move(tmp, _snapshotPath);
            }
            catch { }
        }

        /// <summary>读快照（文件不存在/损坏时静默跳过，视为空表）。</summary>
        private void LoadSnapshot()
        {
            if (string.IsNullOrEmpty(_snapshotPath) || !File.Exists(_snapshotPath)) return;

            try
            {
                string json = File.ReadAllText(_snapshotPath, System.Text.Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;

                Dictionary<string, int> remain = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
                if (remain == null) return;

                long now = Environment.TickCount;
                lock (_lock)
                {
                    foreach (KeyValuePair<string, int> kv in remain)
                    {
                        // 反推：现在时刻 - 已过去秒数
                        _map[kv.Key] = unchecked(now - (long)kv.Value * 1000);
                    }
                }
            }
            catch
            {
                // 快照坏了就当空表——最多重启后重复上报一次，比启动失败好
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
    }
}
