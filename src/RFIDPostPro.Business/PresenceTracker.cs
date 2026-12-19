using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Business
{
    /// <summary>一个「载体 + 工位」的在场状态。</summary>
    public sealed class PresenceState
    {
        public string CarrierId { get; set; }
        public string StationId { get; set; }

        /// <summary>最近一次读到的标签（生成"离开"记录时要带上原始数据）。</summary>
        public TagReply LastTag { get; set; }

        /// <summary>最近一次读到它的设备（"离开"记录需要来源设备与天线）。</summary>
        public ReaderConfig Reader { get; set; }

        public long FirstSeenTick { get; set; }
        public long LastSeenTick { get; set; }

        /// <summary>上一次上报的时刻（0 = 没报过）。</summary>
        public long LastReportTick { get; set; }

        /// <summary>本轮在场期间连续读到的次数（稳定确认用）。</summary>
        public int Streak { get; set; }

        /// <summary>当前是否在场。</summary>
        public bool Present { get; set; }

        /// <summary>是否上报过（进入事件）。</summary>
        public bool EverReported { get; set; }
    }

    /// <summary>
    /// 在场跟踪与上报判定：同一个「载体 + 工位」被反复读到时，决定哪一次产生过账记录。
    ///
    /// <para>
    /// 【五种上报策略】
    /// <list type="bullet">
    /// <item><b>时间窗</b>：纯去重——窗口内不重复，窗口过后再报（旧版口径，不看离开）。
    ///   这一种走 <see cref="IRecordStore"/>（带落盘），不经过本类。</item>
    /// <item><b>进入事件</b>：进入天线上报一次，在场期间不重复，离开后再进立即再报。</item>
    /// <item><b>周期重报</b>：在场期间每隔 N 秒重复上报一次（载体一直停在那也要让 MES 知道）。</item>
    /// <item><b>稳定确认</b>：连续读到 N 次才算真正进入（防误读、防串读），之后同进入事件。</item>
    /// <item><b>进出事件</b>：进入报一条 IN，离开报一条 OUT（由 <see cref="Sweep"/> 产生）。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 【为什么用单调时钟】现场工控机时间可能被 NTP 或操作员调整，
    /// 用 <c>Environment.TickCount</c> 不受系统时间调整影响；差值用 unchecked 计算，
    /// 计数器约 24.9 天回绕一次时结果仍正确。
    /// </para>
    ///
    /// <para>
    /// 【状态在内存里】程序重启后在场状态清空——正在工位上的载体会被再报一次"进入"。
    /// 时间窗模式没有这个问题（去重表落盘），对重复上报敏感的现场用时间窗。
    /// </para>
    /// </summary>
    public sealed class PresenceTracker
    {
        private readonly BusinessSettings _settings;
        private readonly object _lock = new object();
        private readonly Dictionary<string, PresenceState> _states = new Dictionary<string, PresenceState>(1024);

        public PresenceTracker(BusinessSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _settings = settings;
        }

        /// <summary>当前跟踪的「载体 + 工位」数量。</summary>
        public int Count
        {
            get { lock (_lock) { return _states.Count; } }
        }

        /// <summary>
        /// 读到一次标签，问：这次要不要上报？
        /// 返回要上报时，通过 <paramref name="state"/> 把状态交回，调用方在真正生成记录后
        /// 调 <see cref="MarkReported"/>。
        /// </summary>
        /// <param name="carrierId">载体号</param>
        /// <param name="stationId">工位号</param>
        /// <param name="tag">本次读到的标签</param>
        /// <param name="reader">来源设备</param>
        /// <param name="now">当前时刻（Environment.TickCount）</param>
        /// <param name="state">这个「载体 + 工位」的状态</param>
        public bool ShouldReport(string carrierId, string stationId, TagReply tag, ReaderConfig reader,
            long now, out PresenceState state)
        {
            int leaveMs = (int)_settings.LeaveTimeout.TotalMilliseconds;
            int repeatMs = _settings.RepeatIntervalSeconds * 1000;
            ReportMode mode = _settings.ReportModeValue;

            lock (_lock)
            {
                state = GetOrCreate(carrierId, stationId);

                // 距上次读到已超过"离开判定"时间，说明它离开过又回来了
                bool reentered = !state.Present || Elapsed(state.LastSeenTick, now) >= leaveMs;

                if (reentered) state.Streak = 1;
                else state.Streak++;

                state.Present = true;
                state.LastSeenTick = now;
                state.LastTag = tag;
                state.Reader = reader;
                if (state.FirstSeenTick == 0 || reentered) state.FirstSeenTick = now;

                switch (mode)
                {
                    case Domain.Configuration.ReportMode.Periodic:
                        return !state.EverReported || reentered || Elapsed(state.LastReportTick, now) >= repeatMs;

                    case Domain.Configuration.ReportMode.Stable:
                        if (state.Streak < Math.Max(1, _settings.ConfirmCount)) return false;
                        return !state.EverReported || reentered;

                    default:
                        // 进入事件、进出事件：进入时报一次，在场期间不重复
                        return !state.EverReported || reentered;
                }
            }
        }

        /// <summary>真正生成了记录之后调用，记下上报时刻。</summary>
        public void MarkReported(PresenceState state, long now)
        {
            if (state == null) return;

            lock (_lock)
            {
                state.LastReportTick = now;
                state.EverReported = true;
            }
        }

        /// <summary>
        /// 周期扫描（每秒一次）：把超过"离开判定"时间没再读到的标记为离开，
        /// 进出事件模式下把"刚离开"的那些返回去生成 OUT 记录；顺手清理久未出现的条目。
        /// </summary>
        /// <param name="now">当前时刻（Environment.TickCount）</param>
        public List<PresenceState> Sweep(long now)
        {
            List<PresenceState> leaving = null;
            int leaveMs = (int)_settings.LeaveTimeout.TotalMilliseconds;
            bool reportLeave = _settings.ReportModeValue == Domain.Configuration.ReportMode.EnterLeave;

            // 不在场且这么久没再出现的条目可以删了：取"离开判定"与"去重窗口"里较大的 4 倍
            int keepMs = Math.Max(leaveMs, _settings.DedupWindowSeconds * 1000) * 4;

            lock (_lock)
            {
                List<string> dead = null;

                foreach (KeyValuePair<string, PresenceState> pair in _states)
                {
                    PresenceState state = pair.Value;

                    if (state.Present && Elapsed(state.LastSeenTick, now) >= leaveMs)
                    {
                        state.Present = false;
                        state.Streak = 0;

                        if (reportLeave && state.EverReported)
                        {
                            if (leaving == null) leaving = new List<PresenceState>();
                            leaving.Add(state);
                        }
                    }

                    if (!state.Present && Elapsed(state.LastSeenTick, now) >= keepMs)
                    {
                        if (dead == null) dead = new List<string>();
                        dead.Add(pair.Key);
                    }
                }

                if (dead != null)
                {
                    for (int i = 0; i < dead.Count; i++) _states.Remove(dead[i]);
                }
            }

            return leaving ?? new List<PresenceState>();
        }

        /// <summary>清空全部在场状态（清空去重表时一并清）。</summary>
        public void Clear()
        {
            lock (_lock) { _states.Clear(); }
        }

        private PresenceState GetOrCreate(string carrierId, string stationId)
        {
            PresenceState state;
            string key = carrierId + "|" + stationId;

            if (_states.TryGetValue(key, out state)) return state;

            state = new PresenceState();
            state.CarrierId = carrierId;
            state.StationId = stationId;
            _states[key] = state;
            return state;
        }

        /// <summary>两个时刻相差的毫秒数（计数器回绕时仍正确；从未发生过返回"很久"）。</summary>
        private static int Elapsed(long since, long now)
        {
            if (since == 0) return int.MaxValue;
            return unchecked((int)(now - since));
        }
    }

    /// <summary>
    /// 工艺路线校验：载体必须按 <see cref="BusinessSettings.RouteStations"/> 的顺序经过工位。
    ///
    /// <para>
    /// 【默认关闭】防跳站通常由 MES 负责（MES 掌握完整的工艺路线与工单状态）。
    /// 上位机这道是"预校验"：在脏数据发出去之前拦下来，或只是提前告警。
    /// </para>
    /// <para>
    /// 【怎么判】记住每个载体上一次过账的工位在路线里的位置，本次必须是它的下一站。
    /// 同一站重复出现（载体离开后又回来）不算违规；不在路线里的工位不校验。
    /// </para>
    /// </summary>
    public sealed class RouteChecker
    {
        private readonly string[] _route;
        private readonly object _lock = new object();
        private readonly Dictionary<string, int> _lastIndex = new Dictionary<string, int>(4096);

        /// <summary>跟踪的载体数量上限（防无限增长；一个厂的载体也就几千个）。</summary>
        private const int MaxCarriers = 50000;

        public RouteChecker(string[] route)
        {
            _route = route ?? new string[0];
        }

        /// <summary>路线是否为空（空 = 不校验）。</summary>
        public bool IsEmpty
        {
            get { return _route.Length == 0; }
        }

        /// <summary>
        /// 本次经过是否合规。<paramref name="violation"/> 返回违规说明（合规时为 null）。
        /// </summary>
        public bool Allow(string carrierId, string stationId, out string violation)
        {
            violation = null;

            int index = IndexOf(stationId);
            if (index < 0) return true;        // 不在路线里的工位不校验

            lock (_lock)
            {
                int last;
                if (!_lastIndex.TryGetValue(carrierId, out last)) return true;   // 第一次见到这个载体

                if (index == last) return true;                                   // 同一站再次出现

                if (index == last + 1) return true;

                violation = index <= last
                    ? LocCore.F("载体 {0} 从「{1}」倒退到「{2}」", carrierId, _route[last], stationId)
                    : LocCore.F("载体 {0} 应从「{1}」进入下一站「{2}」，实际到了「{3}」（跳过 {4} 站）",
                        carrierId, _route[last], _route[last + 1], stationId, index - last - 1);
                return false;
            }
        }

        /// <summary>记录一次成功的经过（生成记录之后调）。</summary>
        public void Record(string carrierId, string stationId)
        {
            int index = IndexOf(stationId);
            if (index < 0) return;

            lock (_lock)
            {
                if (_lastIndex.Count >= MaxCarriers && !_lastIndex.ContainsKey(carrierId)) _lastIndex.Clear();
                _lastIndex[carrierId] = index;
            }
        }

        /// <summary>清空（清空去重表时一并清）。</summary>
        public void Clear()
        {
            lock (_lock) { _lastIndex.Clear(); }
        }

        private int IndexOf(string stationId)
        {
            for (int i = 0; i < _route.Length; i++)
            {
                if (string.Equals(_route[i], stationId, StringComparison.Ordinal)) return i;
            }
            return -1;
        }
    }

    /// <summary>
    /// 标签过滤：信号门限、前缀白名单 / 黑名单。
    ///
    /// <para>
    /// 【为什么要前缀过滤】现场经常有邻线标签、产品标签、测试标签被串读到。
    /// 这些标签解析不出载体号或者不该过账，如果每读一次记一条 Error，
    /// 日志很快被淹掉，真正的故障反而看不见。所以这里只计数，不记 Error。
    /// </para>
    /// </summary>
    public sealed class TagFilter
    {
        private readonly int _rssiMin;
        private readonly string[] _allow;
        private readonly string[] _ignore;

        public TagFilter(BusinessSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            _rssiMin = settings.RssiMinDbm;
            _allow = Normalize(SettingEnums.ParseList(settings.EpcPrefixes));
            _ignore = Normalize(SettingEnums.ParseList(settings.EpcIgnorePrefixes));
        }

        /// <summary>
        /// 这张标签是否应该丢弃。返回原因（null = 通过）。
        /// </summary>
        /// <param name="epc">标签原始数据（十六进制文本）</param>
        /// <param name="rssiDbm">信号强度（<see cref="TagReply.RssiUnknown"/> = 没有）</param>
        public string Reject(string epc, int rssiDbm)
        {
            if (string.IsNullOrEmpty(epc)) return LocCore.T("标签数据为空");

            string hex = epc.Trim().ToUpperInvariant();

            if (_rssiMin < 0 && rssiDbm != TagReply.RssiUnknown && rssiDbm < _rssiMin)
                return LocCore.F("信号 {0} dBm 弱于门限 {1} dBm", rssiDbm, _rssiMin);

            if (StartsWithAny(hex, _ignore)) return LocCore.T("命中忽略前缀");

            if (_allow.Length > 0 && !StartsWithAny(hex, _allow)) return LocCore.T("不在允许的前缀内");

            return null;
        }

        private static string[] Normalize(string[] prefixes)
        {
            string[] result = new string[prefixes.Length];
            for (int i = 0; i < prefixes.Length; i++)
            {
                string p = prefixes[i].Trim().Replace(" ", string.Empty).ToUpperInvariant();
                // 允许写成 "0xE200"（JSON 里顺手带前缀），存的时候统一去掉
                result[i] = p.StartsWith("0X", StringComparison.Ordinal) ? p.Substring(2) : p;
            }
            return result;
        }

        private static bool StartsWithAny(string text, string[] prefixes)
        {
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (prefixes[i].Length > 0 && text.StartsWith(prefixes[i], StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
