using System;
using System.Collections.Generic;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 单台读写器的轮询编排：按配置的采集方式读标签，把结果交给 <see cref="TagPipeline"/>。
    ///
    /// <para>
    /// 【三种采集方式】
    /// <list type="bullet">
    /// <item><b>逐口轮询</b>：每口先发"设天线"再发"盘存"，一问多答（标签帧多条 + 结束帧一条）。
    ///   最通用，同一时刻只有一口天线在工作，不存在串读。</item>
    /// <item><b>快速轮询</b>：一条命令让读写器自己按顺序轮转多口天线，天线号从应答里解。
    ///   省去逐口切换的往返，更快，但要读写器支持。</item>
    /// <item><b>被动接收</b>：不发任何盘存命令，只收读写器主动上传的标签帧
    ///   （读写器工作在自动模式 / 客户端模式时用）。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 【单天线失败不能拖垮整台设备】某一口读失败（线断了、没接天线）只跳过它继续下一口；
    /// 但<b>连续</b>多轮都失败（设备不应答）就主动断开，交给 ConnectionMonitor 重连——
    /// 读写器偶尔会进入"连着但不回话"的状态，重连比干等有效。
    /// </para>
    ///
    /// <para>
    /// 【线程】<see cref="Start"/> 起一个后台线程；<see cref="Stop"/> 置旗 + 限时 Join。
    /// 线程内所有异常都吃掉（记日志），绝不让线程因未捕获异常死掉——
    /// 死了之后设备看起来"连着但永远不读"，现场最难查。
    /// </para>
    /// </summary>
    public class ReaderPoller : IDisposable
    {
        /// <summary>连续失败这么多轮就断开重连。</summary>
        private const int FailThreshold = 8;

        private readonly IReaderClient _client;
        private readonly ReaderConfig _cfg;
        private readonly ReaderSettings _settings;
        private readonly FrameFormatSettings _format;
        private readonly IFrameChecksum _checksum;
        private readonly ReaderCommandSet _commands;
        private readonly TagPipeline _pipeline;
        private readonly int _pollIntervalMs;
        private readonly int _readTimeoutMs;
        private readonly int _inventoryTimeoutMs;
        private readonly byte _address;

        private readonly int _setAntennaCommand = -1;
        private readonly int _inventoryCommand = -1;
        private readonly int _fastInventoryCommand = -1;

        /// <summary>逐口盘存帧（启用集合/口数变化时重建）。</summary>
        private byte[] _inventoryFrame;

        /// <summary>快速轮询帧（启用集合/口数变化时重建）。</summary>
        private byte[] _fastInventoryFrame;

        /// <summary>命令模板无效时的原因（非空则这台设备不轮询，只记警告）。</summary>
        private readonly string _buildError;

        /// <summary>
        /// 参与轮询的天线口（掩码开 + 映射启用 + 已配工位）。
        /// 【必须整体替换，不能原地改】工位映射保存 / 批量建线 / 设备非连接参数保存走
        /// SaveConfigOnly（只改内存里的同一个 ReaderConfig，不重建 poller）；若集合只在构造时
        /// 算一次，运行中启用的天线口永远轮不到轮询（现场第 6 站天线 2/3 读不到码的根因）。
        /// 轮询线程每轮调 <see cref="RefreshActiveAntennas"/> 重算并替换引用。
        /// </summary>
        private volatile HashSet<int> _activeAntennas;

        private Thread _thread;
        private volatile bool _running;
        private volatile bool _disposed;
        private int _consecutiveFails;
        private long _lastWarnTick;

        /// <summary>下一圈逐口轮询的起点（上一圈最后轮到的天线；环形往后走）。</summary>
        private int _nextAntenna;

        /// <summary>当前轮询到的天线（-1 = 未在轮询 / 被动模式 / 快速轮询）。</summary>
        private volatile int _currentAntenna = -1;

        /// <summary>统计：累计读到的标签次数 / 空读次数 / 失败次数。</summary>
        public long HitCount { get; private set; }
        public long EmptyCount { get; private set; }
        public long FailCount { get; private set; }

        /// <summary>当前天线号（-1 = 未在轮询）。</summary>
        public int CurrentAntenna { get { return _currentAntenna; } }

        /// <summary>这台轮询器的设备配置。</summary>
        public ReaderConfig Config { get { return _cfg; } }

        public bool IsRunning { get { return _running; } }

        /// <summary>当前使用的采集方式（界面显示用）。</summary>
        public InventoryMode Mode { get { return _settings.InventoryModeValue; } }

        /// <summary>
        /// 应答解析规则能否从帧里取到天线号（<c>AntennaByte &gt;= 0</c>）。
        /// 能取到时标签归属以帧内天线号为准，设天线无应答也允许继续盘存（见 <see cref="PollOneAntenna"/>）。
        /// </summary>
        private bool CanTrustFrameAntenna
        {
            get
            {
                TagReplyFormat tag = _settings.TagReply;
                return tag == null || tag.AntennaByte >= 0;
            }
        }

        /// <summary>命令模板无效的原因（null = 正常）。界面要让工程师看见它。</summary>
        public string BuildError { get { return _buildError; } }

        /// <summary>诊断：读取结果通知（原始帧 + 说明），抓包页用。</summary>
        public event EventHandler<ReadAttemptEventArgs> ReadAttempt;

        /// <summary>轮询实际观察到一张标签（天线感应灯墙用；不依赖抓包开关）。</summary>
        public event EventHandler<TagObservedEventArgs> TagObserved;

        /// <summary>某天线口完成一次轮询（成功或失败，天线感应灯墙用）。</summary>
        public event EventHandler<AntennaPolledEventArgs> AntennaPolled;

        /// <summary>警告（命令模板无效等），由 AppHost 转发到日志。</summary>
        public event EventHandler<string> Warning;

        public ReaderPoller(IReaderClient client, ReaderSettings settings, TagPipeline pipeline)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            _client = client;
            _cfg = client.Config ?? new ReaderConfig();
            _settings = settings;
            _format = settings.Frame ?? new FrameFormatSettings();
            _checksum = _format.CreateChecksum();
            _commands = settings.Commands ?? new ReaderCommandSet();
            _pipeline = pipeline;
            _pollIntervalMs = Math.Max(0, settings.PollIntervalMs);
            _readTimeoutMs = Math.Max(50, settings.ReadTimeoutMs);
            _inventoryTimeoutMs = Math.Max(100, settings.InventoryTimeoutMs);
            _address = (byte)_cfg.EffectiveAddress(settings.Address);

            _setAntennaCommand = _commands.GetCommandCode(_commands.SetAntenna);
            _inventoryCommand = _commands.GetCommandCode(_commands.Inventory);
            _fastInventoryCommand = _commands.GetCommandCode(_commands.FastInventory);

            _activeAntennas = ComputeActiveAntennas();

            // 帧级异常（校验失败 / 结构不合法）在客户端内部检测，这里统一转成诊断页的异常行
            _client.FrameIssue += OnFrameIssue;

            _buildError = BuildFrames();

            if (Mode == InventoryMode.Passive)
                _client.FrameArrived += OnFrameArrived;
        }

        /// <summary>按当前配置计算应轮询的天线口集合（返回新集合实例，不修改旧快照）。</summary>
        private HashSet<int> ComputeActiveAntennas()
        {
            HashSet<int> active = new HashSet<int>();
            int count = _cfg.EffectiveAntennaCount;
            for (int a = 0; a < count; a++)
            {
                if (_cfg.ShouldPollAntenna(a)) active.Add(a);
            }
            return active;
        }

        /// <summary>
        /// 每轮轮询前重读配置里的启用天线集合：内容变化时整体替换快照并重建命令帧，
        /// 让工位映射保存 / 批量建线 / 设备非连接参数保存（SaveConfigOnly）无需重启采集即可生效。
        /// 返回本轮统一使用的集合快照（快速轮询帧与集合一一对应）。
        /// </summary>
        private HashSet<int> RefreshActiveAntennas()
        {
            HashSet<int> current = _activeAntennas;
            HashSet<int> next = ComputeActiveAntennas();
            if (next.SetEquals(current)) return current;

            // 先替换集合再重建帧（同一轮询线程串行执行，界面线程只改配置不改这里）
            _activeAntennas = next;
            string error = BuildFrames();
            if (error != null)
            {
                // 模板在构造期已校验通过；理论上重建不会失败。失败时保留旧帧并记一次警告。
                RaiseWarning(LocCore.F("设备[{0}] 重建轮询帧失败：{1}", _cfg.Name, error));
            }

            // 口数变化时最后一轮的天线号可能越界，归零后下一轮从 1 号位开始环走
            if (_nextAntenna >= Math.Max(1, _cfg.EffectiveAntennaCount)) _nextAntenna = 0;
            return next;
        }

        /// <summary>渲染各命令帧；返回错误原因（null = 全部可用）。渲染失败保留旧帧。</summary>
        private string BuildFrames()
        {
            string error = _commands.Validate();
            if (error != null) return error;

            HashSet<int> active = _activeAntennas;
            int count = Math.Max(1, _cfg.EffectiveAntennaCount);
            Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(_address, _settings, active, count);

            switch (Mode)
            {
                case InventoryMode.Passive:
                    if (_inventoryCommand < 0 && _fastInventoryCommand < 0)
                        return LocCore.T("被动接收模式需要至少一条盘存命令模板（用来认应答的命令字）");
                    return null;

                case InventoryMode.FastRoundRobin:
                {
                    if (_fastInventoryCommand < 0)
                        return LocCore.T("快速轮询模式需要配置快速轮询命令模板");
                    byte[] frame;
                    string err = Build(_commands.FastInventory, vars, out frame);
                    if (err == null) _fastInventoryFrame = frame;
                    return err;
                }

                default:
                {
                    if (_inventoryCommand < 0)
                        return LocCore.T("逐口轮询模式需要配置盘存命令模板");
                    byte[] frame;
                    string err = Build(_commands.Inventory, vars, out frame);
                    if (err == null) _inventoryFrame = frame;
                    return err;
                }
            }
        }

        private string Build(string template, Dictionary<string, int> vars, out byte[] frame)
        {
            string error;
            frame = ReaderCommandSet.BuildFrame(template, vars, _format, _checksum, out error);
            return error;
        }

        public void Start()
        {
            if (_running || _disposed) return;

            if (_buildError != null)
            {
                RaiseWarning(LocCore.F("设备[{0}] 的命令模板无效，无法采集：{1}", _cfg.Name, _buildError));
                return;
            }

            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "ReaderPoller." + _cfg.Id;
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;

            Thread t = _thread;
            _thread = null;
            if (t != null)
            {
                try { t.Join(1500); } catch { }
            }

            _currentAntenna = -1;
        }

        private void Loop()
        {
            while (_running && !_disposed)
            {
                int roundStart = Environment.TickCount;

                try
                {
                    if (!_cfg.Enabled)
                    {
                        Thread.Sleep(Math.Max(200, _pollIntervalMs));
                        continue;
                    }

                    // 设备没连上就歇一会（重连由 ConnectionMonitor 负责）
                    if (!_client.IsConnected && !_client.EnsureConnected())
                    {
                        Thread.Sleep(Math.Max(500, _pollIntervalMs));
                        continue;
                    }

                    InventoryMode mode = Mode;

                    // 被动接收：只收不发，帧由 FrameArrived 事件送进来
                    if (mode == InventoryMode.Passive)
                    {
                        Thread.Sleep(Math.Max(200, _pollIntervalMs));
                        continue;
                    }

                    // 每轮按当前配置刷新启用天线集合（映射/口数改了不用重启采集）
                    HashSet<int> active = RefreshActiveAntennas();
                    int antennaCount = Math.Max(1, _cfg.EffectiveAntennaCount);

                    // 这台设备一个可轮询的天线都没有：歇久一点，别空转烧 CPU
                    if (active.Count == 0)
                    {
                        Thread.Sleep(Math.Max(500, _pollIntervalMs));
                        continue;
                    }

                    if (mode == InventoryMode.FastRoundRobin)
                    {
                        FastInventory(active);
                    }
                    else
                    {
                        PollAllAntennas(active, antennaCount);
                    }

                    // 轮询间隔 = 最小轮询周期（两轮开始之间至少隔 _pollIntervalMs）：
                    // 旧实现每轮结束无条件 Sleep(200ms)，一圈本身 1.3s+ 还要再等 200ms，
                    // 白白拉长周期（载体停留时间短时更容易漏读）。现在只有整圈跑得比
                    // _pollIntervalMs 还快（如大部分口停用）时才补足余量，防空转。
                    int elapsed = unchecked(Environment.TickCount - roundStart);
                    if (elapsed >= 0 && elapsed < _pollIntervalMs)
                        Thread.Sleep(_pollIntervalMs - elapsed);
                }
                catch (ThreadAbortException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 线程绝不能死：任何异常都吃掉继续下一轮
                    FailCount++;
                    RaiseWarning(LocCore.F("设备[{0}] 轮询异常：{1}", _cfg.Name, ex.Message));
                    try { Thread.Sleep(500); } catch { }
                }
            }

            _currentAntenna = -1;
        }

        /// <summary>
        /// 逐口轮询：把全部启用天线按环形顺序轮一遍（口数按设备 EffectiveAntennaCount，不写死 8）。
        /// <para>
        /// 【环形起点必须固定】旧实现每轮询完一口就更新 <c>_nextAntenna</c>，又拿累加的 step 去算
        /// <c>(_nextAntenna + step) % count</c>，导致同一轮里跳着走、重复某些口并漏掉另一些口
        /// （现场报文流：8 口设备一轮只走 6 个口且 2 个口各重复一次）。改成以本轮起点固定计算，
        /// 每口每轮恰好轮到一次。
        /// </para>
        /// </summary>
        private void PollAllAntennas(HashSet<int> active, int antennaCount)
        {
            if (antennaCount < 1) antennaCount = 1;
            int start = ((_nextAntenna % antennaCount) + antennaCount) % antennaCount;
            try
            {
                // step 从 0 起：本轮起点就是 _nextAntenna 本身；每轮完一口把起点推进到下一口，
                // 中途停止 / 启用集合变化后下次接着没轮到的口开始（旧实现的 step 从 1 起，
                // 且 _nextAntenna 被设成本轮起点，起点永远不变，环形轮转实际退化成固定顺序）。
                for (int step = 0; step < antennaCount && _running && !_disposed; step++)
                {
                    int antenna = (start + step) % antennaCount;
                    if (!active.Contains(antenna)) continue;

                    _currentAntenna = antenna;
                    PollOneAntenna(antenna, active, antennaCount);
                    _nextAntenna = (antenna + 1) % antennaCount;
                }

                // 整轮跑完再把下一轮起点推进一格（每轮仍是每口恰好一次）：
                // 每口在不同轮里落在顺序的不同位置，流水线固定节拍下不至于让
                // 某个口永远停在"刚好错过"的相位（固定顺序 + 固定节拍会共振漏读）。
                if (_running && !_disposed)
                    _nextAntenna = (start + 1) % antennaCount;
            }
            finally
            {
                _currentAntenna = -1;
            }
        }

        /// <summary>
        /// 轮询单个天线：设天线 → 盘存 → 交管道。
        /// </summary>
        private void PollOneAntenna(int antenna, HashSet<int> active, int antennaCount)
        {
            bool selectUnanswered = false;

            // ① 设天线（命令模板留空 = 跳过，单口读写器或快速轮询都用不着）
            if (_setAntennaCommand >= 0)
            {
                Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(_address, _settings, active, antennaCount);
                vars["ant"] = antenna;

                string error;
                byte[] selectFrame = ReaderCommandSet.BuildFrame(_commands.SetAntenna, vars, _format, _checksum, out error);
                if (selectFrame == null)
                {
                    string reason = LocCore.F("设天线命令模板无效：{0}", error);
                    RaiseAntennaPolled(antenna, false, reason);
                    Fail(reason);
                    return;
                }

                RaiseAttempt(true, selectFrame, LocCore.F("设天线 {0}", antenna), false);

                ReaderFrame selectReply = _client.Transact(selectFrame, (byte)_setAntennaCommand, _readTimeoutMs);
                if (selectReply == null)
                {
                    string reason = LocCore.F("设天线无应答：{0}", SafeLastError());

                    // 设天线无应答（不是被设备拒绝）：命令可能已生效、只是回包丢了。
                    // 应答帧自带天线号（AntennaByte >= 0）时归属以帧内天线号为准，
                    // 继续盘存不会归错口，避免偶发一次应答丢失就整口漏读一轮；
                    // 没有帧内天线号的解析规则无法校正归属，仍按原逻辑跳过本口。
                    if (!CanTrustFrameAntenna)
                    {
                        RaiseAntennaPolled(antenna, false, reason);
                        Fail(reason);
                        return;
                    }

                    RaiseAttempt(false, null, reason, true);
                    selectUnanswered = true;
                }
                else
                {
                    bool ok = selectReply.IsSuccess(_format);
                    RaiseAttempt(false, selectReply.Raw, ok
                        ? LocCore.T("设天线应答：成功")
                        : LocCore.F("设天线应答：{0}", ReaderErrorCode.Describe(selectReply.StatusCode)), !ok);

                    if (!ok)
                    {
                        string reason = LocCore.F("设天线被拒绝：{0}", ReaderErrorCode.Describe(selectReply.StatusCode));
                        RaiseAntennaPolled(antenna, false, reason);
                        Fail(reason);
                        return;
                    }
                }
            }

            RaiseAttempt(true, _inventoryFrame, LocCore.F("盘存（天线 {0}）", antenna), false);

            // 标签帧一到就交管道（流式）：不等整轮结束帧/盘存超时。
            // 若这轮读写器不发结束帧（旧固件），旧实现要等满 inventoryTimeoutMs（默认 1500ms）
            // 才把标签交出去，每口多等这么久，现场体感就是「读到了要过一会儿才上报 MES」。
            // 「每天线只取最强」必须先看完整轮，只有该策略保留原路径等结束帧。
            bool streaming = _pipeline == null || !_pipeline.KeepStrongestPerAntenna;
            List<TagReply> tags = new List<TagReply>();
            List<ReaderFrame> frames = _client.TransactMulti(_inventoryFrame, (byte)_inventoryCommand,
                _inventoryTimeoutMs, IsEndFrame,
                streaming
                    ? delegate (ReaderFrame frame)
                    {
                        TagReply streamed = HandleInventoryFrame(frame, antenna);
                        if (streamed == null) return;
                        tags.Add(streamed);
                        EmitTags(new List<TagReply> { streamed });
                    }
                    : (Action<ReaderFrame>)null);

            if (frames.Count == 0)
            {
                string reason = selectUnanswered
                    ? LocCore.F("设天线无应答且盘存无应答：{0}", SafeLastError())
                    : LocCore.F("盘存无应答：{0}", SafeLastError());
                RaiseAntennaPolled(antenna, false, reason);
                Fail(reason);
                return;
            }

            _consecutiveFails = 0;

            // 设备这轮对这个口有应答（空读也算）→ 灯墙刷新该口"最近轮询时刻"
            RaiseAntennaPolled(antenna, true, null);

            if (!streaming)
            {
                for (int i = 0; i < frames.Count; i++)
                {
                    TagReply tag = HandleInventoryFrame(frames[i], antenna);
                    if (tag != null) tags.Add(tag);
                }
            }

            if (tags.Count == 0)
            {
                EmptyCount++;
                return;         // 该天线当前没有标签，正常情况
            }

            if (!streaming) EmitTags(tags);
        }

        /// <summary>
        /// 处理一帧逐口盘存应答：分类、记报文流、解析标签。返回解析出的标签（非标签帧返回 null）。
        /// </summary>
        private TagReply HandleInventoryFrame(ReaderFrame frame, int antenna)
        {
            InventoryReplyKind kind = Classify(frame);

            if (kind == InventoryReplyKind.Tag)
            {
                TagReply tag;
                string error;
                if (TagReplyParser.TryParseTag(frame, _settings.TagReply, antenna, out tag, out error))
                {
                    RaiseAttempt(false, frame.Raw, DescribeTag(tag), false);
                    return tag;
                }

                RaiseAttempt(false, frame.Raw, LocCore.F("标签应答解析失败：{0}", error), true);
            }
            else if (kind == InventoryReplyKind.Error)
            {
                RaiseAttempt(false, frame.Raw, LocCore.F("盘存返回错误：{0}", DescribeError(frame)), true);
            }
            else if (kind == InventoryReplyKind.End)
            {
                RaiseAttempt(false, frame.Raw, LocCore.T("盘存结束帧"), false);
            }
            else if (kind == InventoryReplyKind.Unknown)
            {
                RaiseAttempt(false, frame.Raw, LocCore.F("未知的盘存应答（数据区 {0} 字节）",
                    frame.Data == null ? 0 : frame.Data.Length), false);
            }

            return null;
        }

        /// <summary>快速轮询：一条命令让读写器轮转全部启用的天线。</summary>
        private void FastInventory(HashSet<int> active)
        {
            RaiseAttempt(true, _fastInventoryFrame, LocCore.T("快速盘存"), false);

            // 同逐口轮询：标签帧一到就交管道；「每天线只取最强」才等整轮结束。
            bool streaming = _pipeline == null || !_pipeline.KeepStrongestPerAntenna;
            List<TagReply> tags = new List<TagReply>();
            List<ReaderFrame> frames = _client.TransactMulti(_fastInventoryFrame, (byte)_fastInventoryCommand,
                _inventoryTimeoutMs, IsEndFrame,
                streaming
                    ? delegate (ReaderFrame frame)
                    {
                        TagReply streamed = HandleFastFrame(frame);
                        if (streamed == null) return;
                        tags.Add(streamed);
                        EmitTags(new List<TagReply> { streamed });
                    }
                    : (Action<ReaderFrame>)null);

            if (frames.Count == 0)
            {
                string reason = LocCore.F("快速轮询无应答：{0}", SafeLastError());
                RaiseAntennaPolledAll(active, false, reason);
                Fail(reason);
                return;
            }

            _consecutiveFails = 0;

            // 快速轮询一条命令轮转全部启用天线：有应答即视为本轮所有启用口都已轮询过
            RaiseAntennaPolledAll(active, true, null);

            if (!streaming)
            {
                for (int i = 0; i < frames.Count; i++)
                {
                    TagReply tag = HandleFastFrame(frames[i]);
                    if (tag != null) tags.Add(tag);
                }
            }

            if (tags.Count == 0)
            {
                EmptyCount++;
                return;
            }

            if (!streaming) EmitTags(tags);
        }

        /// <summary>处理一帧快速轮询应答：只有标签帧需要解析。</summary>
        private TagReply HandleFastFrame(ReaderFrame frame)
        {
            if (Classify(frame) != InventoryReplyKind.Tag) return null;

            TagReply tag;
            string error;
            if (TagReplyParser.TryParseTag(frame, _settings.TagReply, 0, out tag, out error))
            {
                RaiseAttempt(false, frame.Raw, DescribeTag(tag), false);
                return tag;
            }

            RaiseAttempt(false, frame.Raw, LocCore.F("标签应答解析失败：{0}", error), true);
            return null;
        }

        /// <summary>被动接收：读线程送来一帧，是标签就交管道。</summary>
        private void OnFrameArrived(object sender, ReaderFrameEventArgs e)
        {
            if (e == null || e.Frame == null || !_running || !_cfg.Enabled) return;

            try
            {
                InventoryReplyKind kind = Classify(e.Frame);

                // 被动模式下所有帧都是读写器主动发的，诊断页要能看到非标签帧（结束帧 / 错误帧）
                if (kind != InventoryReplyKind.Tag)
                {
                    if (kind == InventoryReplyKind.Error)
                        RaiseAttempt(false, e.Frame.Raw, LocCore.F("上传错误帧：{0}", DescribeError(e.Frame)), true);
                    return;
                }

                TagReply tag;
                string error;
                if (!TagReplyParser.TryParseTag(e.Frame, _settings.TagReply, 0, out tag, out error))
                {
                    RaiseAttempt(false, e.Frame.Raw, LocCore.F("标签应答解析失败：{0}", error), true);
                    return;
                }

                RaiseAttempt(false, e.Frame.Raw, DescribeTag(tag), false);

                // 被动接收没有轮询命令：收到标签帧即视为该应答天线刚"轮询"过
                RaiseAntennaPolled(tag.Antenna, true, null);

                List<TagReply> tags = new List<TagReply>();
                tags.Add(tag);
                EmitTags(tags);
            }
            catch (Exception ex)
            {
                RaiseWarning(LocCore.F("设备[{0}] 处理上传帧异常：{1}", _cfg.Name, ex.Message));
            }
        }

        /// <summary>标签帧的可读注释（诊断页报文流）。</summary>
        private static string DescribeTag(TagReply tag)
        {
            string rssi = tag.RssiDbm == TagReply.RssiUnknown ? "" : LocCore.F("  {0} dBm", tag.RssiDbm);
            return LocCore.F("标签  EPC={0}  天线{1}{2}", tag.Epc, tag.Antenna, rssi);
        }

        /// <summary>
        /// 应用多标签取舍后交给管道。
        /// "每天线只取最强"用于工位上同时有多张标签、只关心最近那张的场景——
        /// 载体标签与产品标签贴在一起时，信号强的才是真正在读的那张。
        /// </summary>
        private void EmitTags(List<TagReply> tags)
        {
            ICollection<TagReply> output = tags;

            if (_pipeline != null && _pipeline.KeepStrongestPerAntenna && tags.Count > 1)
            {
                Dictionary<int, TagReply> best = new Dictionary<int, TagReply>();
                for (int i = 0; i < tags.Count; i++)
                {
                    TagReply current;
                    if (!best.TryGetValue(tags[i].Antenna, out current) || IsStronger(tags[i], current))
                        best[tags[i].Antenna] = tags[i];
                }
                output = best.Values;
            }

            foreach (TagReply tag in output)
            {
                HitCount++;
                RaiseTagObserved(tag);
                if (_pipeline != null) _pipeline.Process(tag, _cfg);
            }
        }

        private void RaiseTagObserved(TagReply tag)
        {
            EventHandler<TagObservedEventArgs> handler = TagObserved;
            if (handler == null) return;

            TagObservedEventArgs e = new TagObservedEventArgs();
            e.ReaderId = _cfg.Id ?? "";
            e.Antenna = tag == null ? -1 : tag.Antenna;
            e.Epc = tag == null ? "" : (tag.Epc ?? "");
            e.RssiDbm = tag == null ? TagReply.RssiUnknown : tag.RssiDbm;
            e.Time = DateTime.Now;

            try { handler(this, e); }
            catch { }
        }

        private void RaiseAntennaPolledAll(HashSet<int> active, bool ok, string error)
        {
            foreach (int a in active) RaiseAntennaPolled(a, ok, error);
        }

        private void RaiseAntennaPolled(int antenna, bool ok, string error)
        {
            EventHandler<AntennaPolledEventArgs> handler = AntennaPolled;
            if (handler == null) return;

            AntennaPolledEventArgs e = new AntennaPolledEventArgs();
            e.ReaderId = _cfg.Id ?? "";
            e.Antenna = antenna;
            e.Time = DateTime.Now;
            e.Ok = ok;
            e.Error = error;

            try { handler(this, e); }
            catch { }
        }

        private static bool IsStronger(TagReply a, TagReply b)
        {
            if (a.RssiDbm == TagReply.RssiUnknown) return false;
            if (b.RssiDbm == TagReply.RssiUnknown) return true;
            return a.RssiDbm > b.RssiDbm;
        }

        /// <summary>这帧是不是盘存结束帧。</summary>
        private bool IsEndFrame(ReaderFrame frame)
        {
            return Classify(frame) == InventoryReplyKind.End;
        }

        private InventoryReplyKind Classify(ReaderFrame frame)
        {
            return TagReplyParser.Classify(frame, _format, _settings.TagReply, _inventoryCommand, _fastInventoryCommand);
        }

        /// <summary>错误码帧的可读释义（兼容"天线号 + 错误码"的两字节形式）。</summary>
        private static string DescribeError(ReaderFrame frame)
        {
            if (frame == null || frame.Data == null || frame.Data.Length == 0) return LocCore.T("无数据");

            // 两字节的 0x8A 形式是「天线号 + 0x22 天线未连接」
            if (frame.Data.Length == 2 && frame.Data[1] == 0x22)
                return LocCore.F("天线 {0} 未连接（0x22）", frame.Data[0]);

            return ReaderErrorCode.Describe(frame.StatusCode);
        }

        /// <summary>
        /// 记一次失败；连续太多次就断开让 ConnectionMonitor 重连，并节流地记一条警告。
        /// </summary>
        private void Fail(string reason)
        {
            FailCount++;
            RaiseAttempt(false, null, reason, true);

            if (++_consecutiveFails < FailThreshold) return;

            _consecutiveFails = 0;
            _client.Disconnect();

            long now = Environment.TickCount;
            if (unchecked(now - _lastWarnTick) > 30000)
            {
                _lastWarnTick = now;
                RaiseWarning(LocCore.F("设备[{0}] 连续 {1} 轮没有正常应答（最近一次：{2}），已断开等待重连",
                    _cfg.Name, FailThreshold, reason));
            }
        }

        private void RaiseAttempt(bool isSend, byte[] raw, string note, bool abnormal,
            bool checksumFailure = false)
        {
            EventHandler<ReadAttemptEventArgs> handler = ReadAttempt;
            if (handler == null) return;

            ReadAttemptEventArgs e = new ReadAttemptEventArgs();
            e.IsSend = isSend;
            e.Raw = raw;
            e.Note = note;
            e.IsAbnormal = abnormal;
            e.IsChecksumFailure = checksumFailure;
            e.ReaderId = _cfg.Id ?? "";

            try { handler(this, e); }
            catch { }
        }

        /// <summary>客户端检测到的帧级异常 → 诊断页的异常接收行。</summary>
        private void OnFrameIssue(object sender, ReaderFrameIssueEventArgs e)
        {
            if (e == null) return;
            RaiseAttempt(false, e.Raw, e.Note, true, e.IsChecksumFailure);
        }

        private string SafeLastError()
        {
            try
            {
                string err = _client.LastError;
                return string.IsNullOrEmpty(err) ? LocCore.T("未知原因") : err;
            }
            catch
            {
                return LocCore.T("未知原因");
            }
        }

        private void RaiseWarning(string message)
        {
            EventHandler<string> handler = Warning;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    /// <summary>轮询观察到一张标签（天线感应灯墙数据源）。</summary>
    public class TagObservedEventArgs : EventArgs
    {
        public string ReaderId { get; set; }
        public int Antenna { get; set; }
        public string Epc { get; set; }

        /// <summary>信号强度 dBm；<see cref="TagReply.RssiUnknown"/> 表示应答里没有 RSSI。</summary>
        public int RssiDbm { get; set; }

        public DateTime Time { get; set; }
    }

    /// <summary>某天线口完成一次轮询（天线感应灯墙数据源；成功/失败都报）。</summary>
    public class AntennaPolledEventArgs : EventArgs
    {
        public string ReaderId { get; set; }
        public int Antenna { get; set; }
        public DateTime Time { get; set; }

        /// <summary>本轮是否成功（空读也算成功；设天线被拒/无应答、盘存无应答为 false）。</summary>
        public bool Ok { get; set; } = true;

        /// <summary>失败原因（Ok=false 时有值，已是当前语言的整句）。</summary>
        public string Error { get; set; }
    }

    /// <summary>一次读尝试（诊断页报文流）。</summary>
    public class ReadAttemptEventArgs : EventArgs
    {
        public bool IsSend { get; set; }
        public byte[] Raw { get; set; }
        public string Note { get; set; }
        public bool IsAbnormal { get; set; }

        /// <summary>true = 校验失败（只用于诊断页 KPI，普通异常为 false）。</summary>
        public bool IsChecksumFailure { get; set; }

        public string ReaderId { get; set; }
    }
}
