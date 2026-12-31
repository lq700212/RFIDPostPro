using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Kaleidoscope.Utils;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// 一条可读写的字节链路。读写器与 MES 的 TCP 客户端 / TCP 服务端 / 串口
    /// 都实现它，上层客户端只面对"打开、读、写、关"，不关心底下是网口还是串口。
    ///
    /// <para>
    /// 【Read 的返回值约定（全链路统一，上层不用分情况判断）】
    /// <list type="bullet">
    /// <item><c>&gt; 0</c>：读到了这么多字节</item>
    /// <item><c>0</c>：这段时间没有数据（读超时，正常路径，继续读即可）</item>
    /// <item><c>-1</c>：对端正常关闭了连接</item>
    /// <item>抛异常：链路坏了（设备拔掉、串口被占用、网线断）</item>
    /// </list>
    /// </para>
    /// </summary>
    internal interface IByteLink : IDisposable
    {
        /// <summary>链路当前是否可用。</summary>
        bool IsOpen { get; }

        /// <summary>对端描述（如 <c>192.168.0.171:4001</c>、<c>COM3</c>），日志与诊断用。</summary>
        string RemoteDescription { get; }

        /// <summary>
        /// 打开链路。已打开时直接返回 true（幂等）。阻塞不超过 <paramref name="timeoutMs"/>。
        /// </summary>
        bool Open(int timeoutMs, out string error);

        /// <summary>读数据，返回值约定见类说明。</summary>
        int Read(byte[] buffer, int offset, int count, int timeoutMs);

        /// <summary>写数据。失败抛异常，由调用方处理。</summary>
        void Write(byte[] buffer, int offset, int count);

        /// <summary>关闭链路（可重复调用）。</summary>
        void Close();
    }

    /// <summary>
    /// 链路层的异常分类（TCP 客户端 / 服务端共用）。
    /// </summary>
    internal static class LinkErrors
    {
        /// <summary>
        /// 判断 <see cref="NetworkStream.Read"/> 抛出的 <see cref="IOException"/> 是不是"读超时"。
        ///
        /// <para>
        /// 【必须按 Socket 错误码判断，不能只看异常文本】<br/>
        /// .NET Framework 在中文 Windows 上的读超时是：
        /// <c>IOException("无法从传输连接中读取数据: 由于连接方在一段时间后没有正确答复或连接的主机没有反应，连接尝试失败。",
        /// new SocketException(10060))</c>。
        /// 消息里既没有 "timed out" 也没有"超时"二字，按文本判断会漏判，
        /// 把正常读超时当成真断线：读线程每 200ms 退出一次、连接断了又重连，
        /// 现场表现为"设备一直连上又断开"（2026-12-10 事故根因）。
        /// </para>
        /// </summary>
        internal static bool IsReadTimeout(IOException ex)
        {
            // ① 最可靠：读超时 = SocketException(TimedOut / 10060)
            SocketException socket = ex.InnerException as SocketException;
            if (socket != null) return socket.SocketErrorCode == SocketError.TimedOut;

            // ② 个别运行库把读超时包成 TimeoutException
            if (ex.InnerException is TimeoutException) return true;

            // ③ 文本兜底（自定义链路 / 其他框架实现）
            string message = (ex.Message ?? "").ToLowerInvariant();
            return message.Contains("timed out") || message.Contains("超时") || message.Contains("wsaetimeout");
        }
    }

    /// <summary>
    /// 主动连接对端的 TCP 链路（上位机 → 读写器 / MES）。
    /// </summary>
    internal sealed class TcpClientLink : IByteLink
    {
        private readonly string _ip;
        private readonly int _port;

        private TcpClient _tcp;
        private NetworkStream _stream;
        private bool _disposed;

        public TcpClientLink(string ip, int port)
        {
            _ip = ip;
            _port = port;
        }

        public bool IsOpen
        {
            get { return _tcp != null && _stream != null && _tcp.Connected; }
        }

        public string RemoteDescription
        {
            get { return (_ip ?? "") + ":" + _port; }
        }

        public bool Open(int timeoutMs, out string error)
        {
            error = null;
            if (IsOpen) return true;

            Close();

            TcpClient tcp = new TcpClient();
            try
            {
                if (!TimeoutConnector.TryConnect(tcp, _ip, _port, timeoutMs, out error))
                {
                    try { tcp.Close(); } catch { }
                    return false;
                }

                // 短间隔 KeepAlive：拔网线 / 对端断电这类静默断连靠它才能在秒级被发现
                TcpKeepAlive.Configure(tcp);

                // 禁 Nagle：读写器是「发一帧命令 → 等一帧应答」的小包往返，
                // 开 Nagle 时小包要等对端延迟 ACK 才发出去，每笔事务能凭空多出几十毫秒
                tcp.NoDelay = true;

                _tcp = tcp;
                _stream = tcp.GetStream();
                return true;
            }
            catch (Exception ex)
            {
                try { tcp.Close(); } catch { }
            error = LocCore.F("连接失败：{0}", ex.Message);
                return false;
            }
        }

        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            NetworkStream stream = _stream;
                if (stream == null) throw new IOException(LocCore.T("链路未打开"));

            try
            {
                stream.ReadTimeout = Math.Max(50, timeoutMs);
                int n = stream.Read(buffer, offset, count);

                // 阻塞模式下读超时是抛 IOException（下面 catch 里转成 0），
                // 能走到这里的 0 只有一种含义：对端正常关闭（FIN）。
                // 必须转成 -1；否则上层把"对端已关闭"当成"这段时间没数据"，
                // 连接假活、永远不重连（设备重启/优雅关闭后的隐蔽故障）。
                return n == 0 ? -1 : n;
            }
            catch (IOException ex)
            {
                if (LinkErrors.IsReadTimeout(ex)) return 0;
                throw;
            }
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            NetworkStream stream = _stream;
                if (stream == null) throw new IOException(LocCore.T("链路未打开"));

            stream.WriteTimeout = 3000;
            stream.Write(buffer, offset, count);
            stream.Flush();
        }

        public void Close()
        {
            try { if (_stream != null) _stream.Close(); } catch { }
            try { if (_tcp != null) _tcp.Close(); } catch { }
            _stream = null;
            _tcp = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
    }

    /// <summary>
    /// 本机监听、等对端主动接入的 TCP 链路（读写器 / MES 工作在客户端模式时用）。
    ///
    /// <para>
    /// 【监听器是常驻的】对端什么时候来连不受我们控制。监听线程一直跑，
    /// 接入后把连接交给 <see cref="Open"/>；已有连接没断又来一个新连接时
    /// （对端重连了），用新连接替换旧连接——旧连接随后读失败，上层会自动换到新连接上。
    /// </para>
    /// </summary>
    internal sealed class TcpServerLink : IByteLink
    {
        private readonly int _port;
        private readonly string _allowedIp;

        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _accepted = new ManualResetEventSlim(false);

        private TcpListener _listener;
        private Thread _acceptThread;
        private TcpClient _tcp;
        private NetworkStream _stream;
        private volatile bool _running;
        private volatile bool _disposed;
        private volatile string _lastAcceptError;
        private long _acceptGeneration;

        /// <summary>有对端接入时触发（后台线程）。上层据此立刻开始读，不必等下一次重连检查。</summary>
        public event Action PeerConnected;

        public TcpServerLink(int port, string allowedIp)
        {
            _port = port;
            _allowedIp = string.IsNullOrWhiteSpace(allowedIp) ? null : allowedIp.Trim();
        }

        public bool IsOpen
        {
            get { return _tcp != null && _stream != null && _tcp.Connected; }
        }

        public string RemoteDescription
        {
            get { return LocCore.F("监听 :{0}{1}", _port, _allowedIp == null ? "" : LocCore.F("（允许 {0}）", _allowedIp)); }
        }

        /// <summary>
        /// 接入代数：每接入一个新连接加一。上层读线程据此判断
        /// "我读的那条连接是否已经被对端的新连接替换"。
        /// </summary>
        public long AcceptGeneration
        {
            get { return Interlocked.Read(ref _acceptGeneration); }
        }

        /// <summary>监听线程最近一次遇到的错误（端口被占用等），<see cref="Open"/> 超时时一并报出。</summary>
        public string LastAcceptError
        {
            get { return _lastAcceptError; }
        }

        public bool Open(int timeoutMs, out string error)
        {
            error = null;
            if (_disposed)
            {
                error = LocCore.T("链路已释放");
                return false;
            }

            if (!EnsureListener(out error)) return false;

            lock (_sync)
            {
                if (IsOpen) return true;
            }

            _accepted.Reset();

            // 再查一次：EnsureListener 与 Reset 之间可能有连接接入
            lock (_sync)
            {
                if (IsOpen) return true;
            }

            if (!_accepted.Wait(Math.Max(100, timeoutMs)))
            {
                error = LocCore.F("等待对端接入超时（监听端口 {0}{1}）", _port,
                            string.IsNullOrEmpty(_lastAcceptError) ? "" : "（" + _lastAcceptError + "）");
                lock (_sync) { if (IsOpen) return true; }
                return false;
            }

            lock (_sync)
            {
                if (IsOpen) return true;
            }

            error = LocCore.T("对端关闭了连接（主动断开）");
            return false;
        }

        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            NetworkStream stream = _stream;
                if (stream == null) throw new IOException(LocCore.T("尚无对端接入"));

            try
            {
                stream.ReadTimeout = Math.Max(50, timeoutMs);
                int n = stream.Read(buffer, offset, count);

                // 与 TcpClientLink.Read 同口径：读超时抛 IOException 转 0，
                // 返回 0 表示对端正常关闭（FIN），转 -1 让上层断开重等接入。
                return n == 0 ? -1 : n;
            }
            catch (IOException ex)
            {
                if (LinkErrors.IsReadTimeout(ex)) return 0;
                throw;
            }
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            NetworkStream stream = _stream;
                if (stream == null) throw new IOException(LocCore.T("尚无对端接入"));

            stream.WriteTimeout = 3000;
            stream.Write(buffer, offset, count);
            stream.Flush();
        }

        public void Close()
        {
            // 只断当前连接，监听器保留——对端会自己重连，监听停了它就进不来了
            lock (_sync)
            {
                try { if (_stream != null) _stream.Close(); } catch { }
                try { if (_tcp != null) _tcp.Close(); } catch { }
                _stream = null;
                _tcp = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;

            Close();

            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;

            try { _accepted.Set(); } catch { }
            try { _accepted.Dispose(); } catch { }

            Thread t = _acceptThread;
            _acceptThread = null;
            if (t != null)
            {
                try { t.Join(500); } catch { }
            }
        }

        /// <summary>启动监听（幂等）。端口被占用等启动失败时返回 false 并给出原因。</summary>
        private bool EnsureListener(out string error)
        {
            error = null;
            if (_listener != null) return true;

            lock (_sync)
            {
                if (_listener != null) return true;

                TcpListener listener = new TcpListener(IPAddress.Any, _port);
                try
                {
                    listener.Start();
                }
                catch (Exception ex)
                {
            error = LocCore.F("连接端口 {0} 失败（可能被占用）：{1}", _port, ex.Message);
                    return false;
                }

                _listener = listener;
                _running = true;
                _lastAcceptError = null;

                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "TcpServerLink.Accept." + _port;
                _acceptThread.Start();
                return true;
            }
        }

        private void AcceptLoop()
        {
            while (_running && !_disposed)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_running || _disposed) break;

                    // 监听器异常（网卡拔掉、端口失效）：记下来，稍后由 Open 重建监听
                        _lastAcceptError = LocCore.F("接收异常：{0}", ex.Message);
                    lock (_sync)
                    {
                        try { if (_listener != null) _listener.Stop(); } catch { }
                        _listener = null;
                    }
                    Thread.Sleep(1000);
                    string ignored;
                    EnsureListener(out ignored);
                    continue;
                }

                if (client == null) continue;

                // 来源限制：配了 IP 就只认这个来源，其余一律拒绝
                if (_allowedIp != null && !IsFromAllowed(client))
                {
                    try { client.Close(); } catch { }
                        _lastAcceptError = LocCore.F("拒绝了非指定来源的接入（只允许 {0}）", _allowedIp);
                    continue;
                }

                TcpClient old;
                lock (_sync)
                {
                    old = _tcp;
                    _tcp = client;
                    try
                    {
                        TcpKeepAlive.Configure(client);
                        client.NoDelay = true;   // 同 TcpClientLink：小包命令/应答往返禁 Nagle
                        _stream = client.GetStream();
                    }
                    catch
                    {
                        _tcp = null;
                        _stream = null;
                    }
                }

                try { if (old != null) old.Close(); } catch { }

                if (_stream != null)
                {
                    Interlocked.Increment(ref _acceptGeneration);
                    _lastAcceptError = null;
                    _accepted.Set();

                    Action handler = PeerConnected;
                    if (handler != null)
                    {
                        try { handler(); } catch { }
                    }
                }
            }
        }

        private bool IsFromAllowed(TcpClient client)
        {
            try
            {
                IPEndPoint remote = client.Client.RemoteEndPoint as IPEndPoint;
                return remote != null && string.Equals(remote.Address.ToString(), _allowedIp, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 串口链路（RS-232 / RS-485 直连，或经串口服务器）。
    /// 8 数据位、1 停止位、无校验——工业设备的通用口径。
    /// </summary>
    internal sealed class SerialLink : IByteLink
    {
        private readonly string _portName;
        private readonly int _baudRate;

        private System.IO.Ports.SerialPort _port;
        private bool _disposed;

        public SerialLink(string portName, int baudRate)
        {
            _portName = portName;
            _baudRate = Math.Max(300, baudRate);
        }

        public bool IsOpen
        {
            get { return _port != null && _port.IsOpen; }
        }

        public string RemoteDescription
        {
            get { return _portName + " @" + _baudRate; }
        }

        public bool Open(int timeoutMs, out string error)
        {
            error = null;
            if (IsOpen) return true;

            Close();

            try
            {
                System.IO.Ports.SerialPort port = new System.IO.Ports.SerialPort(
                    _portName, _baudRate, System.IO.Ports.Parity.None, 8, System.IO.Ports.StopBits.One);

                // 不做握手：很多 USB 转串口线没接 RTS/CTS，开了握手会一个字节都发不出去
                port.Handshake = System.IO.Ports.Handshake.None;
                port.DtrEnable = false;
                port.RtsEnable = false;
                port.ReadTimeout = Math.Max(50, timeoutMs);
                port.WriteTimeout = 3000;
                port.ReadBufferSize = 65536;
                port.Open();

                // 打开后清掉线路上的残留数据（设备上电可能吐了半帧）
                try { port.DiscardInBuffer(); } catch { }

                _port = port;
                return true;
            }
            catch (Exception ex)
            {
            error = LocCore.F("打开串口 {0} 失败（不存在或占用）：{1}", _portName, ex.Message);
                return false;
            }
        }

        public int Read(byte[] buffer, int offset, int count, int timeoutMs)
        {
            System.IO.Ports.SerialPort port = _port;
                if (port == null || !port.IsOpen) throw new IOException(LocCore.T("串口未打开"));

            try
            {
                port.ReadTimeout = Math.Max(50, timeoutMs);
                return port.Read(buffer, offset, count);
            }
            catch (TimeoutException)
            {
                return 0;
            }
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            System.IO.Ports.SerialPort port = _port;
                if (port == null || !port.IsOpen) throw new IOException(LocCore.T("串口未打开"));

            port.Write(buffer, offset, count);
        }

        public void Close()
        {
            try { if (_port != null && _port.IsOpen) _port.Close(); } catch { }
            try { if (_port != null) _port.Dispose(); } catch { }
            _port = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
    }
}
