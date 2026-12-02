using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 标签管道：读写器帧 → 业务记录 → 上报队列（Docs/03 §4.1）。
    ///
    /// <para>
    /// 【六步流水线】<br/>
    /// ① 解析 EPC → 载体号（正则来自配置，不硬编码）<br/>
    /// ② 天线 → 工位（显式映射表，绝不按 1~N 推算）<br/>
    /// ③ 去重判定（载体+工位，120 秒窗口）<br/>
    /// ④ 生成 ReadRecord<br/>
    /// ⑤ 入待发队列<br/>
    /// ⑥ 交给上报（由 AppHost 的上报线程消费，本类只负责入队）
    /// </para>
    ///
    /// <para>
    /// 【为什么 ①② 失败要"静默丢弃 + 计数"而不是记 Error】<br/>
    /// 现场经常有"邻线标签串读"（相邻产线的标签被读到），这是正常现象，
    /// 每天可能上千次。如果每次记 Error，错误日志会被淹掉，
    /// 真正的故障反而看不见。所以：解析不出载体号 → 记 Debug + 计数；
    /// 天线没配工位 → 记 Warn（这是配置问题，工程师需要知道）+ 计数。
    /// </para>
    ///
    /// <para>
    /// 【线程】本类<b>不加锁</b>，按设计由每台设备的轮询线程独占调用
    /// （一台设备一个线程，天然串行）。跨设备的共享状态（去重表）自己带锁。
    /// </para>
    /// </summary>
    public class TagPipeline
    {
        private readonly EpcParser _epcParser;
        private readonly TimeSpan _dedupWindow;
        private readonly Func<long> _idGenerator;

        /// <summary>累计：解析失败 / 未映射 / 去重拒绝 / 生成记录。</summary>
        public long ParseFailures { get; private set; }
        public long UnmappedCount { get; private set; }
        public long DedupRejected { get; private set; }
        public long RecordCreated { get; private set; }

        /// <summary>生成一条新记录时触发（在轮询线程上，订阅方自己封送）。</summary>
        public event EventHandler<ReadRecord> RecordProduced;

        /// <summary>管道各环节的告警（用于界面提示与日志）。</summary>
        public event EventHandler<string> PipelineWarning;

        public TagPipeline(EpcParser epcParser, TimeSpan dedupWindow, Func<long> idGenerator)
        {
            if (epcParser == null) throw new ArgumentNullException(nameof(epcParser));

            _epcParser = epcParser;
            _dedupWindow = dedupWindow;
            _idGenerator = idGenerator ?? (() => DateTime.Now.Ticks);
        }

        /// <summary>
        /// 处理一次读取结果。
        /// </summary>
        /// <param name="epc">原始 EPC 文本</param>
        /// <param name="reader">来源设备配置</param>
        /// <param name="antennaIndex">来源天线口</param>
        /// <param name="dedup">去重表（null = 不去重）</param>
        /// <returns>生成的记录（null = 本次未产生记录）</returns>
        public ReadRecord Process(string epc, ReaderConfig reader, int antennaIndex, Domain.Abstractions.IRecordStore dedup)
        {
            if (reader == null) return null;

            // ① 解析载体号
            string carrierId;
            if (!_epcParser.TryParse(epc, out carrierId))
            {
                ParseFailures++;
                return null;
            }

            // ② 天线 → 工位
            AntennaMapping mapping = reader.FindAntenna(antennaIndex);
            if (mapping == null || !mapping.IsMapped)
            {
                UnmappedCount++;
                RaiseWarning("设备[" + reader.Name + "] 天线" + antennaIndex + " 未映射工位，已忽略读取结果（EPC=" + epc + "）");
                return null;
            }

            // ③ 去重
            if (dedup != null && !dedup.TryAccept(carrierId, mapping.StationId, _dedupWindow))
            {
                DedupRejected++;
                return null;
            }

            // ④ 生成记录
            ReadRecord record = new ReadRecord();
            record.Id = _idGenerator();
            record.CarrierId = carrierId;
            record.StationId = mapping.StationId;
            record.StationName = "";                 // 由 AppHost 补（它持有工位表）
            record.ReaderId = reader.Id;
            record.ReaderName = reader.Name;
            record.Antenna = antennaIndex;
            record.ReadAt = DateTime.Now;
            record.ResendCount = 0;
            record.Status = ReadStatus.Pending;
            record.MesResult = MesResult.None;

            RecordCreated++;

            EventHandler<ReadRecord> handler = RecordProduced;
            if (handler != null)
            {
                try { handler(this, record); }
                catch { }
            }

            return record;
        }

        private void RaiseWarning(string message)
        {
            EventHandler<string> handler = PipelineWarning;
            if (handler == null) return;
            try { handler(this, message); }
            catch { }
        }
    }
}
