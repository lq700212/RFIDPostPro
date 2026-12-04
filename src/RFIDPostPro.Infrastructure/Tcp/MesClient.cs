using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Kaleidoscope.Utils;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Infrastructure.Tcp
{
    /// <summary>
    /// MES 服务器 TCP 客户端（单例）。
    ///
    /// <para>
    /// 【旧版最大痛点在这里】<br/>
    /// 实测 9,828 次「与服务器重连失败」、1,524 次「17字节消息接收错误，
    /// 对等端口关闭了连接」（Docs/01 §3.5、§5 缺陷 #1/#2）。
    /// 前者是没有退避的重连风暴，后者是定长读。本类两条都治：
    /// </para>
    ///
    /// <para>
    /// 【治重连风暴】<br/>
    /// 本类<b>不做自动重连</b>——由上层 ConnectionMonitor 按 5→10→20→30 秒
    /// 指数退避调度（Docs/04 §4.1）。本类只负责"连上/发一行/收若干行/报断线"。
    /// 为什么不让客户端自己重连：客户端自己重连会与上层调度叠加，
    /// 变成"两套重连策略互相打架"，现场表现为连接时好时坏、日志刷屏。
    /// </para>
    ///
    /// <para>
    /// 【治定长读】<br/>
    /// 后台读线程把字节塞进 <c>List&lt;byte&gt;</c> 缓冲，
    /// 由 <see cref="MesMessageCodec.ExtractLines"/> 按 CRLF 切行——
    /// 14/17/19 字节、连发多行、只发 LF 全部兼容。
    /// </para>
    ///
    /// <para>
    /// 【读线程为何常驻】<br/>
    /// 服务器随时可能回包（异步判定），不读就会堆积在 socket 缓冲里，
    /// 时间长了触发对端发送阻塞。所以连上就起读线程，断开即退。
    /// </para>
    /// </summary>
    public sealed class MesClient : IMesClient
    {
        private readonly MesSettings _cfg;
        private readonly object _sync = new object();

        private TcpClient _tcp;
        private NetworkStream _stream;
        private Thread _readerThread;
        private volatile bool _running;
        private volatile bool _disposed;
        private volatile bool _connected;
        private volatile string _lastError;

        /// <summary>读缓冲（仅读线程访问）。</summary>
        private readonly List<byte> _rxBuffer = new List<byte>(4096);
        private readonly byte[] _readChunk = new byte[4096];

        /// <summary>发送锁（与读线程分离，允许边读边写）。</summary>
        private readonly object _sendLock = new object();

        public event EventHandler<bool> ConnectionChanged;
        public event EventHandler<MesReplyEventArgs> ReplyReceived;

        public MesClient(MesSettings cfg)
        {
            if (cfg == null) throw new ArgumentNullException(nameof(cfg));
            _cfg = cfg;
        }

        public bool IsConnected { get { return _connected; } }

        /// <summary>
        /// 最近一次错误文本。
        /// <para>
        /// 与 <c>ReaderClient.LastError</c> 同理：这里无锁读，写全部在持锁路径内。
        /// 断线重连时 <see cref="EnsureConnected"/> 会持锁做最长 ConnectTimeoutMs 的连接尝试，
        /// 界面若跟着抢锁会被同步卡住；这个属性只用于展示，读上一拍的值无影响。
        /// </para>
        /// </summary>
        public string LastError
        {
            get { return _lastError; }
        }

        /// <summary>当前行结束符（诊断页展示）。</summary>
        public string LineEnding
        {
            get { return string.IsNullOrEmpty(_cfg.LineEnding) ? MesMessageCodec.DefaultLineEnding : _cfg.LineEnding; }
        }

        public bool EnsureConnected()
        {
            lock (_sync)
            {
                if (_disposed) return false;
                if (_connected && _tcp != null && _stream != null) return true;

                CleanupNoLock();

                TcpClient tcp = new TcpClient();
                tcp.ReceiveTimeout = 500;
                tcp.SendTimeout = Math.Max(500, _cfg.SendTimeoutMs);

                string err;
                if (!TimeoutConnector.TryConnect(tcp, _cfg.Ip, _cfg.Port, _cfg.ConnectTimeoutMs, out err))
                {
                    try { tcp.Close(); } catch { }
                    _lastError = err;
                    SetConnected(false);
                    return false;
                }

                _tcp = tcp;
                _stream = tcp.GetStream();

                // 服务器侧静默断连（网线/交换机）同样要能秒级发现
                TcpKeepAlive.Configure(tcp);

                lock (_rxBuffer) { _rxBuffer.Clear(); }

                _lastError = null;
                SetConnected(true);
                StartReaderThreadNoLock();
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
                    byte[] data = Encoding.ASCII.GetBytes(line);
                    NetworkStream stream = _stream;
                    if (stream == null) return false;

                    stream.Write(data, 0, data.Length);
                    stream.Flush();
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = "发送失败：" + ex.Message;
                    MarkDisconnected();
                    return false;
                }
            }
        }

        public void Disconnect()
        {
            lock (_sync)
            {
                CleanupNoLock();
                SetConnected(false);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _running = false;

            lock (_sync)
            {
                CleanupNoLock();
                SetConnected(false);
            }

            // 限时 Join 读线程（阻塞在 Read 上的线程被 socket Close 唤醒）
            Thread t = _readerThread;
            _readerThread = null;
            try { if (t != null) t.Join(500); } catch { }
        }

        // ---------- 内部 ----------

        private void StartReaderThreadNoLock()
        {
            _running = true;
            if (_readerThread != null && _readerThread.IsAlive) return;

            _readerThread = new Thread(ReadLoop);
            _readerThread.IsBackground = true;   // 后台线程：进程退出不被它拖住
            _readerThread.Name = "MesClient.Reader";
            _readerThread.Start();
        }

        private void ReadLoop()
        {
            while (_running)
            {
                try
                {
                    NetworkStream stream = _stream;
                    if (stream == null) break;

                    int n = stream.Read(_readChunk, 0, _readChunk.Length);
                    if (n <= 0)
                    {
                        // 对端正常关闭（服务器重启）
                        _lastError = "对端关闭连接";
                        break;
                    }

                    List<string> lines;
                    lock (_rxBuffer)
                    {
                        for (int i = 0; i < n; i++)
                            _rxBuffer.Add(_readChunk[i]);

                        lines = MesMessageCodec.ExtractLines(_rxBuffer);
                    }

                    for (int i = 0; i < lines.Count; i++)
                        RaiseReply(lines[i]);
                }
                catch (System.IO.IOException)
                {
                    // ReadTimeout：正常情况（服务器没回包），继续下一轮
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _lastError = "接收失败：" + ex.Message;
                    break;
                }
            }

            // 读线程退出 = 连接不可用
            if (!_disposed)
                MarkDisconnected();
        }

        private void RaiseReply(string line)
        {
            MesReply reply = MesMessageCodec.ParseReply(line);

            EventHandler<MesReplyEventArgs> handler = ReplyReceived;
            if (handler == null) return;

            try { handler(this, new MesReplyEventArgs(reply, line)); }
            catch { /* 订阅方异常不影响读线程 */ }
        }

        private void MarkDisconnected()
        {
            lock (_sync)
            {
                CleanupNoLock();
                SetConnected(false);
            }
        }

        private void CleanupNoLock()
        {
            _running = false;

            try { if (_stream != null) _stream.Close(); } catch { }
            try { if (_tcp != null) _tcp.Close(); } catch { }

            _stream = null;
            _tcp = null;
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
}
