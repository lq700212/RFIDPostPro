using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MesSimulator
{
    /// <summary>
    /// MES 模拟器：监听 TCP 端口，收到一行过账报文就回一行 REC（可配置成 ERR / 不回）。
    ///
    /// <para>
    /// 【报文口径】默认按本软件出厂模板理解：<c>@X{载体号}&amp;{工位号}{重发后缀}:OK</c>。
    /// 应答回 <c>REC@X{载体号}&amp;{工位号}:OK</c>（与旧版 MES 的应答格式一致）。
    /// 认不出的报文按原样回 <c>REC</c>，方便验证"成功关键字"配置。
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
        private static int _port = 6001;
        private static int _failEvery;          // 每 N 条回一次 ERR（0 = 不回 ERR）
        private static bool _noReply;           // 只收不回
        private static bool _upperRec = true;   // 回 REC（false 时回 OK）
        private static string _bind = "0.0.0.0";

        private static int _received;
        private static int _replied;

        private static int Main(string[] args)
        {
            if (!ParseArgs(args)) return 2;

            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("MES 模拟器");
            Console.WriteLine("  监听 " + _bind + ":" + _port
                + (_noReply ? "（只收不回）" : (_failEvery > 0 ? "（每 " + _failEvery + " 条回一次 ERR）" : "（全部回 REC）")));
            Console.WriteLine("  应答格式：REC@X{载体}&{工位}:OK；Ctrl+C 退出");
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
            Console.WriteLine("已退出。共收到 " + _received + " 条，回复 " + _replied + " 条。");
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
                using (StreamReader reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true))
                using (StreamWriter writer = new StreamWriter(stream, Encoding.ASCII, 4096, true))
                {
                    writer.NewLine = "\r\n";
                    writer.AutoFlush = true;

                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;

                        Interlocked.Increment(ref _received);
                        Console.WriteLine("[" + Now() + "] ← " + line);

                        if (_noReply) continue;

                        bool fail = _failEvery > 0 && _received % _failEvery == 0;
                        string reply = BuildReply(line, fail);

                        writer.WriteLine(reply);
                        Interlocked.Increment(ref _replied);
                        Console.WriteLine("[" + Now() + "] → " + reply);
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
        /// 按收到的一行拼应答：认得出 <c>@X载体&amp;工位</c> 就带上它们回显，
        /// 认不出就回一个裸的成功关键字（用来验证"有应答即成功"的配置）。
        /// </summary>
        private static string BuildReply(string line, bool fail)
        {
            string keyword = fail ? "ERR" : (_upperRec ? "REC" : "OK");

            string carrier, station, resend;
            if (!TryParseLine(line, out carrier, out station, out resend))
                return keyword;

            return keyword + "@X" + carrier + "&" + station + resend + ":OK";
        }

        /// <summary>
        /// 从 <c>@X1351&amp;0003_1:OK</c> 里拆出载体号、工位号与重发后缀。
        /// 也容忍报文前后有其它内容（按第一个 '@' 起算）。
        /// </summary>
        private static bool TryParseLine(string line, out string carrier, out string station, out string resend)
        {
            carrier = null;
            station = null;
            resend = "";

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

            int underscore = stationPart.IndexOf('_');
            if (underscore >= 0)
            {
                resend = stationPart.Substring(underscore);
                stationPart = stationPart.Substring(0, underscore);
            }

            if (carrier.Length == 0 || stationPart.Length == 0) return false;

            station = stationPart;
            return true;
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
            Console.WriteLine("  --help, -h         显示这段帮助");
        }
    }
}
