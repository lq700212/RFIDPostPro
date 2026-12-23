using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Threading;
using Kaleidoscope.Stores;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// 读取记录持久化仓储（data\read-records.db，SQLite）。
    ///
    /// <para>
    /// 【干什么】把产线采集到的每条 <see cref="ReadRecord"/> 落盘，使「数据查询」页在
    /// 程序重启后仍能按日期范围 / 工位 / 载体 / 结果查询历史。写入走
    /// <see cref="KxSqliteStore"/> 的单写线程队列（<see cref="EnqueueInsert"/> /
    /// <see cref="EnqueueUpdate"/> 非阻塞），读取走库的独立短连接（<see cref="Query"/> /
    /// <see cref="QueryAll"/> 同步阻塞）。
    /// </para>
    ///
    /// <para>
    /// 【线程纪律】写 API 返回 false 表示未入队（未就绪 / 队列积压保险丝 / 队列满），
    /// 不抛异常；读 API 同步阻塞（BusyTimeout 5 秒），禁止在 UI 线程直接调用，
    /// 界面应 <c>Task.Run</c> 后回到 UI 线程更新绑定。未就绪时读返回空结果。
    /// </para>
    ///
    /// <para>
    /// 【为什么时间存文本】SQLite 没有原生日期类型；<c>ReadAt</c> 统一按
    /// <c>yyyy-MM-dd HH:mm:ss.fff</c>（固定 InvariantCulture）存 TEXT。格式定长且
    /// 字典序与时间序一致，范围过滤直接走字符串比较，索引可用，也方便现场用
    /// DB Browser 直接肉眼核对。写库前统一转本地时间文本，不存 UTC（现场看的是本地时间）。
    /// </para>
    ///
    /// <para>
    /// 【表结构】Id 由宿主 <c>AppHost.NextRecordId</c> 生成（long 自增，启动时用
    /// <see cref="GetMaxId"/> 预热，重启后仍单调不复用）。字段与 <see cref="ReadRecord"/>
    /// 一一对应，枚举存 int，可空字段存 NULL。索引按查询维度建：ReadAt（默认倒序排序与时间
    /// 范围）、StationId（工位筛选）、CarrierId（载体部分匹配）、MesResult（结果筛选）。
    /// </para>
    /// </summary>
    public sealed class ReadRecordStore : IDisposable
    {
        /// <summary>当前表结构版本号（写进 KxSqliteStore DbMeta 便于现场排查）。</summary>
        public const int SchemaVersion = 1;

        /// <summary>库文件名（位于宿主传入的 data 目录下）。</summary>
        public const string DefaultFileName = "read-records.db";

        /// <summary>时间字段落库格式（定长；字典序=时间序）。</summary>
        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

        /// <summary>SELECT 列顺序，Map 方法按此顺序取列。</summary>
        private const string SelectColumns =
            "Id, CarrierId, StationId, StationName, ReaderId, ReaderName, Antenna, ReadAt, " +
            "Direction, RawEpc, RssiDbm, ResendCount, Status, MesResult, AckedAt, LastError, " +
            "MessageText, Sequence";

        private const string InsertSql =
            "INSERT OR REPLACE INTO ReadRecords (" + SelectColumns + ") VALUES (" +
            "@Id, @CarrierId, @StationId, @StationName, @ReaderId, @ReaderName, @Antenna, @ReadAt, " +
            "@Direction, @RawEpc, @RssiDbm, @ResendCount, @Status, @MesResult, @AckedAt, @LastError, " +
            "@MessageText, @Sequence)";

        private const string UpdateSql =
            "UPDATE ReadRecords SET CarrierId=@CarrierId, StationId=@StationId, StationName=@StationName, " +
            "ReaderId=@ReaderId, ReaderName=@ReaderName, Antenna=@Antenna, ReadAt=@ReadAt, " +
            "Direction=@Direction, RawEpc=@RawEpc, RssiDbm=@RssiDbm, ResendCount=@ResendCount, " +
            "Status=@Status, MesResult=@MesResult, AckedAt=@AckedAt, LastError=@LastError, " +
            "MessageText=@MessageText, Sequence=@Sequence WHERE Id=@Id";

        private static readonly string[] CreateTableSqls =
        {
            "CREATE TABLE IF NOT EXISTS ReadRecords (" +
            "Id INTEGER PRIMARY KEY, " +
            "CarrierId TEXT NOT NULL DEFAULT '', " +
            "StationId TEXT NOT NULL DEFAULT '', " +
            "StationName TEXT NOT NULL DEFAULT '', " +
            "ReaderId TEXT NOT NULL DEFAULT '', " +
            "ReaderName TEXT NOT NULL DEFAULT '', " +
            "Antenna INTEGER NOT NULL DEFAULT 0, " +
            "ReadAt TEXT NOT NULL DEFAULT '', " +
            "Direction INTEGER NOT NULL DEFAULT 0, " +
            "RawEpc TEXT NULL, " +
            "RssiDbm INTEGER NULL, " +
            "ResendCount INTEGER NOT NULL DEFAULT 0, " +
            "Status INTEGER NOT NULL DEFAULT 0, " +
            "MesResult INTEGER NOT NULL DEFAULT 0, " +
            "AckedAt TEXT NULL, " +
            "LastError TEXT NULL, " +
            "MessageText TEXT NULL, " +
            "Sequence INTEGER NOT NULL DEFAULT 0)",

            "CREATE INDEX IF NOT EXISTS IX_ReadRecords_ReadAt ON ReadRecords(ReadAt)",
            "CREATE INDEX IF NOT EXISTS IX_ReadRecords_StationId ON ReadRecords(StationId, ReadAt)",
            "CREATE INDEX IF NOT EXISTS IX_ReadRecords_CarrierId ON ReadRecords(CarrierId)",
            "CREATE INDEX IF NOT EXISTS IX_ReadRecords_MesResult ON ReadRecords(MesResult)",
        };

        private readonly KxSqliteStore _store;

        /// <summary>
        /// 构造仓储（只存路径，不碰磁盘）。真正开库在 <see cref="Register"/>。
        /// </summary>
        /// <param name="dbFilePath">库文件全路径（目录不存在时 Register 自动创建）。</param>
        public ReadRecordStore(string dbFilePath)
        {
            if (string.IsNullOrWhiteSpace(dbFilePath))
                throw new ArgumentException("dbFilePath 不能为空", "dbFilePath");

            _store = new KxSqliteStore(dbFilePath, SchemaVersion, CreateTableSqls);
        }

        /// <summary>库文件全路径。</summary>
        public string DbFilePath { get { return _store.DbFilePath; } }

        /// <summary>库是否已就绪（未就绪时写 API 安全降级 no-op，读 API 返回空）。</summary>
        public bool IsReady { get { return _store.IsReady; } }

        /// <summary>写队列积压条数（诊断用）。</summary>
        public int BacklogCount { get { return _store.BacklogCount; } }

        /// <summary>
        /// 库自身运行日志出口（建库失败、写队列积压丢弃、单条落库失败等）。
        /// 默认走 Kaleidoscope 的 <c>LogHelper</c>；宿主可改为接入自己的日志器。
        /// 传 null 视为关闭库日志（置为空委托），避免库内直接调用委托时空引用。
        /// </summary>
        public Action<string> Log
        {
            get { return _store.Log; }
            set { _store.Log = value ?? delegate { }; }
        }

        /// <summary>因队列积压保险丝被丢弃的写入累计条数（诊断用）。</summary>
        public long DroppedCount { get { return _store.DroppedCount; } }

        /// <summary>
        /// 启动存储（幂等）：建目录建库建表、启写线程、坏库自愈。失败返回 false 不抛异常。
        /// </summary>
        public bool Register()
        {
            return _store.Register();
        }

        /// <summary>
        /// 关闭存储（幂等）：停止接收新写入 → 排干写队列 → 关连接。
        /// 调用方必须在释放日志器之前调用，避免写线程排干期间日志出口失效。
        /// </summary>
        public void Close()
        {
            _store.Close();
        }

        public void Dispose()
        {
            _store.Dispose();
        }

        // ================= 写入（非阻塞入队） =================

        /// <summary>
        /// 入队一条「新增读取记录」写入。记录先做字段快照，避免写线程执行时与
        /// 主线程后续的状态更新互相干扰。未就绪/入队失败返回 false（不抛异常）。
        /// </summary>
        public bool EnqueueInsert(ReadRecord record)
        {
            if (record == null || !_store.IsReady) return false;
            ReadRecord snap = Snapshot(record);

            return _store.Enqueue(new KxDbAction
            {
                Name = "新增读取记录",
                Run = delegate(SQLiteCommand cmd)
                {
                    cmd.Parameters.Clear();
                    BindAll(cmd, snap);
                    cmd.CommandText = InsertSql;
                    return cmd.ExecuteNonQuery();
                },
            });
        }

        /// <summary>
        /// 入队一条「更新读取记录」（收到 MES 回执/重发次数变化/失败终态时）。
        /// 若目标行不存在（例如新增时被队列保险丝丢弃），回退为整行 INSERT OR REPLACE，
        /// 保证最终状态仍能落盘。入队失败返回 false（不抛异常）。
        /// </summary>
        public bool EnqueueUpdate(ReadRecord record)
        {
            if (record == null || !_store.IsReady) return false;
            ReadRecord snap = Snapshot(record);

            return _store.Enqueue(new KxDbAction
            {
                Name = "更新读取记录",
                Run = delegate(SQLiteCommand cmd)
                {
                    cmd.Parameters.Clear();
                    BindAll(cmd, snap);
                    cmd.CommandText = UpdateSql;
                    int n = cmd.ExecuteNonQuery();
                    if (n == 0)
                    {
                        cmd.Parameters.Clear();
                        BindAll(cmd, snap);
                        cmd.CommandText = InsertSql;
                        n = cmd.ExecuteNonQuery();
                    }
                    return n;
                },
            });
        }

        // ================= 读取（同步阻塞，禁止 UI 线程直调） =================

        /// <summary>取库内最大记录 Id（启动时预热 <c>AppHost._recordId</c>；未就绪返回 0）。</summary>
        public long GetMaxId()
        {
            if (!_store.IsReady) return 0;

            long max = 0;
            _store.ExecRead(delegate(SQLiteCommand cmd)
            {
                cmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM ReadRecords";
                object v = cmd.ExecuteScalar();
                if (v != null && v != DBNull.Value) max = Convert.ToInt64(v, CultureInfo.InvariantCulture);
            });
            return max;
        }

        /// <summary>
        /// 分页查询 + 统计：返回当前页记录、命中总数、REC 数、ERR 数、去重载体数。
        /// 同一短连接内依次执行统计与明细，保证统计与当页数据是同一时刻的快照。
        /// 未就绪/异常返回空结果（不抛异常）。
        /// </summary>
        /// <param name="query">筛选条件（null 按无条件处理）</param>
        /// <param name="pageIndex">页号（0 基；越界自动修正）</param>
        /// <param name="pageSize">每页条数（&lt;=0 时按 50）</param>
        public ReadRecordQueryResult Query(ReadRecordQuery query, int pageIndex, int pageSize)
        {
            ReadRecordQueryResult empty = new ReadRecordQueryResult();
            if (query == null) query = new ReadRecordQuery();
            if (pageIndex < 0) pageIndex = 0;
            if (pageSize <= 0) pageSize = 50;

            if (!_store.IsReady) return empty;

            List<ReadRecordQueryResult> got = _store.ExecReadList(delegate(SQLiteCommand cmd)
            {
                ReadRecordQueryResult result = new ReadRecordQueryResult();

                // 1) 统计
                cmd.Parameters.Clear();
                string where = BuildWhere(query, cmd);
                cmd.CommandText =
                    "SELECT COUNT(*), " +
                    "COALESCE(SUM(CASE WHEN MesResult=1 THEN 1 ELSE 0 END), 0), " +
                    "COALESCE(SUM(CASE WHEN MesResult=2 THEN 1 ELSE 0 END), 0), " +
                    "COUNT(DISTINCT CarrierId) FROM ReadRecords" + where;

                using (SQLiteDataReader dr = cmd.ExecuteReader())
                {
                    if (dr.Read())
                    {
                        result.TotalCount = dr.IsDBNull(0) ? 0 : Convert.ToInt64(dr.GetValue(0), CultureInfo.InvariantCulture);
                        result.RecCount = dr.IsDBNull(1) ? 0 : Convert.ToInt64(dr.GetValue(1), CultureInfo.InvariantCulture);
                        result.ErrCount = dr.IsDBNull(2) ? 0 : Convert.ToInt64(dr.GetValue(2), CultureInfo.InvariantCulture);
                        result.CarrierCount = dr.IsDBNull(3) ? 0 : Convert.ToInt32(dr.GetValue(3), CultureInfo.InvariantCulture);
                    }
                }

                // 2) 明细（无命中或页码越界时不查，省一次扫描）
                long offset = (long)pageIndex * pageSize;
                if (result.TotalCount > 0 && offset < result.TotalCount)
                {
                    cmd.Parameters.Clear();
                    where = BuildWhere(query, cmd);
                    cmd.CommandText = "SELECT " + SelectColumns + " FROM ReadRecords" + where +
                        " ORDER BY ReadAt DESC, Id DESC LIMIT @limit OFFSET @offset";
                    cmd.Parameters.AddWithValue("@limit", pageSize);
                    cmd.Parameters.AddWithValue("@offset", offset);

                    using (SQLiteDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                            result.Records.Add(Map(dr));
                    }
                }

                return new List<ReadRecordQueryResult> { result };
            });

            if (got == null || got.Count == 0) return empty;
            return got[0];
        }

        /// <summary>
        /// 查询全部命中记录（不分页，导出用）。按时间倒序返回实体列表；
        /// 未就绪/异常返回空列表（不抛异常）。大数据量时请在后台线程调用。
        /// </summary>
        public List<ReadRecord> QueryAll(ReadRecordQuery query)
        {
            if (query == null) query = new ReadRecordQuery();
            if (!_store.IsReady) return new List<ReadRecord>();

            return _store.ExecReadList(delegate(SQLiteCommand cmd)
            {
                List<ReadRecord> list = new List<ReadRecord>();
                cmd.Parameters.Clear();
                string where = BuildWhere(query, cmd);
                cmd.CommandText = "SELECT " + SelectColumns + " FROM ReadRecords" + where +
                    " ORDER BY ReadAt DESC, Id DESC";

                using (SQLiteDataReader dr = cmd.ExecuteReader())
                {
                    while (dr.Read())
                        list.Add(Map(dr));
                }
                return list;
            });
        }

        /// <summary>
        /// 清理早于 <paramref name="cutoff"/> 的记录（按保留天数定期清理）。
        /// 大 DELETE 走 Solo 独占事务（不拖慢正常写入，提交成功后触发增量空间回收），
        /// 同步等待上限 30 秒。返回值：>=0=实际删除行数；-1=未就绪/入队失败/超时/回滚。
        /// 请在后台线程调用。
        /// </summary>
        public int CleanupBefore(DateTime cutoff)
        {
            if (!_store.IsReady) return -1;

            int deleted = -1;
            using (ManualResetEventSlim done = new ManualResetEventSlim(false))
            {
                KxDbAction action = new KxDbAction
                {
                    Name = "清理过期读取记录",
                    Solo = true,
                    Done = done,
                    Run = delegate(SQLiteCommand cmd)
                    {
                        cmd.Parameters.Clear();
                        cmd.CommandText = "DELETE FROM ReadRecords WHERE ReadAt < @cutoff";
                        cmd.Parameters.AddWithValue("@cutoff", ToDbText(cutoff));
                        int n = cmd.ExecuteNonQuery();
                        deleted = n;
                        return n;
                    },
                    OnCommitted = delegate(bool committed)
                    {
                        // 回滚/异常时把行数修正为失败，避免误报
                        if (!committed) deleted = -1;
                    },
                };

                if (!_store.Enqueue(action)) return -1;
                if (!done.Wait(30000)) return -1;
                return deleted;
            }
        }

        // ================= 内部：SQL 条件 / 参数 / 映射 =================

        /// <summary>
        /// 组装 WHERE 子句（无筛选时返回空串），并把参数绑定到命令上。
        /// 调用方应先 <c>cmd.Parameters.Clear()</c>。时间终点按「含该整分钟」：
        /// <c>ReadAt &lt; To + 1 分钟</c>（存储精度到毫秒，等价于包含 To 那一分钟的 00~59.999 秒）。
        /// </summary>
        private static string BuildWhere(ReadRecordQuery q, SQLiteCommand cmd)
        {
            List<string> parts = new List<string>();

            if (q.From.HasValue)
            {
                parts.Add("ReadAt >= @from");
                cmd.Parameters.AddWithValue("@from", ToDbText(q.From.Value));
            }
            if (q.To.HasValue && q.To.Value <= DateTime.MaxValue.AddMinutes(-1))
            {
                // 终点含该整分钟：存库精度到毫秒，取该分钟最后一毫秒（To+1min-1tick 格式化成 .999）作闭区间上界
                parts.Add("ReadAt <= @toInclusive");
                cmd.Parameters.AddWithValue("@toInclusive", ToDbText(q.To.Value.AddMinutes(1).AddTicks(-1)));
            }

            // 载体部分匹配：去掉用户可能带的前导 X/x，空串视为不过滤。
            // SQLite instr() 区分大小写（BINARY 排序规则），与界面的 StringComparison.Ordinal 一致。
            string carrier = q.CarrierFilter == null ? "" : q.CarrierFilter.Trim();
            if (carrier.StartsWith("X", StringComparison.Ordinal) || carrier.StartsWith("x", StringComparison.Ordinal))
                carrier = carrier.Substring(1);
            if (carrier.Length > 0)
            {
                parts.Add("instr(CarrierId, @carrier) > 0");
                cmd.Parameters.AddWithValue("@carrier", carrier);
            }

            if (!string.IsNullOrEmpty(q.StationId))
            {
                parts.Add("StationId = @stationId");
                cmd.Parameters.AddWithValue("@stationId", q.StationId);
            }

            if (q.Result.HasValue)
            {
                parts.Add("MesResult = @mesResult");
                cmd.Parameters.AddWithValue("@mesResult", (int)q.Result.Value);
            }

            if (parts.Count == 0) return "";
            return " WHERE " + string.Join(" AND ", parts);
        }

        /// <summary>绑定全部 18 个列的命名参数（调用方先 Clear 参数）。</summary>
        private static void BindAll(SQLiteCommand cmd, ReadRecord r)
        {
            cmd.Parameters.AddWithValue("@Id", r.Id);
            cmd.Parameters.AddWithValue("@CarrierId", r.CarrierId ?? "");
            cmd.Parameters.AddWithValue("@StationId", r.StationId ?? "");
            cmd.Parameters.AddWithValue("@StationName", r.StationName ?? "");
            cmd.Parameters.AddWithValue("@ReaderId", r.ReaderId ?? "");
            cmd.Parameters.AddWithValue("@ReaderName", r.ReaderName ?? "");
            cmd.Parameters.AddWithValue("@Antenna", r.Antenna);
            cmd.Parameters.AddWithValue("@ReadAt", ToDbText(r.ReadAt));
            cmd.Parameters.AddWithValue("@Direction", (int)r.Direction);
            cmd.Parameters.AddWithValue("@RawEpc", (object)r.RawEpc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@RssiDbm", r.RssiDbm.HasValue ? (object)r.RssiDbm.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@ResendCount", r.ResendCount);
            cmd.Parameters.AddWithValue("@Status", (int)r.Status);
            cmd.Parameters.AddWithValue("@MesResult", (int)r.MesResult);
            cmd.Parameters.AddWithValue("@AckedAt", r.AckedAt.HasValue ? (object)ToDbText(r.AckedAt.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("@LastError", (object)r.LastError ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@MessageText", (object)r.MessageText ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Sequence", r.Sequence);
        }

        /// <summary>按 SelectColumns 顺序把 reader 当前行还原成 ReadRecord。</summary>
        private static ReadRecord Map(SQLiteDataReader dr)
        {
            ReadRecord r = new ReadRecord();
            r.Id = dr.IsDBNull(0) ? 0 : Convert.ToInt64(dr.GetValue(0), CultureInfo.InvariantCulture);
            r.CarrierId = dr.IsDBNull(1) ? "" : dr.GetString(1);
            r.StationId = dr.IsDBNull(2) ? "" : dr.GetString(2);
            r.StationName = dr.IsDBNull(3) ? "" : dr.GetString(3);
            r.ReaderId = dr.IsDBNull(4) ? "" : dr.GetString(4);
            r.ReaderName = dr.IsDBNull(5) ? "" : dr.GetString(5);
            r.Antenna = dr.IsDBNull(6) ? 0 : Convert.ToInt32(dr.GetValue(6), CultureInfo.InvariantCulture);
            r.ReadAt = ParseDbTime(dr.GetValue(7), DateTime.MinValue);
            r.Direction = (ReadDirection)(
                dr.IsDBNull(8) ? 0 : Convert.ToInt32(dr.GetValue(8), CultureInfo.InvariantCulture));
            r.RawEpc = dr.IsDBNull(9) ? null : dr.GetString(9);
            r.RssiDbm = dr.IsDBNull(10) ? (int?)null : Convert.ToInt32(dr.GetValue(10), CultureInfo.InvariantCulture);
            r.ResendCount = dr.IsDBNull(11) ? 0 : Convert.ToInt32(dr.GetValue(11), CultureInfo.InvariantCulture);
            r.Status = (ReadStatus)(
                dr.IsDBNull(12) ? 0 : Convert.ToInt32(dr.GetValue(12), CultureInfo.InvariantCulture));
            r.MesResult = (MesResult)(
                dr.IsDBNull(13) ? 0 : Convert.ToInt32(dr.GetValue(13), CultureInfo.InvariantCulture));
            r.AckedAt = dr.IsDBNull(14) ? (DateTime?)null : ParseDbTime(dr.GetValue(14), DateTime.MinValue);
            r.LastError = dr.IsDBNull(15) ? null : dr.GetString(15);
            r.MessageText = dr.IsDBNull(16) ? null : dr.GetString(16);
            r.Sequence = dr.IsDBNull(17) ? 0 : Convert.ToInt64(dr.GetValue(17), CultureInfo.InvariantCulture);
            return r;
        }

        /// <summary>实体字段浅拷贝快照（字符串不可变；枚举/int/DateTime 为值类型）。</summary>
        private static ReadRecord Snapshot(ReadRecord r)
        {
            return new ReadRecord
            {
                Id = r.Id,
                CarrierId = r.CarrierId,
                StationId = r.StationId,
                StationName = r.StationName,
                ReaderId = r.ReaderId,
                ReaderName = r.ReaderName,
                Antenna = r.Antenna,
                ReadAt = r.ReadAt,
                Direction = r.Direction,
                RawEpc = r.RawEpc,
                RssiDbm = r.RssiDbm,
                ResendCount = r.ResendCount,
                Status = r.Status,
                MesResult = r.MesResult,
                AckedAt = r.AckedAt,
                LastError = r.LastError,
                MessageText = r.MessageText,
                Sequence = r.Sequence,
            };
        }

        private static string ToDbText(DateTime time)
        {
            return time.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }

        private static DateTime ParseDbTime(object value, DateTime fallback)
        {
            if (value == null || value == DBNull.Value) return fallback;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(text)) return fallback;

            DateTime parsed;
            if (DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out parsed))
                return parsed;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return parsed;
            return fallback;
        }
    }

    /// <summary>
    /// 读取记录查询条件（与界面无关的纯条件对象）。
    /// 可空字段为 null 表示该维度不过滤。
    /// </summary>
    public sealed class ReadRecordQuery
    {
        /// <summary>时间范围起点（含）。</summary>
        public DateTime? From { get; set; }

        /// <summary>时间范围终点（含该整分钟内的全部记录，即 [From, To+1min)）。</summary>
        public DateTime? To { get; set; }

        /// <summary>载体号部分匹配（可带前导 X/x，自动剥离；空/null 不过滤）。</summary>
        public string CarrierFilter { get; set; }

        /// <summary>工位号精确匹配（null/空 不过滤）。</summary>
        public string StationId { get; set; }

        /// <summary>MES 结果过滤（null 不过滤；Rec=只查 REC；Err=只查 ERR）。</summary>
        public MesResult? Result { get; set; }
    }

    /// <summary>分页查询结果（当页记录 + 命中统计）。</summary>
    public sealed class ReadRecordQueryResult
    {
        public List<ReadRecord> Records { get; set; }

        /// <summary>命中总条数。</summary>
        public long TotalCount { get; set; }

        /// <summary>命中记录中 MES 回 REC 的条数。</summary>
        public long RecCount { get; set; }

        /// <summary>命中记录中 MES 回 ERR 的条数。</summary>
        public long ErrCount { get; set; }

        /// <summary>命中记录中去重后的载体数。</summary>
        public int CarrierCount { get; set; }

        public ReadRecordQueryResult()
        {
            Records = new List<ReadRecord>();
        }
    }
}
