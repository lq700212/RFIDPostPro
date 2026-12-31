using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace RFIDPostPro.Infrastructure.Logging
{
    /// <summary>一条日志记录（界面日志页按这些字段展示）。</summary>
    public class LogEntry
    {
        public DateTime Time { get; set; }
        public string Message { get; set; }

        /// <summary>格式化后的行文本（<c>10:32:41 内容</c>）。</summary>
        public string DisplayText
        {
            get
            {
                return Time.ToString("HH:mm:ss") + " " + Message;
            }
        }

        /// <summary>完整时间戳前缀（写文件用，含日期）。</summary>
        public string FileLine
        {
            get
            {
                return Time.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + Message;
            }
        }
    }

    /// <summary>
    /// 按天分文件的日志器（Docs/02 FR-07）。
    ///
    /// <para>
    /// 【不分等级】所有日志一视同仁，统一写入 <c>{yyyy-MM-dd}RunLog.txt</c>，
    /// 行首只有日期时间、不再带 <c>[INFO]</c>/<c>[WARN]</c> 之类等级标记。
    /// </para>
    ///
    /// <para>
    /// 【与旧版的差异】<br/>
    /// 旧版日志是 GBK 编码，跨工具打开经常乱码（Docs/02 FR-07.2 明确要求改 UTF-8）。
    /// 本类一律 <b>UTF-8 无 BOM</b>（与 Kaleidoscope 库的 LogHelper 口径一致，
    /// 便于第三方工具直接解析）。
    /// </para>
    ///
    /// <para>
    /// 【线程模型】<br/>
    /// 调用线程只做「构造 LogEntry → 入队 → 触发 EntryWritten（界面实时日志）」，
    /// 落盘交给常驻后台写线程按入队顺序逐行写（<c>AutoFlush</c> 只在后台线程等磁盘）。
    /// 旧版在调用线程同步 <c>WriteLine</c> + AutoFlush：而「读到标签」写日志发生在
    /// <c>TransactMulti</c> 的 <c>lock(_io)</c> 里、又排在推界面之前，磁盘慢或杀软扫描
    /// 会直接加到「感应 → 显示」延时上，也拖慢同一台设备的后续收发。
    /// 入队是 O(1) 内存操作，不碰磁盘；<see cref="Dispose"/> 会排干队列再关流，
    /// 正常退出不丢日志。
    /// </para>
    ///
    /// <para>
    /// 【清理策略】<br/>
    /// 启动时按 <c>retainDays</c> 删过期文件（Docs/02 FR-07.3）。
    /// 只删本类命名的文件（含 RunLog/ErrorLog 字样，后者是历史版本产出的旧文件），
    /// <b>绝不删目录里的其他文件</b>——用户可能把日志目录指到别处。
    /// </para>
    /// </summary>
    public class DailyFileLogger : IDisposable
    {
        private readonly object _lock = new object();
        private readonly string _dir;
        private readonly int _retainDays;

        /// <summary>待落盘队列（无界；写线程单消费者按序写入）。</summary>
        private readonly BlockingCollection<LogEntry> _queue = new BlockingCollection<LogEntry>();
        private readonly Thread _writerThread;

        private StreamWriter _runWriter;
        private string _writerDate;
        private volatile bool _disposed;

        /// <summary>
        /// 每条日志产生时触发（界面日志页订阅它做实时追加）。
        /// <b>在调用写入的线程触发</b>（入队后立即触发，不等落盘），订阅方自己封送到 UI 线程。
        /// </summary>
        public event EventHandler<LogEntry> EntryWritten;

        /// <summary>日志目录绝对路径（界面"打开目录"按钮用）。</summary>
        public string Directory { get { return _dir; } }

        public DailyFileLogger(string directory, int retainDays)
        {
            _dir = string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "logs")
                : (Path.IsPathRooted(directory)
                    ? directory
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, directory));

            // 规范化：配置里可能写 data/logs（正斜杠）或带尾部分隔符。
            // 原样保留会让界面显示混斜杠，也会让 explorer.exe 打不开该目录
            // （v0.0.57 修："打开目录"点开的是"文档"）。GetFullPath 只处理
            // 已经拼成绝对路径的值，不依赖当前工作目录。
            _dir = Path.GetFullPath(_dir);

            _retainDays = Math.Max(1, retainDays);

            _writerThread = new Thread(WriteLoop);
            _writerThread.IsBackground = true;
            _writerThread.Name = "DailyFileLogger.Write";
            _writerThread.Start();
        }

        /// <summary>启动时清理过期日志（只动本类命名的文件）。</summary>
        public void CleanupOldFiles()
        {
            try
            {
                if (!System.IO.Directory.Exists(_dir)) return;

                DateTime threshold = DateTime.Now.Date.AddDays(-_retainDays);
                string[] files = System.IO.Directory.GetFiles(_dir, "*.txt");
                for (int i = 0; i < files.Length; i++)
                {
                    string name = Path.GetFileName(files[i]);
                    if (name.IndexOf("RunLog", StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf("ErrorLog", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;   // 不是本类产出的文件，不碰

                    try
                    {
                        if (File.GetLastWriteTime(files[i]) < threshold)
                            File.Delete(files[i]);
                    }
                    catch { /* 单文件被占用时跳过，不影响其他 */ }
                }
            }
            catch { /* 清理失败不影响主流程 */ }
        }

        /// <summary>写一条日志。</summary>
        public void Write(string message)
        {
            WriteCore(message);
        }

        /// <summary>写一条带异常详情的日志（异常堆栈附在消息后面）。</summary>
        public void Write(string message, Exception ex)
        {
            WriteCore(message + (ex == null ? "" : "\r\n" + ex));
        }

        private void WriteCore(string message)
        {
            LogEntry entry = new LogEntry();
            entry.Time = DateTime.Now;
            entry.Message = message ?? string.Empty;

            if (!_disposed)
            {
                try { _queue.Add(entry); }
                catch { /* 队列已关闭（正在退出）：丢这一行，不能影响业务 */ }
            }

            EventHandler<LogEntry> handler = EntryWritten;
            if (handler != null)
            {
                try { handler(this, entry); }
                catch { }
            }
        }

        /// <summary>后台写线程：按入队顺序逐行落盘（跨天自动换文件）。</summary>
        private void WriteLoop()
        {
            try
            {
                foreach (LogEntry entry in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        lock (_lock)
                        {
                            EnsureWriterNoLock(entry.Time);
                            if (_runWriter != null)
                                _runWriter.WriteLine(entry.FileLine);
                        }
                    }
                    catch { /* 单行写失败不影响后续 */ }
                }
            }
            catch { /* 线程绝不能因异常死掉 */ }
        }

        /// <summary>确保写入流已打开且是当天的（跨天滚动）。调用方必须持锁。</summary>
        private void EnsureWriterNoLock(DateTime now)
        {
            string date = now.ToString("yyyy-MM-dd");
            if (_runWriter != null && _writerDate == date) return;

            CloseWriterNoLock();

            System.IO.Directory.CreateDirectory(_dir);
            UTF8Encoding utf8 = new UTF8Encoding(false);   // 无 BOM

            _runWriter = new StreamWriter(Path.Combine(_dir, date + "RunLog.txt"), true, utf8);
            _runWriter.AutoFlush = true;                   // 断电前尽量已落盘

            _writerDate = date;
        }

        private void CloseWriterNoLock()
        {
            try { if (_runWriter != null) { _runWriter.Flush(); _runWriter.Dispose(); } } catch { }

            _runWriter = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 先让写线程把已入队的行写完（最多等 5 秒，避免磁盘异常卡死退出）
            try { _queue.CompleteAdding(); } catch { }
            try { if (_writerThread.IsAlive) _writerThread.Join(5000); } catch { }

            lock (_lock)
            {
                CloseWriterNoLock();
            }
        }
    }
}
