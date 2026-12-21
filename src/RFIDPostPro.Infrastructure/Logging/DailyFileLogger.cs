using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RFIDPostPro.Infrastructure.Logging
{
    /// <summary>
    /// 日志级别。
    /// </summary>
    public enum LogLevel
    {
        Debug = 0,
        Info = 1,
        Warn = 2,
        Error = 3
    }

    /// <summary>一条日志记录（界面日志页按这些字段筛选/着色）。</summary>
    public class LogEntry
    {
        public DateTime Time { get; set; }
        public LogLevel Level { get; set; }
        public string Message { get; set; }

        /// <summary>格式化后的行文本（<c>10:32:41 [INFO ] 内容</c>）。</summary>
        public string DisplayText
        {
            get
            {
                return Time.ToString("HH:mm:ss") + " [" + LevelText + "] " + Message;
            }
        }

        /// <summary>级别显示文本（固定 5 字符宽，等宽字体下对齐）。</summary>
        public string LevelText
        {
            get
            {
                switch (Level)
                {
                    case LogLevel.Debug: return "DEBUG";
                    case LogLevel.Info: return "INFO ";
                    case LogLevel.Warn: return "WARN ";
                    case LogLevel.Error: return "ERROR";
                    default: return "INFO ";
                }
            }
        }

        /// <summary>完整时间戳前缀（写文件用，含日期）。</summary>
        public string FileLine
        {
            get
            {
                return Time.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + LevelText.Trim() + "] " + Message;
            }
        }
    }

    /// <summary>
    /// 按天分文件的日志器（Docs/02 FR-07）。
    ///
    /// <para>
    /// 【与旧版的差异】<br/>
    /// 旧版日志是 GBK 编码，跨工具打开经常乱码（Docs/02 FR-07.2 明确要求改 UTF-8）。
    /// 本类一律 <b>UTF-8 无 BOM</b>（与 Kaleidoscope 库的 LogHelper 口径一致，
    /// 便于第三方工具直接解析）。
    /// </para>
    ///
    /// <para>
    /// 【两个文件】<br/>
    /// <c>{yyyy-MM-dd}RunLog.txt</c> —— Info/Debug/Warn<br/>
    /// <c>{yyyy-MM-dd}ErrorLog.txt</c> —— Error 额外再写一份<br/>
    /// 为什么要双写：现场排障时工程师只想看错误，一个文件里翻几百行 INFO 很痛苦；
    /// 但错误又不能脱离上下文，所以 RunLog 里也保留。
    /// </para>
    ///
    /// <para>
    /// 【线程模型】<br/>
    /// 所有写入走 <c>lock</c> + 常驻 <c>StreamWriter</c>（AutoFlush），
    /// 多个后台线程（读码/上报/重连）同时写不会打架。
    /// 用常驻流而不是每次 Open/Close，是因为高频场景下那会成为明显 IO 开销
    /// （这是 Kaleidoscope LogHelper 已经踩过的坑，直接沿用结论）。
    /// </para>
    ///
    /// <para>
    /// 【清理策略】<br/>
    /// 启动时按 <c>retainDays</c> 删过期文件（Docs/02 FR-07.3）。
    /// 只删本类命名的文件（含 RunLog/ErrorLog 字样），
    /// <b>绝不删目录里的其他文件</b>——用户可能把日志目录指到别处。
    /// </para>
    /// </summary>
    public class DailyFileLogger : IDisposable
    {
        private readonly object _lock = new object();
        private readonly string _dir;
        private readonly int _retainDays;
        private readonly LogLevel _minLevel;

        private StreamWriter _runWriter;
        private StreamWriter _errWriter;
        private string _writerDate;

        /// <summary>
        /// 每条日志产生时触发（界面日志页订阅它做实时追加）。
        /// <b>在写文件的同一个后台线程触发</b>，订阅方自己封送到 UI 线程。
        /// </summary>
        public event EventHandler<LogEntry> EntryWritten;

        /// <summary>日志目录绝对路径（界面"打开目录"按钮用）。</summary>
        public string Directory { get { return _dir; } }

        public DailyFileLogger(string directory, int retainDays, LogLevel minLevel)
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
            _minLevel = minLevel;
        }

        /// <summary>按配置文本解析级别（无法识别时回退 Info）。</summary>
        public static LogLevel ParseLevel(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return LogLevel.Info;
            switch (text.Trim().ToLowerInvariant())
            {
                case "debug": return LogLevel.Debug;
                case "info": return LogLevel.Info;
                case "warn":
                case "warning": return LogLevel.Warn;
                case "error": return LogLevel.Error;
                default: return LogLevel.Info;
            }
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

        public void Debug(string message) { Write(LogLevel.Debug, message); }
        public void Info(string message) { Write(LogLevel.Info, message); }
        public void Warn(string message) { Write(LogLevel.Warn, message); }
        public void Error(string message) { Write(LogLevel.Error, message); }

        public void Error(string message, Exception ex)
        {
            Write(LogLevel.Error, message + (ex == null ? "" : "\r\n" + ex));
        }

        /// <summary>
        /// 写一条日志。
        /// </summary>
        public void Write(LogLevel level, string message)
        {
            if (level < _minLevel) return;

            LogEntry entry = new LogEntry();
            entry.Time = DateTime.Now;
            entry.Level = level;
            entry.Message = message ?? string.Empty;

            try
            {
                lock (_lock)
                {
                    EnsureWritersNoLock(entry.Time);

                    if (_runWriter != null)
                        _runWriter.WriteLine(entry.FileLine);

                    if (level == LogLevel.Error && _errWriter != null)
                        _errWriter.WriteLine(entry.FileLine);
                }
            }
            catch
            {
                // 日志失败绝不影响业务（口径同 Kaleidoscope LogHelper）
            }

            EventHandler<LogEntry> handler = EntryWritten;
            if (handler != null)
            {
                try { handler(this, entry); }
                catch { }
            }
        }

        /// <summary>确保写入流已打开且是当天的（跨天滚动）。调用方必须持锁。</summary>
        private void EnsureWritersNoLock(DateTime now)
        {
            string date = now.ToString("yyyy-MM-dd");
            if (_runWriter != null && _writerDate == date) return;

            CloseWritersNoLock();

            System.IO.Directory.CreateDirectory(_dir);
            UTF8Encoding utf8 = new UTF8Encoding(false);   // 无 BOM

            _runWriter = new StreamWriter(Path.Combine(_dir, date + "RunLog.txt"), true, utf8);
            _runWriter.AutoFlush = true;                   // 断电前尽量已落盘

            _errWriter = new StreamWriter(Path.Combine(_dir, date + "ErrorLog.txt"), true, utf8);
            _errWriter.AutoFlush = true;

            _writerDate = date;
        }

        private void CloseWritersNoLock()
        {
            try { if (_runWriter != null) { _runWriter.Flush(); _runWriter.Dispose(); } } catch { }
            try { if (_errWriter != null) { _errWriter.Flush(); _errWriter.Dispose(); } } catch { }

            _runWriter = null;
            _errWriter = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                CloseWritersNoLock();
            }
        }
    }
}
