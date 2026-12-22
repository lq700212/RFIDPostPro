using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MesSimulator
{
    /// <summary>
    /// MES 模拟器：监听 TCP 端口，按现场口径接收报文并回 REC / ERR。
    ///
    /// <para>
    /// 【报文口径（2026-12-21 旧线抓包实测）】<br/>
    /// ① 客户端业务帧默认不带换行：<c>@X{载体号}&amp;{工位号}:OK</c>（例 <c>@X0028&amp;4106_1:OK</c>），
    ///    也兼容带 <c>\r\n</c> / <c>\n</c> 的发送；<br/>
    /// ② 客户端约每秒发一条 5 字节裸 <c>ALIVE</c> 保活（不带换行），只计不回复（TCP ACK）；<br/>
    /// ③ 服务端应答默认不带换行，短于 19 字节时用空格补齐到 19 字节
    ///    （如 <c>ERR@X1871&amp;0013:OK␠␠</c>）；加 <c>--crlf</c> 改为带 <c>\r\n</c> 的按行回包；<br/>
    /// ④ 可选 <c>--welcome</c> / <c>--welcome-glue</c> 复现 <c>Connect Success!</c> 欢迎语
    ///    （后者与首条应答粘连），用于验证客户端兼容。
    /// </para>
    ///
    /// <para>
    /// 【为什么要它】MES 不在现场、或服务器还没开放端口时，
    /// 上位机的"上报 → 等应答 → 判定 → 重发"整条链路没法验证。
    /// 用它可以先证明上位机侧是对的，再拿真实 MES 联调。
    /// </para>
    /// </summary>
    internal static class Program
    {
        private const int LegacyReplyWidth = 19;
        private const string WelcomeBanner = "Connect Success!";

        private static int _port = 6001;
        private static int _failEvery;          // 每 N 条回一次 ERR（0 = 不回 ERR）
        private static bool _noReply;           // 只收不回
        private static bool _upperRec = true;   // 回 REC（false 时回 OK）
        private static string _bind = "0.0.0.0";
        private static bool _crlf;              // 应答带 \r\n（默认无换行 + 19 字节空格填充）
        private static bool _welcome;           // 建连即发 Connect Success!
        private static bool _welcomeGlue;       // 每连接首条应答前粘 Connect Success!

        private static int _received;
        private static int _replied;
        private static int _aliveCount;

        private static int Main(string[] args)
        {
            if (!ParseArgs(args)) return 2;

            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("MES 模拟器");
            Console.WriteLine("  监听 " + _bind + ":" + _port
                + (_noReply ? "（只收不回）" : (_failEvery > 0 ? "（每 " + _failEvery + " 条回一次 ERR）" : "（全部回 REC）")));
            Console.WriteLine("  应答格式：" + (_crlf
                ? "REC@X{载体}&{工位}:OK\\r\\n（带换行，不补空格）"
                : "REC@X{载体}&{工位}:OK（无换行，短于 19 字节补空格）"));
            Console.WriteLine("  保活：收到 ALIVE 只计数不回复"
                + (_welcome ? "；建连即发 Connect Success!" : "")
                + (_welcomeGlue ? "；首条应答前粘 Connect Success!" : ""));
            Console.WriteLine("  Ctrl+C 退出");
            Console.WriteLine();

            TcpListener listener = new TcpListener(IPAddress.Parse(_bind), _port);

            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine("监听失败：" + ex.Message);
                Console.WriteLine("端口被占用时换一个：MesSimulator --port 6002（上位机 MES 端口也要同步改）");
                return 1;
            }

            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                try { listener.Stop(); } catch { }
            };

            while (true)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    break;      // 监听被停掉（Ctrl+C）
                }

                Thread worker = new Thread(() => Serve(client));
                worker.IsBackground = true;
                worker.Name = "MesSimulator.Client";
                worker.Start();
            }

            Console.WriteLine();
            Console.WriteLine("已退出。共收到 " + _received + " 条，回复 " + _replied
                + " 条，保活 " + _aliveCount + " 次。");
            return 0;
        }

        private static void Serve(TcpClient client)
        {
            string peer = "?";
            try
            {
                peer = client.Client.RemoteEndPoint == null ? "?" : client.Client.RemoteEndPoint.ToString();
                Console.WriteLine("[" + Now() + "] 客户端接入 " + peer);

                client.NoDelay = true;
                client.ReceiveTimeout = 0;

                using (NetworkStream stream = client.GetStream())
                {
                    bool firstReply = true;

                    if (_welcome)
                    {
                        byte[] banner = Encoding.ASCII.GetBytes(WelcomeBanner);
                        stream.Write(banner, 0, banner.Length);
                        stream.Flush();
                        Console.WriteLine("[" + Now() + "] → " + WelcomeBanner + "（欢迎语，无换行）");
                    }

                    // 自行按字节分帧：支持无换行业务帧（@X…:OK）、带换行业务帧与裸 ALIVE 混流。
                    List<byte> buffer = new List<byte>(4096);
                    byte[] chunk = new byte[4096];

                    while (true)
                    {
                        int n = stream.Read(chunk, 0, chunk.Length);
                        if (n <= 0) break;
                        for (int i = 0; i < n; i++) buffer.Add(chunk[i]);

                        while (true)
                        {
                            // 去掉前导空白（换行、空格）
                            int lead = 0;
                            while (lead < buffer.Count && IsAsciiSpace(buffer[lead])) lead++;
                            if (lead > 0) buffer.RemoveRange(0, lead);
                            if (buffer.Count == 0) break;

                            // 保活：5 字节裸 ALIVE（无换行），按旧线只回 TCP ACK
                            if (StartsWithAscii(buffer, "ALIVE"))
                            {
                                buffer.RemoveRange(0, 5);
                                Interlocked.Increment(ref _aliveCount);
                                Console.WriteLine("[" + Now() + "] ♥ ALIVE（保活，不回复）");
                                continue;
                            }

                            string frame = null;
                            int eol = FindEol(buffer);
                            if (eol >= 0)
                            {
                                frame = Encoding.ASCII.GetString(buffer.GetRange(0, eol).ToArray()).Trim();
                                int skip = (buffer[eol] == (byte)'\r'
                                            && eol + 1 < buffer.Count
                                            && buffer[eol + 1] == (byte)'\n') ? 2 : 1;
                                buffer.RemoveRange(0, eol + skip);
                            }
                            else
                            {
                                // 无换行：业务帧以 :OK 结尾
                                int at = IndexOfByte(buffer, (byte)'@', 0);
                                if (at < 0) break;
                                int end = FindOkTailEnd(buffer, at);
                                if (end < 0) break;

                                if (at > 0) buffer.RemoveRange(0, at);
                                frame = Encoding.ASCII.GetString(buffer.GetRange(0, end - at).ToArray());
                                buffer.RemoveRange(0, end - at);
                            }

                            if (frame.Length == 0) continue;

                            Interlocked.Increment(ref _received);
                            Console.WriteLine("[" + Now() + "] ← " + frame);

                            if (_noReply) continue;

                            bool fail = _failEvery > 0 && _received % _failEvery == 0;
                            string reply = BuildReply(frame, fail);

                            bool glued = false;
                            if (_welcomeGlue && firstReply)
                            {
                                reply = WelcomeBanner + reply;
                                glued = true;
                            }
                            firstReply = false;

                            byte[] outBytes = EncodeReply(reply, glued);
                            stream.Write(outBytes, 0, outBytes.Length);
                            stream.Flush();

                            Interlocked.Increment(ref _replied);
                            Console.WriteLine("[" + Now() + "] → " + reply
                                + (_crlf ? "\\r\\n" : "")
                                + (!_crlf && !glued && reply.Length < LegacyReplyWidth ? "（补空格到 19 字节）" : ""));
                        }
                    }
                }

                Console.WriteLine("[" + Now() + "] 客户端断开 " + peer);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[" + Now() + "] 连接异常（" + peer + "）：" + ex.Message);
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        /// <summary>
        /// 应答字节：<c>--crlf</c> 带换行；默认无换行，短于 19 字节补空格（旧线服务端口径）。
        /// 欢迎语粘连时长度超过 19 字节，不补齐。
        /// </summary>
        private static byte[] EncodeReply(string reply, bool glued)
        {
            string text = reply;
            if (_crlf)
            {
                text += "\r\n";
            }
            else if (!glued && text.Length < LegacyReplyWidth)
            {
                text = text.PadRight(LegacyReplyWidth, ' ');
            }
            return Encoding.ASCII.GetBytes(text);
        }

        /// <summary>
        /// 按收到的一帧拼应答：认得出 <c>@X载体&amp;工位</c> 就带上它们回显，
        /// 认不出就回一个裸的成功关键字（用来验证"有应答即成功"的配置）。
        /// </summary>
        private static string BuildReply(string line, bool fail)
        {
            string keyword = fail ? "ERR" : (_upperRec ? "REC" : "OK");

            string carrier, station;
            if (!TryParseLine(line, out carrier, out station))
                return keyword;

            return keyword + "@X" + carrier + "&" + station + ":OK";
        }

        /// <summary>
        /// 从 <c>@X1351&amp;4106_1:OK</c>（或出工位 <c>@X1351&amp;4101_1:OK</c>）里拆出载体号与工位号。
        /// 工位号原样保留（<c>_1</c> 是出站工位号后缀，不是重发后缀）。
        /// 也容忍报文前后有其它内容（按第一个 '@' 起算）。
        /// </summary>
        private static bool TryParseLine(string line, out string carrier, out string station)
        {
            carrier = null;
            station = null;

            int at = line.IndexOf('@');
            if (at < 0) return false;

            int start = at + 1;
            if (start < line.Length && (line[start] == 'X' || line[start] == 'x')) start++;

            int amp = line.IndexOf('&', start);
            if (amp <= start) return false;

            carrier = line.Substring(start, amp - start).Trim();

            int end = amp + 1;
            while (end < line.Length && line[end] != ':' && line[end] != ',' && line[end] != ' ') end++;
            string stationPart = line.Substring(amp + 1, end - amp - 1).Trim();

            if (carrier.Length == 0 || stationPart.Length == 0) return false;

            station = stationPart;
            return true;
        }

        private static bool IsAsciiSpace(byte b)
        {
            return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';
        }

        private static bool StartsWithAscii(List<byte> buffer, string text)
        {
            if (buffer.Count < text.Length) return false;
            for (int i = 0; i < text.Length; i++)
            {
                byte b = buffer[i];
                if (b >= (byte)'a' && b <= (byte)'z') b = (byte)(b - 32);
                byte want = (byte)text[i];
                if (want >= (byte)'a' && want <= (byte)'z') want = (byte)(want - 32);
                if (b != want) return false;
            }
            return true;
        }

        private static int FindEol(List<byte> buffer)
        {
            for (int i = 0; i < buffer.Count; i++)
            {
                if (buffer[i] == (byte)'\r' || buffer[i] == (byte)'\n') return i;
            }
            return -1;
        }

        private static int IndexOfByte(List<byte> buffer, byte value, int from)
        {
            for (int i = Math.Max(0, from); i < buffer.Count; i++)
            {
                if (buffer[i] == value) return i;
            }
            return -1;
        }

        /// <summary>找 <c>:OK</c> 的尾后位置（不区分大小写）；找不到返回 -1。</summary>
        private static int FindOkTailEnd(List<byte> buffer, int from)
        {
            for (int i = Math.Max(0, from) + 1; i + 2 < buffer.Count; i++)
            {
                if (buffer[i] != (byte)':') continue;
                byte k = buffer[i + 1];
                if (k >= (byte)'a' && k <= (byte)'z') k = (byte)(k - 32);
                byte o = buffer[i + 2];
                if (o >= (byte)'a' && o <= (byte)'z') o = (byte)(o - 32);
                if (k == (byte)'O' && o == (byte)'K') return i + 3;
            }
            return -1;
        }

        private static string Now()
        {
            return DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        private static bool ParseArgs(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                switch (a.ToLowerInvariant())
                {
                    case "--port":
                    case "-p":
                        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out _port) || _port < 1 || _port > 65535)
                        {
                            Console.WriteLine("--port 需要 1~65535 的数字");
                            return false;
                        }
                        i++;
                        break;

                    case "--bind":
                        if (i + 1 >= args.Length) { Console.WriteLine("--bind 需要一个 IP"); return false; }
                        _bind = args[++i];
                        break;

                    case "--fail-every":
                        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out _failEvery) || _failEvery < 0)
                        {
                            Console.WriteLine("--fail-every 需要 0 或正整数（0 = 不回 ERR）");
                            return false;
                        }
                        i++;
                        break;

                    case "--no-reply":
                        _noReply = true;
                        break;

                    case "--ok":
                        _upperRec = false;
                        break;

                    case "--crlf":
                        _crlf = true;
                        break;

                    case "--welcome":
                        _welcome = true;
                        break;

                    case "--welcome-glue":
                        _welcomeGlue = true;
                        break;

                    case "--help":
                    case "-h":
                    case "/?":
                        PrintHelp();
                        Environment.Exit(0);
                        return false;

                    default:
                        Console.WriteLine("未知参数：" + a);
                        PrintHelp();
                        return false;
                }
            }

            return true;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("用法：MesSimulator [选项]");
            Console.WriteLine("  --port, -p N       监听端口（默认 6001）");
            Console.WriteLine("  --bind IP          绑定地址（默认 0.0.0.0；只想本机访问用 127.0.0.1）");
            Console.WriteLine("  --fail-every N     每 N 条报文回一次 ERR（默认 0 = 全回 REC）");
            Console.WriteLine("  --no-reply         只接收、不回复（验证超时与重发）");
            Console.WriteLine("  --ok               成功时回 OK 而不是 REC");
            Console.WriteLine("  --crlf             应答复尾加 \\r\\n（默认无换行，短于 19 字节补空格）");
            Console.WriteLine("  --welcome          建连立即发 Connect Success!（16 字节，无换行）");
            Console.WriteLine("  --welcome-glue     每连接首条应答前粘 Connect Success!（复现现场粘连）");
            Console.WriteLine("  --help, -h         显示这段帮助");
        }
    }
}
