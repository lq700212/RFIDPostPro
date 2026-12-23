using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 按行收发的 MES 客户端（TCP 客户端 / TCP 服务端 / 串口三种链路共用）。
    ///
    /// <para>
    /// 【治重连风暴】本类<b>不做自动重连</b>——由上层 ConnectionMonitor 按退避调度。
    /// 本类只负责"连上 / 发一段文本 / 按行收应答 / 报断线"。
    /// </para>
    ///
    /// <para>
    /// 【治定长读】旧版按定长 17 字节读回复，遇到 19 字节报文就报错断连（1,524 次）。
    /// 本类按行结束符流式分帧，不假定长度；配置留空（默认）时按 REC / ERR 头 +
    /// 19 字节空格填充 + 静默冲刷分帧（旧线抓包实测业务帧与回包都不带换行）。
    /// </para>
    ///
    /// <para>
    /// 【保活】旧线抓包实测约每秒发一条裸 <c>ALIVE</c>（5 字节、不带换行），服务端只回
    /// TCP ACK。连接建立后启动独立保活线程，与业务发送共用 <c>_sendLock</c> 互斥；
    /// 断开 / 重连 / 释放时停止。
    /// </para>
    ///
    /// <para>
    /// 【读线程为何常驻】服务器随时可能回包，不读就会堆积在接收缓冲里。
    /// 连上就起读线程，断开即退。
    /// </para>
    /// </summary>
    public sealed class MesClient : IMesClient
    {
        private readonly MesSettings _cfg;
        private readonly IByteLink _link;
        private readonly Encoding _encoding;
        private readonly string _lineEnding;

        private readonly object _sync = new object();
        private readonly object _sendLock = new object();

        private readonly List<byte> _rxBuffer = new List<byte>(4096);
        private readonly byte[] _readChunk = new byte[4096];

        private Thread _readerThread;
        private volatile bool _readerRunning;
        private int _generation;

        private Thread _aliveThread;
        private volatile bool _aliveRunning;
        private int _aliveGeneration;

        private volatile bool _disposed;
        private volatile bool _connected;
        private volatile string _lastError;

        /// <summary>
        /// 内部使用，外部一律走 <see cref="MesClientFactory.Create"/>。
        /// </summary>
        internal MesClient(MesSettings cfg, IByteLink link)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));
            if (link == null) throw new ArgumentNullException(nameof(link));

            _cfg = cfg;
            _link = link;
            _encoding = MesMessageCodec.ResolveEncoding(cfg);
            _lineEnding = MesMessageCodec.ResolveLineEnding(cfg);

            TcpServerLink server = link as TcpServerLink;
            if (server != null)
                server.PeerConnected += OnPeerConnected;
        }

        public bool IsConnected { get { return _connected; } }

        public bool NeedsReconnect { get { return true; } }

        public string TransportText
        {
            get
            {
                switch (_cfg.TransportValue)
                {
                    case MesTransport.TcpServer: return LocCore.T("TCP 服务端");
                    case MesTransport.Serial: return LocCore.T("串口");
                    default: return LocCore.T("TCP 客户端");
                }
            }
        }

        /// <summary>最近一次错误文本。无锁读（断线重连时会持锁做连接尝试，界面不能跟着卡）。</summary>
        public string LastError { get { return _lastError; } }

        public event EventHandler<bool> ConnectionChanged;
        public event EventHandler<MesReplyEventArgs> ReplyReceived;
        public event EventHandler<string> AliveSent;

        public bool EnsureConnected()
        {
            lock (_sync)
            {
                if (_disposed) return false;
                if (_connected && _link.IsOpen) return true;

                StopReaderNoLock();

                string error;
                if (!_link.Open(Math.Max(300, _cfg.ConnectTimeoutMs), out error))
                {
                    _lastError = error;
                    SetConnected(false);
                    return false;
                }

                lock (_rxBuffer) { _rxBuffer.Clear(); }
                StartReaderNoLock();
                StartAliveNoLock();

                _lastError = null;
                SetConnected(true);
                return true;
            }
        }

        public bool SendLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            if (!EnsureConnected()) return false;

            // 发送与接收用不同锁：读线程阻塞在 Read 上时不能挡住发送
            lock (_sendLock)
            {
                try
                {
                    // 按配置补行结束符（默认留空 = 不补，与旧线现场程序实测字节一致）。
                    // 调用方传进来的是 BuildUpText 的正文（不含结束符）；已带结束符的不重复追加。
                    string payload = MesMessageCodec.WithLineEnding(line, _cfg);
                    byte[] data = _encoding.GetBytes(payload);
                    _link.Write(data, 0, data.Length);
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = LocCore.F("发送失败：{0}", ex.Message);
                    // 不能调 Disconnect()：那个入口用于主动断开、会把 _lastError 清空，
                    // 这里必须保留"发送失败"原因给断开日志用（内联同一套收尾）。
                    lock (_sync)
                    {
                        StopReaderNoLock();
                        SetConnected(false);
                    }
                    return false;
                }
            }
        }

        public void Disconnect()
        {
            lock (_sync)
            {
                StopReaderNoLock();
                // 主动断开没有失败原因：清掉上一次的旧错误，否则日志会把上一次的
                // "对端关闭连接"误报成本次原因（界面退出/热更时尤其误导）。
                _lastError = null;
                SetConnected(false);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_sync)
            {
                StopReaderNoLock();
                _lastError = null;
                SetConnected(false);
            }

            Thread t = _readerThread;
            _readerThread = null;
            try { if (t != null) t.Join(500); } catch { }
            try { _link.Dispose(); } catch { }
        }

        // ---------- 内部 ----------

        private void StartReaderNoLock()
        {
            int generation = ++_generation;
            _readerRunning = true;

            Thread thread = new Thread(() => ReadLoop(generation));
            thread.IsBackground = true;   // 后台线程：进程退出不被它拖住
            thread.Name = "MesClient.Read";
            thread.Start();

            _readerThread = thread;
        }

        private void StopReaderNoLock()
        {
            _readerRunning = false;
            _generation++;
            StopAliveNoLock();
            try { _link.Close(); } catch { }
        }

        /// <summary>
        /// 启动保活线程（调用方持 <c>_sync</c>）。只对 TCP / 串口等长连接生效；
        /// HTTP / 不上报客户端不经过本类。关闭开关或文本留空则不启动。
        /// </summary>
        private void StartAliveNoLock()
        {
            StopAliveNoLock();

            if (!_cfg.AliveEnabled || string.IsNullOrEmpty(_cfg.AliveText)) return;

            int generation = ++_aliveGeneration;
            _aliveRunning = true;

            Thread thread = new Thread(() => AliveLoop(generation));
            thread.IsBackground = true;
            thread.Name = "MesClient.Alive";
            thread.Start();

            _aliveThread = thread;
        }

        /// <summary>
        /// 停止保活线程（调用方持 <c>_sync</c>）。若当前就是保活线程自身（发送失败收尾，
        /// 调用方走 <c>OnAliveFailed</c>），不 Join 自己。只停线程，不关连接。
        /// </summary>
        private void StopAliveNoLock()
        {
            _aliveRunning = false;
            _aliveGeneration++;

            Thread thread = _aliveThread;
            _aliveThread = null;
            if (thread != null && thread != Thread.CurrentThread)
            {
                try { thread.Join(500); } catch { }
            }
        }

        /// <summary>
        /// 保活循环：按 <see cref="MesSettings.AliveIntervalMs"/> 原样写 <see cref="MesSettings.AliveText"/>
        /// （不追加行结束符）。与业务发送共用 <c>_sendLock</c>，不会把业务帧切碎。
        /// </summary>
        private void AliveLoop(int generation)
        {
            string text = _cfg.AliveText ?? "";
            if (text.Length == 0) return;

            int interval = Math.Max(100, _cfg.AliveIntervalMs);
            byte[] payload = _encoding.GetBytes(text);
            int waited = 0;

            while (_aliveRunning && !_disposed && generation == Volatile.Read(ref _aliveGeneration))
            {
                try { Thread.Sleep(50); } catch { }
                waited += 50;
                if (waited < interval) continue;
                waited = 0;

                if (!_connected || _disposed || generation != Volatile.Read(ref _aliveGeneration)) break;

                bool sent = false;
                try
                {
                    lock (_sendLock)
                    {
                        if (!_connected || _disposed || generation != Volatile.Read(ref _aliveGeneration)) break;
                        _link.Write(payload, 0, payload.Length);
                        sent = true;
                    }
                }
                catch (Exception ex)
                {
                    OnAliveFailed(generation, ex);
                    break;
                }

                // 锁外通知：订阅方写日志等操作不应占着发送锁
                if (sent) RaiseAliveSent(text);
            }
        }

        private void RaiseAliveSent(string text)
        {
            EventHandler<string> handler = AliveSent;
            if (handler == null) return;
            try { handler(this, text); }
            catch { /* 订阅方异常不影响保活线程 */ }
        }

        /// <summary>保活写失败：与业务发送失败同口径，保留原因并断开让上层重连。</summary>
        private void OnAliveFailed(int generation, Exception ex)
        {
            lock (_sync)
            {
                if (_disposed || generation != _aliveGeneration || !_aliveRunning) return;

                _lastError = LocCore.F("保活发送失败：{0}", ex.Message);
                StopReaderNoLock();
                SetConnected(false);
            }
        }

        /// <summary>
        /// 读静默（200ms 无数据）时冲刷无换行残帧：服务端应答可能不带结束符、
        /// 也不足 19 字节填充（或自定义格式），靠静默边界吐出最后一段。
        /// 带换行配置仍按行结束符分帧，静默时不提前吐半行。
        /// </summary>
        private void FlushIdleTail()
        {
            if (!string.IsNullOrEmpty(_lineEnding)) return;

            List<string> lines = null;
            lock (_rxBuffer)
            {
                if (_rxBuffer.Count > 0)
                    lines = MesMessageCodec.FlushPending(_rxBuffer, _encoding);
            }

            if (lines == null) return;
            for (int i = 0; i < lines.Count; i++)
                RaiseReply(lines[i]);
        }

        /// <summary>读线程退出（对端 FIN / 异常）时冲刷缓冲里最后一段残帧。</summary>
        private void FlushExitTail()
        {
            List<string> lines;
            lock (_rxBuffer)
            {
                lines = MesMessageCodec.FlushPending(_rxBuffer, _encoding);
            }

            for (int i = 0; i < lines.Count; i++)
                RaiseReply(lines[i]);
        }

        private void ReadLoop(int generation)
        {
            string reason = LocCore.T("对端关闭连接");
            long linkGeneration = LinkGeneration();

            try
            {
                while (_readerRunning && !_disposed)
                {
                    int n = _link.Read(_readChunk, 0, _readChunk.Length, 200);
                    if (n < 0) break;
                    if (n == 0)
                    {
                        FlushIdleTail();
                        continue;
                    }

                    List<string> lines;
                    lock (_rxBuffer)
                    {
                        for (int i = 0; i < n; i++)
                            _rxBuffer.Add(_readChunk[i]);

                        lines = MesMessageCodec.ExtractLines(_rxBuffer, _lineEnding, _encoding);
                    }

                    for (int i = 0; i < lines.Count; i++)
                        RaiseReply(lines[i]);
                }
            }
            catch (Exception ex)
            {
                reason = LocCore.F("接收失败：{0}", ex.Message);
            }

            // ---- 线程退出后的收尾（C# 不允许在 finally 里 return，所以放在这里）----
            if (generation != Volatile.Read(ref _generation)) return;

            // 当前会话的读循环真正结束：先送出最后一段残帧（对端关闭前可能只发到一半边界）
            FlushExitTail();

            lock (_sync)
            {
                if (generation != Volatile.Read(ref _generation)) return;

                if (_disposed)
                {
                    try { _link.Close(); } catch { }
                    SetConnected(false);
                    return;
                }

                // 服务端模式：对端已带着新连接回来了，直接接着读，连接状态不翻转
                if (LinkGeneration() != linkGeneration)
                {
                    lock (_rxBuffer) { _rxBuffer.Clear(); }
                    StartReaderNoLock();
                    return;
                }

                if (_readerRunning) _lastError = reason;
                StopAliveNoLock();
                try { _link.Close(); } catch { }
                SetConnected(false);
            }
        }

        private long LinkGeneration()
        {
            TcpServerLink server = _link as TcpServerLink;
            return server == null ? 0 : server.AcceptGeneration;
        }

        private void OnPeerConnected()
        {
            if (_connected || _disposed) return;
            try { System.Threading.Tasks.Task.Run(() => { try { EnsureConnected(); } catch { } }); } catch { }
        }

        private void RaiseReply(string line)
        {
            EventHandler<MesReplyEventArgs> handler = ReplyReceived;
            if (handler == null) return;

            try { handler(this, new MesReplyEventArgs(MesMessageCodec.PeekReply(line, _cfg), line)); }
            catch { /* 订阅方异常不影响读线程 */ }
        }

        private void SetConnected(bool value)
        {
            if (_connected == value) return;

            _connected = value;
            EventHandler<bool> handler = ConnectionChanged;
            if (handler == null) return;

            try { handler(this, value); }
            catch { }
        }
    }

    /// <summary>
    /// HTTP 方式的 MES 客户端：每条记录发一个 GET / POST 请求，把响应交给应答判定。
    ///
    /// <para>
    /// 【与行模式表现一致】<see cref="SendLine"/> 里同步完成请求，并在返回前把
    /// "应答文本"通过 <see cref="ReplyReceived"/> 交回，所以上报调度不需要区分传输方式。
    /// </para>
    ///
    /// <para>
    /// 【怎么算成功】没配关键字时，HTTP 2xx 即成功；配了关键字就按关键字判定响应体，
    /// 判不出来或非 2xx 时 <see cref="SendLine"/> 返回 false，由调度按"发送失败"重发。
    /// </para>
    /// </summary>
    public sealed class MesHttpClient : IMesClient
    {
        // 这两个实现不发连接事件 / 应答以外的通知，接口要求必须有成员，警告无意义
#pragma warning disable 0067

        private readonly MesSettings _cfg;
        private readonly Encoding _encoding;
        private volatile string _lastError;

        internal MesHttpClient(MesSettings cfg)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));
            _cfg = cfg;
            _encoding = MesMessageCodec.ResolveEncoding(cfg);
        }

        /// <summary>HTTP 没有长连接，地址配了就算可用。</summary>
        public bool IsConnected { get { return true; } }

        public bool NeedsReconnect { get { return false; } }

        public string TransportText { get { return "HTTP"; } }

        public string LastError { get { return _lastError; } }

        public event EventHandler<bool> ConnectionChanged;
        public event EventHandler<MesReplyEventArgs> ReplyReceived;
        // HTTP 每条记录独立请求，没有长连接保活心跳
        public event EventHandler<string> AliveSent;

        public bool EnsureConnected() { return true; }

        public void Disconnect() { }

        public void Dispose() { }

        public bool SendLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;

            string body = line.TrimEnd('\r', '\n');
            bool isGet = string.Equals(_cfg.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase);

            string url = _cfg.Url ?? "";
            if (isGet && body.Length > 0)
                url += (url.IndexOf('?') >= 0 ? "&" : "?") + body;

            try
            {
                System.Net.HttpWebRequest request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                request.Method = isGet ? "GET" : "POST";
                request.Timeout = Math.Max(500, _cfg.SendTimeoutMs);
                request.ReadWriteTimeout = Math.Max(500, _cfg.SendTimeoutMs);
                request.KeepAlive = false;
                request.UserAgent = "RFIDPostPro";

                if (!isGet)
                {
                    request.ContentType = string.IsNullOrWhiteSpace(_cfg.HttpContentType)
                        ? "text/plain"
                        : _cfg.HttpContentType;

                    byte[] payload = _encoding.GetBytes(body);
                    request.ContentLength = payload.Length;
                    using (System.IO.Stream stream = request.GetRequestStream())
                    {
                        stream.Write(payload, 0, payload.Length);
                    }
                }

                // 附加请求头：每行一条 "名称: 值"
                string[] headers = _cfg.HttpHeaders.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < headers.Length; i++)
                {
                    int colon = headers[i].IndexOf(':');
                    if (colon <= 0) continue;
                    request.Headers.Add(headers[i].Substring(0, colon).Trim(), headers[i].Substring(colon + 1).Trim());
                }

                int status;
                string responseText;
                using (System.Net.WebResponse response = request.GetResponse())
                {
                    status = (int)((System.Net.HttpWebResponse)response).StatusCode;
                    responseText = ReadBody(response);
                }

                return Deliver(status, responseText);
            }
            catch (System.Net.WebException ex)
            {
                // 服务器给了回应但状态码不对（4xx / 5xx）：把回应交给关键字判定
                if (ex.Response != null)
                {
                    using (ex.Response)
                    {
                        int status = (int)((System.Net.HttpWebResponse)ex.Response).StatusCode;
                        return Deliver(status, ReadBody(ex.Response));
                    }
                }

                _lastError = LocCore.F("HTTP 请求失败：{0}", ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                _lastError = LocCore.F("HTTP 请求失败：{0}", ex.Message);
                return false;
            }
        }

        /// <summary>把响应交出去并给出"这次发送算不算成功"。</summary>
        private bool Deliver(int status, string responseText)
        {
            bool ok = status >= 200 && status < 300;
            bool noKeywords = string.IsNullOrWhiteSpace(_cfg.SuccessKeywords)
                              && string.IsNullOrWhiteSpace(_cfg.FailureKeywords);

            string line = ok && noKeywords
                ? MesMessageCodec.DefaultSuccessKeywords            // 没配关键字：2xx 就是成功
                : "HTTP " + status + " " + responseText;

            EventHandler<MesReplyEventArgs> handler = ReplyReceived;
            if (handler != null)
            {
                try { handler(this, new MesReplyEventArgs(MesMessageCodec.PeekReply(line, _cfg), line)); }
                catch { }
            }

            if (!ok) _lastError = "HTTP " + status;
            return ok;
        }

        private string ReadBody(System.Net.WebResponse response)
        {
            try
            {
                using (System.IO.Stream stream = response.GetResponseStream())
                using (System.IO.StreamReader reader = new System.IO.StreamReader(stream, _encoding))
                {
                    string text = reader.ReadToEnd();
                    if (text == null) return string.Empty;

                    // 错误页可能有几十 KB，诊断页只需要看个开头
                    text = text.Trim();
                    return text.Length > 2000 ? text.Substring(0, 2000) + "…" : text;
                }
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    /// <summary>"不上报"的空实现：采集照常，记录不发给任何人。</summary>
    public sealed class MesNullClient : IMesClient
    {
#pragma warning disable 0067

        public bool IsConnected { get { return false; } }

        public bool NeedsReconnect { get { return false; } }

        public string TransportText { get { return LocCore.T("不上报"); } }

        public string LastError { get { return null; } }

        public event EventHandler<bool> ConnectionChanged;
        public event EventHandler<MesReplyEventArgs> ReplyReceived;
        // 不上报模式没有连接，也不发保活心跳
        public event EventHandler<string> AliveSent;

        public bool EnsureConnected() { return false; }

        public bool SendLine(string line) { return false; }

        public void Disconnect() { }

        public void Dispose() { }
    }

    /// <summary>按配置的传输方式创建 MES 客户端。</summary>
    public static class MesClientFactory
    {
        public static IMesClient Create(MesSettings cfg)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));

            switch (cfg.TransportValue)
            {
                case MesTransport.None:
                    return new MesNullClient();

                case MesTransport.Http:
                    return new MesHttpClient(cfg);

                case MesTransport.Serial:
                    return new MesClient(cfg, new SerialLink(cfg.SerialPort, cfg.BaudRate));

                case MesTransport.TcpServer:
                    return new MesClient(cfg, new TcpServerLink(cfg.Port, cfg.Ip));

                default:
                    return new MesClient(cfg, new TcpClientLink(cfg.Ip, cfg.Port));
            }
        }
    }
}
