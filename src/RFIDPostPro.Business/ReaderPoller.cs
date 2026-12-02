using System;
using System.Threading;
using System.Threading.Tasks;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 单台读写器的轮询编排：按天线轮询读 EPC，把结果交给 <see cref="TagPipeline"/>。
    ///
    /// <para>
    /// 【轮询顺序：为什么是"天线轮转"而不是"天线并行"】<br/>
    /// 协议是"选天线 → 读 EPC"两步（Docs/04 §2.2），同一台读写器同一时刻
    /// 只能有一个天线在工作——这是硬件限制，不是实现选择。
    /// 所以每台设备一个后台线程，按 0→1→...→7→0 轮转，
    /// 一轮耗时 ≈ 8 × (选天线 + 读 EPC)，默认 200ms 间隔下约 1.6 秒/轮。
    /// </para>
    ///
    /// <para>
    /// 【单天线失败不能拖垮整台设备】FR-02.4：某个天线读失败（比如那个口
    /// 线断了）只跳过它，继续下一个。如果连续多轮都失败，
    /// 才认为设备有问题（由 ConnectionMonitor 的重连接管）。
    /// </para>
    ///
    /// <para>
    /// 【为什么不并发轮询 8 个天线】<br/>
    /// 会写乱同一 socket（帧交错），且硬件不支持并行读。
    /// 这是"看起来更快但必然出 bug"的优化，坚决不做。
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
        private readonly IReaderClient _client;
        private readonly ReaderConfig _cfg;
        private readonly TagPipeline _pipeline;
        private readonly IRecordStore _dedup;
        private readonly int _pollIntervalMs;
        private readonly int _readTimeoutMs;

        private Thread _thread;
        private volatile bool _running;
        private volatile bool _disposed;

        /// <summary>当前轮询到的天线（界面"正在读天线 N"用）。</summary>
        private volatile int _currentAntenna;

        /// <summary>统计：本轮询器累计成功的读取次数 / 空读次数 / 失败次数。</summary>
        public long HitCount { get; private set; }
        public long EmptyCount { get; private set; }
        public long FailCount { get; private set; }

        /// <summary>当前天线号（-1 = 未在轮询）。</summary>
        public int CurrentAntenna { get { return _currentAntenna; } }

        /// <summary>是否正在运行。</summary>
        public bool IsRunning { get { return _running; } }

        /// <summary>诊断：读取结果通知（原始帧 + 解析出的 EPC），抓包页用。</summary>
        public event EventHandler<ReadAttemptEventArgs> ReadAttempt;

        /// <summary>警告（天线读失败等），由 AppHost 转发到日志。</summary>
        public event EventHandler<string> Warning;

        public ReaderPoller(IReaderClient client, TagPipeline pipeline, IRecordStore dedup,
            int pollIntervalMs, int readTimeoutMs)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));

            _client = client;
            _cfg = client.Config;
            _pipeline = pipeline;
            _dedup = dedup;
            _pollIntervalMs = Math.Max(50, pollIntervalMs);
            _readTimeoutMs = Math.Max(50, readTimeoutMs);

            // 帧级异常（校验失败/结构不合法）在客户端内部检测，这里统一转成
            // 诊断页的"接收异常"行。客户端与轮询器同生共死，无需手动解绑。
            _client.FrameIssue += OnFrameIssue;
        }

        public void Start()
        {
            if (_running || _disposed) return;

            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "ReaderPoller." + (_cfg == null ? "?" : _cfg.Id);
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
            int antenna = 0;

            while (_running && !_disposed)
            {
                try
                {
                    if (_cfg == null || !_cfg.Enabled)
                    {
                        Thread.Sleep(_pollIntervalMs);
                        continue;
                    }

                    // 设备没连上就歇一会（重连由 ConnectionMonitor 负责）
                    if (!_client.IsConnected)
                    {
                        if (!_client.EnsureConnected())
                        {
                            Thread.Sleep(Math.Max(500, _pollIntervalMs));
                            continue;
                        }
                    }

                    // 找一个该轮询的天线（跳过掩码关闭/未映射/未启用的）
                    int target = FindNextAntenna(antenna);
                    if (target < 0)
                    {
                        // 这台设备一个可轮询的天线都没有：歇久一点，别空转烧 CPU
                        Thread.Sleep(Math.Max(500, _pollIntervalMs));
                        continue;
                    }

                    antenna = target;
                    _currentAntenna = target;

                    PollOneAntenna(target);

                    Thread.Sleep(_pollIntervalMs);
                }
                catch (ThreadAbortException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 线程绝不能死：任何异常都吃掉继续下一轮
                    FailCount++;
                    RaiseWarning("设备[" + (_cfg == null ? "?" : _cfg.Name) + "] 轮询异常：" + ex.Message);
                    try { Thread.Sleep(500); } catch { }
                }
            }

            _currentAntenna = -1;
        }

        /// <summary>
        /// 从 <paramref name="from"/> 开始找下一个可轮询的天线（环形）。
        /// 找不到返回 -1。
        /// </summary>
        private int FindNextAntenna(int from)
        {
            for (int i = 0; i < 8; i++)
            {
                int idx = (from + i) % 8;
                if (_cfg.ShouldPollAntenna(idx)) return idx;
            }
            return -1;
        }

        /// <summary>
        /// 轮询单个天线：选天线 → 读 EPC → 交管道。
        /// </summary>
        private void PollOneAntenna(int antenna)
        {
            // ① 选天线（CMD=0x8B，DATA=[天线号, 0x00]）
            //    实测帧：A0 0A 01 8B 01 00 4D 00 00 00 02（Docs/04 §2.2）
            byte[] selectFrame = ReaderFrame.Build(0x01, 0x8B, new byte[] { (byte)antenna, 0x00 }, null);
            ReaderFrame selectReply = _client.Transact(selectFrame, _readTimeoutMs);

            RaiseAttempt(true, selectFrame, "选天线 " + antenna, false);

            if (selectReply == null)
            {
                FailCount++;
                // 不刷屏：单次失败很常见（该口没标签时也可能无应答），
                // 但抓包页必须能看到"发了没回"，否则排障时无法区分
                // "设备没回"和"我们没发/解析错"。
                RaiseAttempt(false, null, "无应答：" + SafeLastError(), true);
                return;
            }

            RaiseAttempt(false, selectReply.Raw, "选天线应答", false);

            // ② 从应答里取标签数量（末两字节，实测 00 01 / 00 02 / 00 00）
            int tagCount = ParseTagCount(selectReply);
            if (tagCount <= 0)
            {
                EmptyCount++;
                return;     // 该天线当前没有标签，正常情况
            }

            // ③ 逐个读 EPC（CMD=0x8B，DATA=[天线, 0x30, ...]）
            for (int t = 0; t < tagCount && _running; t++)
            {
                byte[] readFrame = BuildReadEpcFrame(antenna);
                ReaderFrame readReply = _client.Transact(readFrame, _readTimeoutMs);
                RaiseAttempt(true, readFrame, "读 EPC（天线 " + antenna + "）", false);

                if (readReply == null)
                {
                    FailCount++;
                    RaiseAttempt(false, null, "无应答：" + SafeLastError(), true);
                    continue;
                }

                RaiseAttempt(false, readReply.Raw, "读 EPC 应答", false);

                string epc = ExtractEpc(readReply);
                if (string.IsNullOrEmpty(epc)) continue;

                HitCount++;

                if (_pipeline != null)
                    _pipeline.Process(epc, _cfg, antenna, _dedup);
            }
        }

        /// <summary>
        /// 组"读 EPC"命令帧。
        ///
        /// <para>
        /// 【命令字来源】实测帧 <c>A0 13 01 8B 55 30 ...</c>（LEN=19），
        /// 其中 <c>0x30</c> 是 UHF Gen2 标准"读 EPC 区"命令字（Docs/04 §2.2）。
        /// 但<b>其余参数字节（0x55 及后续 12 字节）含义未确认</b>——
        /// 逆向只能看到字节，看不到语义。这里按"照抄实测帧结构 + 替换天线号"的方式组帧，
        /// 是最保守的做法：至少与旧版发出的字节形态一致。
        /// </para>
        ///
        /// <para>
        /// 【必须现场联调确认】拿到厂家协议文档后，这个方法的 DATA 区要按文档重写。
        /// 现在这样组帧，设备可能不认——所以界面上必须有"联调中"的提示，
        /// 不能让用户以为已经能用了。
        /// </para>
        /// </summary>
        private static byte[] BuildReadEpcFrame(int antenna)
        {
            // 实测：A0 13 01 8B | 55 30 00 00 00 00 00 00 00 00 00 00 00 01 1A | 38
            //       DATA 区 15 字节（LEN=0x13=19，总长 20，减去 5 个固定字节 = 15）
            byte[] data = new byte[15];
            data[0] = 0x55;                 // 实测固定值（含义未确认）
            data[1] = 0x30;                 // 读 EPC 区（UHF Gen2 标准命令字）
            data[2] = (byte)antenna;        // 天线号（照抄实测帧里天线在 DATA[2] 的位置）
            // data[3..12] 保持 0（实测帧里这一段基本为 0）
            data[13] = 0x01;                // 实测固定值
            data[14] = 0x1A;                // 实测固定值（可能是超时/长度参数）

            return ReaderFrame.Build(0x01, 0x8B, data, null);
        }

        /// <summary>
        /// 从选天线应答里取标签数量。
        ///
        /// <para>
        /// 【依据】实测帧末两字节 <c>00 02</c> / <c>00 01</c> / <c>00 00</c>
        /// 与当时的标签数吻合（Docs/04 §2.2 表格），推断为大端 uint16。
        /// 这是 <b>B 级推断</b>，不是 A 级确认——所以解析失败时按 0 处理（不读），
        /// 宁可漏读也不要按错误数量发一堆无意义的读命令。
        /// </para>
        /// </summary>
        private static int ParseTagCount(ReaderFrame frame)
        {
            if (frame == null || frame.Data == null || frame.Data.Length < 2) return 0;

            int n = frame.Data.Length;
            int count = (frame.Data[n - 2] << 8) | frame.Data[n - 1];

            // 防御：标签数量不可能超过几十个，异常值按 0 处理
            if (count < 0 || count > 64) return 0;
            return count;
        }

        /// <summary>
        /// 从读 EPC 应答里提取 EPC 十六进制字符串。
        ///
        /// <para>
        /// 【怎么找 EPC】标准 UHF Gen2 的 EPC 是 96 bit = 12 字节。
        /// 应答帧的 DATA 区里，前若干字节是命令/状态回显，EPC 在尾部。
        /// 这里按"取末尾 12 字节"处理（与实测帧 <c>... 00 01 1A 38</c> 的形态吻合）。
        /// </para>
        ///
        /// <para>
        /// 【B 级推断，必须现场校准】真正的偏移要拿真实设备的应答帧来定。
        /// 所以这个方法留了"整个 DATA 区也一起给诊断页看"的通道——
        /// 联调时工程师看诊断页就能确定偏移，然后改这一处。
        /// </para>
        /// </summary>
        private static string ExtractEpc(ReaderFrame frame)
        {
            if (frame == null || frame.Data == null || frame.Data.Length < 12) return null;

            int start = frame.Data.Length - 12;
            byte[] epc = new byte[12];
            Array.Copy(frame.Data, start, epc, 0, 12);

            // 全 0 视为无效（设备没读到标签时常返回全 0）
            bool allZero = true;
            for (int i = 0; i < epc.Length; i++)
            {
                if (epc[i] != 0) { allZero = false; break; }
            }
            if (allZero) return null;

            return ReaderFrame.ToHex(epc).Replace(" ", "");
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
            e.ReaderId = _cfg == null ? "" : _cfg.Id;

            try { handler(this, e); }
            catch { }
        }

        /// <summary>客户端检测到的帧级异常 → 诊断页的异常接收行。</summary>
        private void OnFrameIssue(object sender, ReaderFrameIssueEventArgs e)
        {
            if (e == null) return;
            RaiseAttempt(false, e.Raw, e.Note, true, e.IsChecksumFailure);
        }

        /// <summary>
        /// 读客户端最近一次失败原因。
        /// <para>
        /// LastError 内部会拿通讯锁；这里在 Transact 已经返回之后调用，
        /// 正常不会阻塞。仍做兜底，避免任何异常把轮询线程带崩。
        /// </para>
        /// </summary>
        private string SafeLastError()
        {
            try
            {
                string err = _client.LastError;
                return string.IsNullOrEmpty(err) ? "未知原因" : err;
            }
            catch
            {
                return "未知原因";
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
