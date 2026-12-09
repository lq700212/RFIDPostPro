using System;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Business
{
    /// <summary>一张标签在管道里被丢弃的原因（诊断页展示，让人知道标签去了哪）。</summary>
    public enum TagSkipStage
    {
        /// <summary>天线没有映射工位（或该天线未启用）。</summary>
        Unmapped = 0,

        /// <summary>被前缀 / 信号强度规则过滤。</summary>
        Filtered = 1,

        /// <summary>解析不出载体号。</summary>
        ParseFailure = 2,

        /// <summary>工艺路线校验拦截。</summary>
        RouteBlocked = 3,

        /// <summary>上报策略判定本次不需要重复上报（时间窗、在场、稳定确认未满）。</summary>
        Duplicate = 4,

        /// <summary>该读点配置为"只采集、不上报"（如缓存位），标签被有意丢弃。</summary>
        Suppressed = 5
    }

    /// <summary>标签被丢弃的通知（诊断页）。</summary>
    public class TagSkippedEventArgs : EventArgs
    {
        public string ReaderId { get; set; }
        public int Antenna { get; set; }
        public string RawEpc { get; set; }
        public string CarrierId { get; set; }
        public TagSkipStage Stage { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// 标签管道：一张读到的标签 → 一条读取记录（或者被丢弃）。
    ///
    /// <para>
    /// 【处理顺序】<br/>
    /// ① 天线 → 工位（显式映射表，没映射的直接丢）<br/>
    /// ② 标签过滤（信号门限、前缀黑白名单）<br/>
    /// ③ 标签数据 → 载体号（解码 + 提取，规则来自配置）<br/>
    /// ④ 工艺路线校验（可选：只告警，或拦截）<br/>
    /// ⑤ 上报策略判定（时间窗去重 / 进入事件 / 周期重报 / 稳定确认 / 进出事件）<br/>
    /// ⑥ 生成 ReadRecord 并交给宿主入队
    /// </para>
    ///
    /// <para>
    /// 【为什么顺序是这样】越便宜的判断越靠前，越可能发生的丢弃越靠前。
    /// 未映射的天线根本不该读到标签（轮询器已经跳过），读到说明串读或配置错，
    /// 不必再去解析；过滤在前、解析在后，是为了让"邻线标签"不占用正则计算，
    /// 也让诊断信息准确——一张被前缀规则挡掉的标签，不应该再被报成"解析失败"。
    /// </para>
    ///
    /// <para>
    /// 【丢弃不记 Error】邻线串读、载具上贴的其它标签、解析规则没覆盖到的新标签，
    /// 每天可能上千次。每次记 Error 会把真正的故障淹掉。这里只计数 + 发
    /// <see cref="TagSkipped"/> 给诊断页，未映射天线发 Warn（那是配置问题，工程师需要知道）。
    /// </para>
    ///
    /// <para>
    /// 【线程】多台设备的轮询线程会并发调用 <see cref="Process"/>。共享状态
    /// （在场表、路线表、去重表）各自带锁，计数器用 <c>Interlocked</c>，
    /// 本类自己不持有需要跨调用保持的可变状态。
    /// </para>
    /// </summary>
    public class TagPipeline
    {
        private readonly AppSettings _settings;
        private readonly IRecordStore _dedup;
        private readonly Func<long> _idGenerator;
        private readonly CarrierParser _carrierParser;
        private readonly TagFilter _filter;
        private readonly PresenceTracker _presence;
        private readonly RouteChecker _route;
        private readonly bool _routeEnabled;
        private readonly bool _routeBlock;
        private readonly bool _reportLeave;
        private readonly TimeSpan _window;
        private readonly Dictionary<string, long> _unmappedNotice = new Dictionary<string, long>();
        private readonly object _noticeLock = new object();

        /// <summary>未映射天线的告警间隔：同一根天线 30 秒内只提示一次。</summary>
        private const int UnmappedNoticeIntervalMs = 30000;

        private long _parseFailures;
        private long _unmappedCount;
        private long _dedupRejected;
        private long _filtered;
        private long _routeBlocked;
        private long _routeWarned;
        private long _recordCreated;
        private long _suppressed;

        /// <summary>解析不出载体号的累计次数。</summary>
        public long ParseFailures { get { return Interlocked.Read(ref _parseFailures); } }

        /// <summary>读到未映射天线的累计次数。</summary>
        public long UnmappedCount { get { return Interlocked.Read(ref _unmappedCount); } }

        /// <summary>被上报策略判为重复的累计次数。</summary>
        public long DedupRejected { get { return Interlocked.Read(ref _dedupRejected); } }

        /// <summary>被过滤规则丢弃的累计次数。</summary>
        public long FilteredCount { get { return Interlocked.Read(ref _filtered); } }

        /// <summary>被路线校验拦截的累计次数。</summary>
        public long RouteBlockedCount { get { return Interlocked.Read(ref _routeBlocked); } }

        /// <summary>路线校验只告警不拦截的累计次数。</summary>
        public long RouteWarnedCount { get { return Interlocked.Read(ref _routeWarned); } }

        /// <summary>生成的记录总数（含进出事件模式下的"离开"记录）。</summary>
        public long RecordCreatedCount { get { return Interlocked.Read(ref _recordCreated); } }

        /// <summary>读点配置为"只采集、不上报"而有意丢弃的累计次数（缓存位等）。</summary>
        public long SuppressedCount { get { return Interlocked.Read(ref _suppressed); } }

        /// <summary>当前正在跟踪的「载体 + 工位」数量（在场类策略才有意义）。</summary>
        public int PresenceCount { get { return _presence.Count; } }

        /// <summary>载体号解析器（配置页试算用）。</summary>
        public CarrierParser CarrierParser { get { return _carrierParser; } }

        /// <summary>生成一条新记录时触发（在轮询线程或扫描线程上，订阅方自己封送）。</summary>
        public event EventHandler<ReadRecord> RecordProduced;

        /// <summary>管道各环节的告警（用于界面提示与日志）。</summary>
        public event EventHandler<string> PipelineWarning;

        /// <summary>标签被丢弃（诊断页展示；不需要时没有订阅者，零开销）。</summary>
        public event EventHandler<TagSkippedEventArgs> TagSkipped;

        /// <param name="settings">全局配置（取 business 段与工位表）</param>
        /// <param name="dedup">去重表（时间窗策略用；null = 不去重）</param>
        /// <param name="idGenerator">记录号生成器</param>
        public TagPipeline(AppSettings settings, IRecordStore dedup, Func<long> idGenerator)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (settings.Business == null) settings.Business = new BusinessSettings();

            _settings = settings;
            _dedup = dedup;
            _idGenerator = idGenerator ?? (() => DateTime.Now.Ticks);

            BusinessSettings business = settings.Business;
            _carrierParser = new CarrierParser(business);
            _filter = new TagFilter(business);
            _presence = new PresenceTracker(business);
            _route = new RouteChecker(business.RouteStationList);
            _routeEnabled = business.RouteCheckEnabled && !_route.IsEmpty;
            _routeBlock = business.RouteActionValue == RFIDPostPro.Domain.Configuration.RouteAction.Block;
            _reportLeave = business.ReportModeValue == RFIDPostPro.Domain.Configuration.ReportMode.EnterLeave;
            _window = TimeSpan.FromSeconds(Math.Max(1, business.DedupWindowSeconds));
        }

        /// <summary>解析规则是否有问题（正则非法并已回退）。配置页显示。</summary>
        public string ParserError { get { return _carrierParser.LastError; } }

        /// <summary>
        /// 一次盘存读到多张标签时，是否每根天线只保留信号最强的一张（由轮询器执行）。
        /// 策略属于"进管道之前的取舍"，但口径归业务段，所以由本类声明、轮询器来问。
        /// </summary>
        public bool KeepStrongestPerAntenna
        {
            get
            {
                return _settings.Business.MultiTagPolicyValue == RFIDPostPro.Domain.Configuration.MultiTagPolicy.Strongest;
            }
        }

        /// <summary>
        /// 处理一张读到的标签。
        /// </summary>
        /// <param name="tag">解析后的标签应答</param>
        /// <param name="reader">来源设备</param>
        /// <returns>生成的记录（null = 本次未产生记录，原因见 <see cref="TagSkipped"/>）</returns>
        public ReadRecord Process(TagReply tag, ReaderConfig reader)
        {
            if (tag == null || reader == null) return null;

            long now = Environment.TickCount;

            // ① 天线 → 工位
            AntennaMapping mapping = reader.FindAntenna(tag.Antenna);
            if (mapping == null || !mapping.IsMapped)
            {
                Interlocked.Increment(ref _unmappedCount);
                RaiseSkipped(reader, tag, TagSkipStage.Unmapped, "天线" + tag.Antenna + " 未映射工位");
                NoticeUnmapped(reader, tag.Antenna, now);
                return null;
            }

            // ② 过滤
            string reject = _filter.Reject(tag.Epc, tag.RssiDbm);
            if (reject != null)
            {
                Interlocked.Increment(ref _filtered);
                RaiseSkipped(reader, tag, TagSkipStage.Filtered, reject);
                return null;
            }

            // ③ 载体号
            string carrierId;
            if (!_carrierParser.TryParse(tag.Epc, out carrierId))
            {
                Interlocked.Increment(ref _parseFailures);
                RaiseSkipped(reader, tag, TagSkipStage.ParseFailure, "按当前规则解析不出载体号");
                return null;
            }

            string stationId = mapping.StationId.Trim();

            // ③.5 读点只采集、不上报（典型：缓存位）
            //     仍然轮询、仍然解析、仍然计数——现场能确认"缓存位读到了哪个载体"；
            //     但不生成记录、不占用去重窗口、不推进工艺路线，让人工位/设备位负责过账。
            //     这样缓存位先读到不会把人工位"顶掉"，缓存位漏读也不影响人工位。
            if (!mapping.ReportEnabled)
            {
                Interlocked.Increment(ref _suppressed);
                RaiseSkipped(reader, tag, TagSkipStage.Suppressed,
                    carrierId + " 读点「" + PointLabel(mapping) + "」仅采集、不上报");
                return null;
            }

            // ④ 工艺路线
            if (_routeEnabled)
            {
                string violation;
                if (!_route.Allow(carrierId, stationId, out violation))
                {
                    if (_routeBlock)
                    {
                        Interlocked.Increment(ref _routeBlocked);
                        RaiseSkipped(reader, tag, TagSkipStage.RouteBlocked, violation);
                        return null;
                    }

                    Interlocked.Increment(ref _routeWarned);
                    RaiseWarning(violation + "，来源 " + reader.Name + "/天线" + tag.Antenna
                        + "（仅告警，照常上报）");
                }
            }

            // ⑤ 上报策略
            PresenceState state = null;
            if (_settings.Business.ReportModeValue == RFIDPostPro.Domain.Configuration.ReportMode.Window)
            {
                if (_dedup != null && !_dedup.TryAccept(carrierId, stationId, _window))
                {
                    Interlocked.Increment(ref _dedupRejected);
                    RaiseSkipped(reader, tag, TagSkipStage.Duplicate, carrierId + " 在时间窗内已上报");
                    return null;
                }
            }
            else if (!_presence.ShouldReport(carrierId, stationId, tag, reader, now, out state))
            {
                Interlocked.Increment(ref _dedupRejected);
                RaiseSkipped(reader, tag, TagSkipStage.Duplicate, carrierId + " 在场期间不重复上报");
                return null;
            }

            // ⑥ 生成记录
            ReadRecord record = CreateRecord(carrierId, stationId, tag, reader, DateTime.Now, ReadDirection.In);

            if (state != null) _presence.MarkReported(state, now);
            if (_routeEnabled) _route.Record(carrierId, stationId);

            OnRecordCreated(record);
            return record;
        }

        /// <summary>
        /// 周期扫描（宿主每秒调一次）：更新在场状态，进出事件模式下为刚离开的载体生成"离开"记录。
        /// 其它策略下也要调——离开标记与过期条目清理都在这里做。
        /// </summary>
        public void Sweep()
        {
            List<PresenceState> leaving = _presence.Sweep(Environment.TickCount);

            if (!_reportLeave) return;

            for (int i = 0; i < leaving.Count; i++)
            {
                PresenceState state = leaving[i];
                if (state.LastTag == null || state.Reader == null) continue;

                ReadRecord record = CreateRecord(state.CarrierId, state.StationId, state.LastTag,
                    state.Reader, DateTime.Now, ReadDirection.Out);
                OnRecordCreated(record);
            }
        }

        /// <summary>清空在场状态与路线进度（清空去重表时一并调）。</summary>
        public void ClearState()
        {
            _presence.Clear();
            _route.Clear();
        }

        private ReadRecord CreateRecord(string carrierId, string stationId, TagReply tag, ReaderConfig reader,
            DateTime readAt, ReadDirection direction)
        {
            ReadRecord record = new ReadRecord();
            record.Id = _idGenerator();
            record.CarrierId = carrierId;
            record.StationId = stationId;
            record.StationName = FindStationName(stationId);
            record.ReaderId = reader.Id;
            record.ReaderName = reader.Name;
            record.Antenna = tag.Antenna;
            record.ReadAt = readAt;
            record.Direction = direction;
            record.RawEpc = tag.Epc;
            record.RssiDbm = tag.RssiDbm == TagReply.RssiUnknown ? (int?)null : tag.RssiDbm;
            record.ResendCount = 0;
            record.Status = ReadStatus.Pending;
            record.MesResult = MesResult.None;
            return record;
        }

        /// <summary>读点的显示名（未命名时回落到"天线N"）。</summary>
        private static string PointLabel(AntennaMapping mapping)
        {
            if (mapping == null) return "";
            return string.IsNullOrWhiteSpace(mapping.PointName)
                ? "天线" + mapping.Index
                : mapping.PointName.Trim();
        }

        private string FindStationName(string stationId)
        {
            List<Station> stations = _settings.Stations;
            if (stations == null || string.IsNullOrEmpty(stationId)) return "";

            for (int i = 0; i < stations.Count; i++)
            {
                Station s = stations[i];
                if (s != null && string.Equals(s.StationId, stationId, StringComparison.Ordinal))
                    return s.DisplayName ?? "";
            }
            return "";
        }

        /// <summary>未映射天线读到标签：配置问题，要让人看见；但同一根天线 30 秒只提示一次。</summary>
        private void NoticeUnmapped(ReaderConfig reader, int antenna, long now)
        {
            if (PipelineWarning == null) return;

            string key = reader.Id + "/" + antenna;
            bool raise = false;

            lock (_noticeLock)
            {
                long last;
                if (!_unmappedNotice.TryGetValue(key, out last) || unchecked(now - last) >= UnmappedNoticeIntervalMs)
                {
                    _unmappedNotice[key] = now;
                    raise = true;
                }
            }

            if (raise)
            {
                RaiseWarning("设备[" + reader.Name + "] 天线" + antenna + " 未映射工位，已忽略读到的标签"
                    + "（该口不应轮询，请检查天线映射与现场串读）");
            }
        }

        private void OnRecordCreated(ReadRecord record)
        {
            Interlocked.Increment(ref _recordCreated);

            EventHandler<ReadRecord> handler = RecordProduced;
            if (handler == null) return;
            try { handler(this, record); }
            catch { }
        }

        private void RaiseSkipped(ReaderConfig reader, TagReply tag, TagSkipStage stage, string reason)
        {
            EventHandler<TagSkippedEventArgs> handler = TagSkipped;
            if (handler == null) return;

            TagSkippedEventArgs e = new TagSkippedEventArgs();
            e.ReaderId = reader == null ? null : reader.Id;
            e.Antenna = tag == null ? -1 : tag.Antenna;
            e.RawEpc = tag == null ? null : tag.Epc;
            e.Stage = stage;
            e.Reason = reason;

            try { handler(this, e); }
            catch { }
        }

        private void RaiseWarning(string message)
        {
            EventHandler<string> handler = PipelineWarning;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }
    }
}
