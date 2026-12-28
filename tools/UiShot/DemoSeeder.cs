using System;
using System.Collections.Generic;
using System.Reflection;
using RFIDPostPro.App.ViewModels;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Infrastructure.Logging;
using RFIDPostPro.Infrastructure.Storage;

namespace UiShot
{
    /// <summary>
    /// 把界面喂成"有数据"的演示态，只用于 README / 文档截图。
    ///
    /// <para>
    /// 【原则】不写死界面显示值，尽量走程序自己的处理路径：
    /// 总览走 <c>OnRecordProduced</c>、日志走 <c>OnLogEntry</c>、
    /// 诊断走 <c>FlushBuffer</c>、查询走 <c>DoQuery</c>。这样表格排序、KPI 汇总、
    /// 状态胶囊都是程序真实算出来的，截图和实际运行逻辑一致。
    /// </para>
    ///
    /// <para>
    /// 【不会做的事】不启动采集、不连接设备、不写回 appsettings.json。
    /// 设备"在线"只是内存里的连接标记，进程退出即消失。
    /// </para>
    /// </summary>
    internal static class DemoSeeder
    {
        private static readonly string[] Carriers =
        {
            "0244", "0318", "0527", "0611", "0782", "0945", "1103", "1246",
            "1377", "1489", "1592", "1706", "1814", "1928", "2043", "2157"
        };

        public static void Seed(AppHost host, MainViewModel vm)
        {
            DateTime now = DateTime.Now;
            List<ReaderConfig> readers = EnabledReaders(host);

            FakeDevicesOnline(host, readers);
            MarkCollecting(host, vm, now);
            vm.Devices.Reload();

            SeedOverview(host, vm, now, readers);
            SeedRecords(host, vm, now, readers);
            SeedLogs(host, vm, now);
            SeedDiagnostics(vm, now);
        }

        // ================= 天线感应灯墙 =================

        /// <summary>
        /// 给灯墙喂一组真实事件形态的演示数据（走 VM 自己的事件入口 + OnTick，不直接改显示字段）：
        /// 启用口先全部"轮询成功"（待感应），再让 3~4 个口读到有效载体标签（其中一口连续读到 3 次验证合并）、
        /// 1 个口读到非本线标签（橙色「其他（非载体）」），1~2 个口模拟"轮询失败"（红色），
        /// 未启用/未映射的空口保持暗色。
        /// </summary>
        public static void SeedSense(MainViewModel vm, DateTime now)
        {
            AntennaSenseViewModel sense = vm == null ? null : vm.Sense;
            if (sense == null) return;

            List<ReaderSenseGroupViewModel> groups = new List<ReaderSenseGroupViewModel>();
            for (int i = 0; i < sense.Groups.Count; i++)
            {
                if (sense.Groups[i].ReaderEnabled) groups.Add(sense.Groups[i]);
            }
            if (groups.Count == 0) return;

            // 1) 所有参与轮询的口先成功轮询一次 → 基础状态"待感应"
            for (int g = 0; g < groups.Count; g++)
            {
                for (int a = 0; a < groups[g].Lamps.Count; a++)
                {
                    SenseLampViewModel lamp = groups[g].Lamps[a];
                    if (lamp.Enabled)
                        FeedPoll(sense, groups[g].ReaderId, lamp.Antenna, true, null, now.AddMilliseconds(-1500));
                }
            }

            // 2) 挑几个启用口喂标签（默认口径：前 12 字节大端十进制 + 4 位补零）
            HashSet<string> tagged = new HashSet<string>();
            int taggedCount = 0;

            for (int g = 0; g < groups.Count && taggedCount < 4; g++)
            {
                ReaderSenseGroupViewModel group = groups[g];
                int perGroup = 0;
                for (int a = 0; a < group.Lamps.Count && taggedCount < 4; a++)
                {
                    SenseLampViewModel lamp = group.Lamps[a];
                    if (!lamp.Enabled) continue;

                    string epc;
                    int rssi;
                    switch (taggedCount)
                    {
                        case 0: epc = "00000000000000000000001CE2801160600002054B3E5C1F"; rssi = -58; break; // X0028
                        case 1: epc = "000000000000000000000751E2801160600002054B3E5C20"; rssi = -64; break; // X1873
                        case 2: epc = "000000000000000000000752E2801160600002054B3E5C21"; rssi = -61; break; // X1874
                        default: epc = "00000000000000000000013EE2801160600002054B3E5C22"; rssi = -66; break; // X0318
                    }

                    FeedTag(sense, group.ReaderId, lamp.Antenna, epc, rssi, now.AddMilliseconds(-700 - (taggedCount * 60)));
                    tagged.Add(group.ReaderId + "|" + lamp.Antenna);
                    taggedCount++;
                    perGroup++;

                    // 第一个口连续读到 3 次（间隔在 1.2s 合并窗口内）→ 最近感应列表合并为一条 ×3
                    if (taggedCount == 1)
                    {
                        FeedTag(sense, group.ReaderId, lamp.Antenna, epc, rssi + 1, now.AddMilliseconds(-350));
                        FeedTag(sense, group.ReaderId, lamp.Antenna, epc, rssi, now);
                    }

                    if (perGroup >= 2) break;
                }
            }

            // 2b) 给第一台设备再喂一张非本线标签（ASCII 文本 "CUX_PMES041M" + Impinj TID）：
            // 按 HexToDecimal 会解出超长数（超过 CarrierMaxLength=8）判为「其他（非载体）」，
            // 灯格应亮橙色并在最近感应列出「其他（非载体）」，不生成记录、不上报。
            {
                const string nonCarrierEpc = "4355585F504D4553303431E280680000000000000085";
                for (int g = 0; g < groups.Count; g++)
                {
                    bool fed = false;
                    for (int a = 0; a < groups[g].Lamps.Count; a++)
                    {
                        SenseLampViewModel lamp = groups[g].Lamps[a];
                        if (!lamp.Enabled) continue;
                        string lampKey = groups[g].ReaderId + "|" + lamp.Antenna;
                        if (tagged.Contains(lampKey)) continue;

                        FeedTag(sense, groups[g].ReaderId, lamp.Antenna, nonCarrierEpc, -71,
                            now.AddMilliseconds(-450));
                        tagged.Add(lampKey);
                        fed = true;
                        break;
                    }
                    if (fed) break;
                }
            }

            // 3) 挑两个未在亮灯的启用口模拟轮询失败（设天线被拒 / 盘存无应答）
            int faults = 0;
            for (int g = 1; g < groups.Count && faults < 2; g++)
            {
                ReaderSenseGroupViewModel group = groups[g];
                for (int a = group.Lamps.Count - 1; a >= 0 && faults < 2; a--)
                {
                    SenseLampViewModel lamp = group.Lamps[a];
                    if (!lamp.Enabled) continue;
                    if (tagged.Contains(group.ReaderId + "|" + lamp.Antenna)) continue;

                    FeedPoll(sense, group.ReaderId, lamp.Antenna, false,
                        faults == 0 ? "盘存无应答：连接超时" : "设天线被拒绝：天线未连接（0x22）",
                        now.AddMilliseconds(-900));
                    faults++;
                }
            }

            Reflect.Call(sense, "OnTick");
        }

        private static void FeedPoll(AntennaSenseViewModel sense, string readerId, int antenna,
            bool ok, string error, DateTime time)
        {
            AntennaPolledEventArgs e = new AntennaPolledEventArgs();
            e.ReaderId = readerId;
            e.Antenna = antenna;
            e.Ok = ok;
            e.Error = error;
            e.Time = time;
            Reflect.Call(sense, "OnHostAntennaPolled", null, e);
        }

        private static void FeedTag(AntennaSenseViewModel sense, string readerId, int antenna,
            string epc, int rssiDbm, DateTime time)
        {
            TagObservedEventArgs e = new TagObservedEventArgs();
            e.ReaderId = readerId;
            e.Antenna = antenna;
            e.Epc = epc;
            e.RssiDbm = rssiDbm;
            e.Time = time;
            Reflect.Call(sense, "OnHostTagObserved", null, e);
        }

        // ================= 设备在线 / 顶栏 =================

        private static void FakeDevicesOnline(AppHost host, List<ReaderConfig> readers)
        {
            for (int i = 0; i < readers.Count; i++)
            {
                object client = host.FindReaderClient(readers[i].Id);
                if (client != null) Reflect.SetField(client, "_connected", true);
            }
        }

        private static void MarkCollecting(AppHost host, MainViewModel vm, DateTime now)
        {
            // 顶栏胶囊读 host.IsRunning；运行时长读 MainViewModel._startedAt
            Reflect.SetField(host, "_running", true);
            try { Reflect.SetField(vm, "_startedAt", now.AddHours(-5).AddMinutes(-37)); } catch { }
            Reflect.Call(vm, "RefreshTopBar");
            try { Reflect.Call(vm, "RefreshFoot"); } catch { }
        }

        // ================= 运行总览 =================

        private static void SeedOverview(AppHost host, MainViewModel vm, DateTime now, List<ReaderConfig> readers)
        {
            MainOverviewViewModel ov = vm.Overview;
            List<Station> stations = host.Settings.Stations;
            if (stations == null || stations.Count == 0) return;

            // 设备在线统计先算一遍（6/6），否则工位会全部判成断线
            Reflect.Call(ov, "RefreshDeviceStats");

            // 最近读取流水：走真实的事件处理，今日计数 / 工位计数 / 结果回填都自动完成。
            // 从旧到新喂（OnRecordProduced 是 Insert(0)），最终列表顶部=最新。
            for (int i = 11; i >= 0; i--)
            {
                Station st = stations[i % stations.Count];
                ReaderConfig rc = readers[i % readers.Count];
                ReadRecord r = MakeRecord(host, st, rc, now.AddSeconds(-(i * 7 + 4)), 9000 + i);
                bool err = i == 2;
                r.MesResult = err ? MesResult.Err : MesResult.Rec;
                r.Status = err ? ReadStatus.Rejected : ReadStatus.Acked;
                r.ResendCount = err ? 1 : 0;
                r.AckedAt = r.ReadAt.AddMilliseconds(46);

                Reflect.Call(ov, "OnRecordProduced", null, r);
                Reflect.Call(ov, "OnRecordUpdated", null, r);
            }

            // 工位状态覆盖：在读 4（<30 秒）/ 空闲 20（4~12 分钟前读过 4 个 + 本次未读到 16 个）
            for (int i = 0; i < ov.Stations.Count; i++)
            {
                StationRowViewModel row = ov.Stations[i];
                Station st = FindStation(stations, row.StationId);
                if (st == null) continue;

                ReaderConfig rc = readers[i % readers.Count];
                if (i < 4)
                    row.RegisterRead(MakeRecord(host, st, rc, now.AddSeconds(-(i * 6 + 5)), 100 + i));
                else if (i < 7)
                    row.RegisterRead(MakeRecord(host, st, rc, now.AddMinutes(-(4 + (i - 4))), 200 + i));
                else if (i == 7)
                    row.RegisterRead(MakeRecord(host, st, rc, now.AddMinutes(-12), 300));
            }

            // 工位表的"今日读取"给演示累计值（真实运行里由每次读取累加）
            long[] todayCounts = { 168, 152, 143, 137, 129, 118, 96, 84, 72,
                                   68, 61, 57, 52, 49, 45, 41, 38, 35,
                                   32, 29, 26, 24, 21, 18 };
            for (int i = 0; i < ov.Stations.Count && i < todayCounts.Length; i++)
            {
                Reflect.SetField(ov.Stations[i], "_todayCount", todayCounts[i]);
                Reflect.Raise(ov.Stations[i], "TodayCountText");
            }

            // 仪表条累计值：今日读取 / 成功率展示大屏口径
            Reflect.SetField(ov, "_todayReadCount", 1286L);
            Reflect.SetField(ov, "_recCount", 1274L);
            Reflect.SetField(ov, "_errCount", 12L);
            try { Reflect.SetField(ov, "_startedAt", now.AddHours(-5).AddMinutes(-12)); } catch { }
            try { Reflect.SetField(ov, "_lastAckAt", (DateTime?)now.AddSeconds(-6)); } catch { }

            Queue<DateTime> times = (Queue<DateTime>)Reflect.GetField(ov, "_recentReadTimes");
            times.Clear();
            for (int i = 0; i < 23; i++) times.Enqueue(now.AddSeconds(-3 - i * 2));

            Reflect.RaiseAll(ov,
                "TodayReadText", "RecentMinuteText", "SuccessRateText", "SuccessRateValueText",
                "SuccessUnitText", "IsSuccessUnknown", "HasMesFailures", "SuccessSubText",
                "CollectingHintText", "StationFootText",
                "OnlineDeviceText", "OnlineValueText", "OnlineTotalText", "OnlineSubText",
                "ReaderOnlineText", "ShowOfflineBanner", "OfflineBannerTitle");
        }

        // ================= 数据查询 =================

        private static void SeedRecords(AppHost host, MainViewModel vm, DateTime now, List<ReaderConfig> readers)
        {
            RecordsViewModel rv = vm.Records;
            List<Station> stations = host.Settings.Stations;
            if (stations == null || stations.Count == 0) return;

            // v0.0.70 起读取记录落盘 SQLite：演示数据也必须经仓储写队列进库，
            // 再让 VM 走真实查询路径（Task.Run + 版本号）渲染，不能像旧版那样塞内存 List。
            if (host.ReadRecords == null || !host.ReadRecords.IsReady) return;

            for (int i = 0; i < 280; i++)
            {
                Station st = stations[i % stations.Count];
                ReaderConfig rc = readers[i % readers.Count];
                ReadRecord r = MakeRecord(host, st, rc, now.AddMinutes(-i), 40000 + i);

                bool err = i % 19 == 0;
                r.MesResult = err ? MesResult.Err : MesResult.Rec;
                r.Status = err ? ReadStatus.Rejected : ReadStatus.Acked;
                r.ResendCount = i % 53 == 0 ? 1 : 0;
                r.AckedAt = r.ReadAt.AddMilliseconds(38 + (i % 12));

                if (i == 0)
                {
                    r.CarrierId = "000000000000000000000752E280117120000062E9FA09B1";
                    r.MesResult = MesResult.None;
                    r.Status = ReadStatus.Sent;
                    r.ResendCount = 1;
                    r.AckedAt = null;
                }

                host.ReadRecords.EnqueueInsert(r);
            }

            // 等写线程把 280 条排干（UiShot 的数据库在 harness 自己的 bin 目录，启动前已删旧库）
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    ReadRecordQueryResult probe = host.ReadRecords.Query(new ReadRecordQuery(), 0, 1);
                    if (probe != null && probe.TotalCount >= 280) break;
                }
                catch { }
                System.Threading.Thread.Sleep(30);
            }

            // DoQuery 会重算 KPI、分页与 PageRows，和用户点"查询"完全同一条路径
            Reflect.Call(rv, "DoQuery");
        }

        // ================= 日志 =================

        private static void SeedLogs(AppHost host, MainViewModel vm, DateTime now)
        {
            LogsViewModel lv = vm.Logs;
            List<ReaderConfig> readers = EnabledReaders(host);

            // harness 启动时 Logger 会写一行授权提示，截图里不要它：
            // 清空视图后再按演示内容重新灌（不删日志文件）
            System.Collections.IList buffer =
                (System.Collections.IList)Reflect.GetField(lv, "_buffer");
            buffer.Clear();
            lv.Rows.Clear();
            Reflect.RaiseAll(lv, "HeaderSubText", "IsEmpty", "EmptyHintText");

            string[] lines =
            {
                "应用启动完成，配置 appsettings.json 已加载",
                ConnLog(readers, 0),
                ConnLog(readers, 1),
                ConnLog(readers, 2),
                "采集已启动 · 48 个天线口轮询中",
                "[MES] 连接成功 · 心跳间隔 10s",
                "R1 天线 1 读到载体 X0244 → 工位 4101_1",
                "上报成功 REC@X0244&4101_1",
                "R2 天线 3 读到载体 X0318 → 工位 4106_1",
                "上报成功 REC@X0318&4106_1",
                "R3 天线 5 读到载体 X0527 → 工位 4111_1",
                "上报成功 REC@X0527&4111_1",
                "[MES] 最近回包 46 ms",
                "R4 天线 3 读到载体 X0611 → 工位 4114_1",
                "上报成功 REC@X0611&4114_1",
                "R5 天线 7 读到载体 X0782 → 工位 4120_1",
                "上报成功 REC@X0782&4120_1",
                "R6 天线 3 读到载体 X0945 → 工位 4122_1",
                "上报成功 REC@X0945&4122_1",
                "R1 天线 1 读到载体 X1103 → 工位 4101_1",
                "上报成功 REC@X1103&4101_1",
                "R2 天线 7 读到载体 X1246 → 工位 4108_1",
                "上报成功 REC@X1246&4108_1",
                "R4 读超时 2 次，已标记断线并转入重连退避",
                "重连 R4（第 1 次，5 秒后）",
                ReconnLog(readers, 3),
                "上报失败：MES 连接超时（X1377 / 4108_1），进入待重发队列",
                "重发成功 REC@X1377&4108_1（第 1 次重发）",
                "R3 天线 0 读到载体 X1489 → 工位 4109",
                "上报成功 REC@X1489&4109"
            };

            int count = lines.Length;
            for (int i = 0; i < count; i++)
            {
                LogEntry e = new LogEntry
                {
                    Time = now.AddSeconds(-(count - i) * 9),
                    Message = lines[i]
                };
                Reflect.Call(lv, "OnLogEntry", null, e);
            }
        }

        // ================= 通讯诊断 =================

        private static void SeedDiagnostics(MainViewModel vm, DateTime now)
        {
            DiagnosticsViewModel dv = vm.Diagnostics;
            object queue = Reflect.GetField(dv, "_buffer");
            MethodInfo enqueue = queue.GetType().GetMethod("Enqueue");

            // 一帧"选天线 + 读 EPC"的示意报文（A0 帧头 + 长度 + 载荷）
            byte[] tx = { 0xA0, 0x04, 0x01, 0x02, 0x00, 0x5A, 0xA5 };
            byte[] rx = { 0xA0, 0x0B, 0x02, 0x00, 0x00, 0x00, 0x31, 0x33, 0x35, 0x31, 0x00, 0x7C, 0xA5 };

            // 发送 / 接收成对出现（同一链路），平均往返才有值；共 120 帧
            for (int i = 0; i < 120; i++)
            {
                bool send = i % 2 == 0;
                int channel = i / 2 % 6 + 1;
                CommTraceEventArgs e = new CommTraceEventArgs
                {
                    IsSend = send,
                    Channel = "R" + channel,
                    Raw = send ? tx : rx,
                    Note = send ? "选天线 " + channel : "EPC → X" + Carriers[i % Carriers.Length],
                    Time = now.AddMilliseconds(-(120 - i) * 47),
                    IsAbnormal = i == 37
                };
                enqueue.Invoke(queue, new object[] { e });
            }

            // FlushBuffer 会累计收发帧数、平均往返、异常数，并刷新报文流
            Reflect.Call(dv, "FlushBuffer");

            // 让按钮显示"停止抓包"（运行态），与 KPI/报文流一致
            try
            {
                typeof(DiagnosticsViewModel)
                    .GetProperty("IsCapturing")
                    .SetValue(dv, true, null);
            }
            catch { }
        }

        // ================= 小工具 =================

        /// <summary>演示日志里的连接行取配置里的真实地址（不写死示例 IP）。</summary>
        private static string ConnLog(List<ReaderConfig> readers, int index)
        {
            if (index < 0 || index >= readers.Count)
                return "[R" + (index + 1) + "] 连接成功";
            ReaderConfig cfg = readers[index];
            return "[" + cfg.Id + "] 连接成功 " + cfg.Ip + ":" + cfg.Port;
        }

        /// <summary>演示日志里的重连行同样取配置里的真实地址。</summary>
        private static string ReconnLog(List<ReaderConfig> readers, int index)
        {
            if (index < 0 || index >= readers.Count)
                return "[R" + (index + 1) + "] 重连成功";
            ReaderConfig cfg = readers[index];
            return "[" + cfg.Id + "] 重连成功 " + cfg.Ip + ":" + cfg.Port;
        }

        private static List<ReaderConfig> EnabledReaders(AppHost host)
        {
            List<ReaderConfig> list = new List<ReaderConfig>();
            if (host.Settings == null || host.Settings.Reader == null
                || host.Settings.Reader.Devices == null)
                return list;

            for (int i = 0; i < host.Settings.Reader.Devices.Count; i++)
            {
                ReaderConfig cfg = host.Settings.Reader.Devices[i];
                if (cfg != null && cfg.Enabled) list.Add(cfg);
            }
            return list;
        }

        private static Station FindStation(List<Station> stations, string stationId)
        {
            for (int i = 0; i < stations.Count; i++)
            {
                if (stations[i] != null
                    && string.Equals(stations[i].StationId, stationId, StringComparison.Ordinal))
                    return stations[i];
            }
            return null;
        }

        /// <summary>找一个站的上报读点（优先 ReportEnabled，其次任意启用映射），只用于演示数据。</summary>
        private static AntennaMapping FindReportingPoint(AppHost host, string stationId)
        {
            if (host == null || host.Settings == null || host.Settings.Reader == null
                || host.Settings.Reader.Devices == null) return null;

            AntennaMapping fallback = null;
            for (int i = 0; i < host.Settings.Reader.Devices.Count; i++)
            {
                ReaderConfig rc = host.Settings.Reader.Devices[i];
                if (rc == null || rc.Antennas == null) continue;
                for (int a = 0; a < rc.Antennas.Count; a++)
                {
                    AntennaMapping m = rc.Antennas[a];
                    if (m == null || !m.Enabled || !m.IsMapped) continue;
                    if (!string.Equals(StationIdFormat.BaseOf(m.StationId), stationId, StringComparison.Ordinal)) continue;
                    if (m.ReportEnabled) return m;
                    if (fallback == null) fallback = m;
                }
            }
            return fallback;
        }

        private static ReadRecord MakeRecord(AppHost host, Station st, ReaderConfig rc, DateTime time, int seq)
        {
            // 记录用读点级工位号（进站 4101 / 出站 4101_1），与真实采集记录口径一致。
            AntennaMapping point = FindReportingPoint(host, st.StationId);
            return new ReadRecord
            {
                Id = seq,
                CarrierId = Carriers[seq % Carriers.Length],
                StationId = point != null ? point.StationId : st.StationId,
                StationName = point != null ? (point.StationName ?? "") : st.DisplayName,
                ReaderId = rc == null ? "R1" : rc.Id,
                ReaderName = rc == null ? "设备一" : rc.Name,
                Antenna = seq % 8 + 1,
                ReadAt = time,
                Status = ReadStatus.Acked,
                MesResult = MesResult.Rec,
                AckedAt = time.AddMilliseconds(42)
            };
        }
    }
}
