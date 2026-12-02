using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using RFIDPostPro.Business;
using RFIDPostPro.App.Services;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 通讯诊断页 VM（设计稿 page=diagnostics）。
    ///
    /// <para>
    /// 【为什么这页必须有】Docs/06 §1.2 最后一行：旧版最大的痛点就是通讯
    /// （9,828 次重连失败、1,524 次定长读错位）。没有原始报文监视，
    /// 现场只能靠猜——"到底是设备没回，还是我们解析错了？"
    /// 这页把每个字节都摆出来，让问题一眼可见。
    /// </para>
    ///
    /// <para>
    /// 【性能红线：高频刷新必须节流】<br/>
    /// 6 台设备 × 8 天线 × 每 200ms 一轮 = 峰值约 240 条/秒。
    /// 每条都直接往 ObservableCollection 里加会让 UI 线程被淹。
    /// 做法：后台只往环形缓冲里塞（无锁），UI 用 200ms 定时器批量取一批渲染。
    /// 这是高频日志窗口的标准解法（Docs/07 data-points 第 3 条"高频刷新用节流"）。
    /// </para>
    ///
    /// <para>
    /// 【最多保留 5000 条】设计稿写的"最多保留 5,000 条"。再多内存吃紧，
    /// 且人眼根本翻不到。
    /// </para>
    /// </summary>
    public class DiagnosticsViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;

        private const int MaxRows = 5000;
        private const int BatchPerTick = 200;      // 每 200ms 最多渲染 200 条

        /// <summary>后台缓冲（通讯线程写，UI 定时器读）。</summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<CommTraceEventArgs> _buffer =
            new System.Collections.Concurrent.ConcurrentQueue<CommTraceEventArgs>();

        /// <summary>已渲染过的报文（筛选切换时重建视图用，最多 5000 条）。</summary>
        private readonly System.Collections.Generic.List<CommTraceEventArgs> _all =
            new System.Collections.Generic.List<CommTraceEventArgs>();

        public ObservableCollection<TraceRowViewModel> Rows { get; private set; }

        private bool _isCapturing;
        private bool _onlyAbnormal;
        private bool _showHex = true;
        private string _deviceFilter = "全部设备";
        private string _directionFilter = "全部方向";

        private long _sentFrames;
        private long _receivedFrames;
        private long _checksumFailures;
        private double _averageRoundTripMs;

        /// <summary>每个链路最近一次发送时刻（用于估算往返耗时）。</summary>
        private readonly System.Collections.Generic.Dictionary<string, DateTime> _lastSendAt =
            new System.Collections.Generic.Dictionary<string, DateTime>();

        public ObservableCollection<string> DeviceOptions { get; private set; }
        public ObservableCollection<string> DirectionOptions { get; private set; }

        public ICommand ToggleCaptureCommand { get; private set; }
        public ICommand ClearCommand { get; private set; }

        /// <summary>新行追加（View 判断贴底滚动）。</summary>
        public event EventHandler RowsAppended;

        public DiagnosticsViewModel(AppHost host, MainViewModel main)
        {
            _host = host;
            _main = main;

            Rows = new ObservableCollection<TraceRowViewModel>();
            DeviceOptions = new ObservableCollection<string> { "全部设备" };
            DirectionOptions = new ObservableCollection<string> { "全部方向", "仅发送", "仅接收" };

            ToggleCaptureCommand = new RelayCommand(ToggleCapture);
            ClearCommand = new RelayCommand(Clear);

            ReloadDeviceOptions();

            // UI 定时器批量消费缓冲（200ms 一批）
            System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(200);
            timer.Tick += (s, e) => FlushBuffer();
            timer.Start();
        }

        /// <summary>是否正在抓包（决定是否订阅 AppHost.Trace）。</summary>
        public bool IsCapturing
        {
            get { return _isCapturing; }
            private set
            {
                if (Set(ref _isCapturing, value))
                {
                    RaiseAll(nameof(CaptureButtonText), nameof(IsEmpty),
                             nameof(EmptyTitleText), nameof(EmptyHintText));
                }
            }
        }

        public string CaptureButtonText
        {
            get { return _isCapturing ? "停止抓包" : "开始抓包"; }
        }

        /// <summary>只显示异常帧（粘包/校验失败）。</summary>
        public bool OnlyAbnormal
        {
            get { return _onlyAbnormal; }
            set
            {
                if (!Set(ref _onlyAbnormal, value)) return;
                RebuildView();
            }
        }

        /// <summary>十六进制显示（关掉显示可读文本）。</summary>
        public bool ShowHex
        {
            get { return _showHex; }
            set
            {
                if (!Set(ref _showHex, value)) return;

                for (int i = 0; i < Rows.Count; i++)
                    Rows[i].ShowHex = value;
            }
        }

        public string DeviceFilter
        {
            get { return _deviceFilter; }
            set
            {
                if (!Set(ref _deviceFilter, value)) return;
                RebuildView();
            }
        }

        public string DirectionFilter
        {
            get { return _directionFilter; }
            set
            {
                if (!Set(ref _directionFilter, value)) return;
                RebuildView();
            }
        }

        public long SentFrames
        {
            get { return _sentFrames; }
            private set { if (Set(ref _sentFrames, value)) Raise(nameof(SentFramesText)); }
        }

        public long ReceivedFrames
        {
            get { return _receivedFrames; }
            private set { if (Set(ref _receivedFrames, value)) Raise(nameof(ReceivedFramesText)); }
        }

        public long ChecksumFailures
        {
            get { return _checksumFailures; }
            private set { if (Set(ref _checksumFailures, value)) Raise(nameof(ChecksumFailuresText)); }
        }

        public double AverageRoundTripMs
        {
            get { return _averageRoundTripMs; }
            private set { if (Set(ref _averageRoundTripMs, value)) Raise(nameof(AverageRoundTripText)); }
        }

        public string SentFramesText { get { return _sentFrames.ToString("N0"); } }
        public string ReceivedFramesText { get { return _receivedFrames.ToString("N0"); } }
        public string ChecksumFailuresText { get { return _checksumFailures.ToString("N0"); } }
        public string AverageRoundTripText { get { return _averageRoundTripMs.ToString("0"); } }

        public bool IsEmpty
        {
            get { return Rows.Count == 0; }
        }

        /// <summary>空态标题：抓包已开但还没数据时不能再说“未开始抓包”。</summary>
        public string EmptyTitleText
        {
            get { return _isCapturing ? "等待报文…" : "未开始抓包"; }
        }

        /// <summary>空态提示：区分“没点开始”和“点了但设备没回”。</summary>
        public string EmptyHintText
        {
            get
            {
                return _isCapturing
                    ? "抓包已开启，正在等待设备收发；若长时间没有数据，请检查顶栏是否在采集、设备是否已连接"
                    : "点右上角「开始抓包」，会实时显示收发报文";
            }
        }

        public string BufferText
        {
            get { return "缓冲 " + Rows.Count.ToString("N0") + " / " + MaxRows.ToString("N0"); }
        }

        public string HeaderSubText
        {
            get { return "实时 · 最多保留 " + MaxRows.ToString("N0") + " 条"; }
        }

        // ---------- 抓包控制 ----------

        private void ToggleCapture()
        {
            if (_isCapturing)
            {
                _host.Trace -= OnTrace;
                IsCapturing = false;
                _main.Logs.AppendNotice("已停止抓包");
            }
            else
            {
                _host.Trace += OnTrace;
                IsCapturing = true;
                _main.Logs.AppendNotice("已开始抓包（会略微增加 CPU 占用，排障后建议关闭）");
            }
        }

        /// <summary>通讯线程调：只入缓冲，不做任何 UI 操作。</summary>
        private void OnTrace(object sender, CommTraceEventArgs e)
        {
            if (e == null) return;

            // 无锁入队（ConcurrentQueue），UI 定时器批量取
            _buffer.Enqueue(e);
        }

        /// <summary>UI 定时器调：批量取出并渲染（每批最多 200 条）。</summary>
        private void FlushBuffer()
        {
            int n = 0;
            CommTraceEventArgs e;

            while (n < BatchPerTick && _buffer.TryDequeue(out e))
            {
                n++;

                // 统计（不受筛选影响，KPI 要反映真实总数）
                if (e.IsSend)
                {
                    SentFrames++;
                    _lastSendAt[e.Channel] = e.Time;
                }
                else
                {
                    ReceivedFrames++;

                    // 平均往返：同一链路「发送 → 接收」的间隔，做指数滑动平均。
                    // 不做严格请求配对（协议无序号），但趋势足够判断链路是否变慢。
                    DateTime lastSend;
                    if (!string.IsNullOrEmpty(e.Channel) &&
                        _lastSendAt.TryGetValue(e.Channel, out lastSend))
                    {
                        double ms = (e.Time - lastSend).TotalMilliseconds;
                        if (ms >= 0 && ms < 60000)
                        {
                            double avg = _averageRoundTripMs;
                            AverageRoundTripMs = avg <= 0 ? ms : avg * 0.8 + ms * 0.2;
                        }
                    }
                }

                if (e.IsChecksumFailure) ChecksumFailures++;

                // 全量缓冲：筛选条件变了可以重建（KPI 与视图互不影响）
                _all.Add(e);
                while (_all.Count > MaxRows)
                    _all.RemoveAt(0);

                // 筛选
                if (!Matches(e)) continue;

                Rows.Add(new TraceRowViewModel(e, _showHex));

                while (Rows.Count > MaxRows)
                    Rows.RemoveAt(0);
            }

            if (n == 0) return;

            RaiseAll(nameof(BufferText), nameof(IsEmpty));

            EventHandler handler = RowsAppended;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); }
                catch { }
            }
        }

        private void Clear()
        {
            Rows.Clear();
            _all.Clear();
            _lastSendAt.Clear();
            SentFrames = 0;
            ReceivedFrames = 0;
            ChecksumFailures = 0;
            AverageRoundTripMs = 0;

            while (_buffer.TryDequeue(out _)) { }   // 清空后台残留

            RaiseAll(nameof(BufferText), nameof(IsEmpty));
        }

        /// <summary>当前筛选条件是否命中一条报文。</summary>
        private bool Matches(CommTraceEventArgs e)
        {
            if (_onlyAbnormal && !e.IsAbnormal) return false;
            if (_deviceFilter != "全部设备" && e.Channel != _deviceFilter) return false;
            if (_directionFilter == "仅发送" && !e.IsSend) return false;
            if (_directionFilter == "仅接收" && e.IsSend) return false;
            return true;
        }

        /// <summary>筛选条件变化后从全量缓冲重建报文视图。</summary>
        private void RebuildView()
        {
            Rows.Clear();
            for (int i = 0; i < _all.Count; i++)
            {
                if (Matches(_all[i]))
                    Rows.Add(new TraceRowViewModel(_all[i], _showHex));
            }

            RaiseAll(nameof(BufferText), nameof(IsEmpty));
        }

        private void ReloadDeviceOptions()
        {
            DeviceOptions.Clear();
            DeviceOptions.Add("全部设备");

            if (_host.Settings == null || _host.Settings.Reader == null) return;

            for (int i = 0; i < _host.Settings.Reader.Devices.Count; i++)
            {
                var cfg = _host.Settings.Reader.Devices[i];
                if (cfg == null) continue;
                DeviceOptions.Add(cfg.Id);
            }

            DeviceOptions.Add("MES");
        }
    }

    /// <summary>报文流的一行。</summary>
        public class TraceRowViewModel
        {
        public TraceRowViewModel(CommTraceEventArgs e, bool showHex)
        {
            TimeText = e.Time.ToString("HH:mm:ss.fff");
            Channel = e.Channel;
            DirectionText = e.IsSend ? "→ " + e.Channel : "← " + e.Channel;
            IsSend = e.IsSend;
            IsAbnormal = e.IsAbnormal;
            Note = e.Note;
            _raw = e.Raw;
            _showHex = showHex;
        }

        private readonly byte[] _raw;
        private bool _showHex;

        /// <summary>切换十六进制 / 可读文本（界面开关直接改它，历史行一起刷新）。</summary>
        public bool ShowHex
        {
            get { return _showHex; }
            set
            {
                if (_showHex == value) return;
                _showHex = value;
                RaisePayload();
            }
        }

        private void RaisePayload()
        {
            // TraceRowViewModel 不是 ViewModelBase（高频行，省通知开销），
            // 这里手动触发一次 PropertyChanged 即可。
            var handler = PropertyChanged;
            if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("PayloadText"));
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public string PayloadText
        {
            get
            {
                if (_raw == null || _raw.Length == 0) return "";
                return _showHex
                    ? ReaderFrame.ToHex(_raw)
                    : System.Text.Encoding.ASCII.GetString(_raw).Trim();
            }
        }

        public string TimeText { get; private set; }
        public string Channel { get; private set; }
        public string DirectionText { get; private set; }
        public bool IsSend { get; private set; }
        public bool IsAbnormal { get; private set; }
        public string Note { get; private set; }
    }
}
