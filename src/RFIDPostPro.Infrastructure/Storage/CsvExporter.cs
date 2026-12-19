using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Infrastructure.Storage
{
    /// <summary>
    /// CSV 导出器（数据查询页"导出"用）。
    ///
    /// <para>
    /// 【为什么用 CSV 而不是 xlsx】<br/>
    /// Docs/07 设计稿的导出弹窗写的是 "Excel (.xlsx)"，但生成 xlsx 需要
    /// EPPlus 等第三方库（几 MB 依赖 + 许可证考量）。CSV 是 Excel 原生支持的格式，
    /// 双击即开、无需任何依赖，对"现场导出对账"这个用途完全够用。
    /// 如果客户后续明确要带格式的 xlsx，再引入 EPPlus 只改本类即可。
    /// </para>
    ///
    /// <para>
    /// 【编码必须带 BOM】<br/>
    /// Excel 打开 UTF-8 CSV 时，没有 BOM 会把中文显示成乱码（这是最常见的
    /// "导出乱码"投诉来源）。所以这里显式用 <c>new UTF8Encoding(true)</c>。
    /// 这与程序内部日志的"UTF-8 无 BOM"口径不同——日志是给程序读的，
    /// CSV 是给 Excel 读的，用途不同所以选择不同。
    /// </para>
    ///
    /// <para>
    /// 【载体号前导零】<br/>
    /// 导出 <c>0244</c> 时 Excel 会自动吃掉前导零变成 244。
    /// 对策：给这类字段加 <c>="0244"</c> 形式的 Excel 公式包装，
    /// 强制 Excel 按文本处理（这是导出数字型编码的标准做法）。
    /// </para>
    /// </summary>
    public static class CsvExporter
    {
        /// <summary>
        /// 导出记录到 CSV。返回文件路径（失败返回 null）。
        /// </summary>
        /// <param name="records">要导出的记录</param>
        /// <param name="exportDirectory">导出目录（相对路径按程序目录解析；null = data/exports）</param>
        public static string ExportRecords(IList<ReadRecord> records, string exportDirectory)
        {
            if (records == null || records.Count == 0) return null;

            try
            {
                string dir = string.IsNullOrWhiteSpace(exportDirectory)
                    ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "exports")
                    : (Path.IsPathRooted(exportDirectory)
                        ? exportDirectory
                        : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, exportDirectory));

                Directory.CreateDirectory(dir);

                string path = Path.Combine(dir,
                    LocCore.F("读取记录_{0}.csv", DateTime.Now.ToString("yyyyMMdd_HHmmss")));

                StringBuilder sb = new StringBuilder();

                // 表头（导出文件给客户/Excel 读，随当前界面语言切换）
                sb.AppendLine(LocCore.T("时间,载体号,工位号,工位名称,来源设备,天线,重发次数,结果,确认时间"));

                for (int i = 0; i < records.Count; i++)
                {
                    ReadRecord r = records[i];
                    if (r == null) continue;

                    sb.Append(r.ReadAt.ToString("yyyy-MM-dd HH:mm:ss")).Append(',');
                    sb.Append(ExcelText(r.CarrierId)).Append(',');      // 前导零保护
                    sb.Append(ExcelText(r.StationId)).Append(',');
                    sb.Append(EscapeCsv(r.StationName)).Append(',');
                    sb.Append(EscapeCsv(r.ReaderName ?? r.ReaderId)).Append(',');
                    sb.Append(r.Antenna).Append(',');
                    sb.Append(r.ResendCount).Append(',');
                    sb.Append(ResultText(r)).Append(',');
                    sb.Append(r.AckedAt.HasValue ? r.AckedAt.Value.ToString("yyyy-MM-dd HH:mm:ss") : "");
                    sb.AppendLine();
                }

                // UTF-8 with BOM：Excel 才认得出中文
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                return path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 结果文本（REC / ERR / 待确认 / 重发中 / 未上报 / 失败）。
        ///
        /// <para>
        /// 【口径必须与界面一致】数据查询页的 <c>RecordRowViewModel.ResultText</c> 与此处
        /// 是同一套业务含义：早期界面用「…」表示"等 MES 回包"，现场当成截断 bug；
        /// 现在两边都写明确中文，且重发中/未上报不再折叠成"待确认"，
        /// 否则导出的 CSV 和界面对不上，排查时又要互相解释。
        /// </para>
        /// </summary>
        private static string ResultText(ReadRecord r)
        {
            switch (r.MesResult)
            {
                case MesResult.Rec: return "REC";
                case MesResult.Err: return "ERR";
                default:
                    if (r.Status == ReadStatus.Failed) return LocCore.T("失败");
                    if (r.Status == ReadStatus.Skipped) return LocCore.T("未上报");
                    return r.ResendCount > 0 ? LocCore.T("重发中") : LocCore.T("待确认");
            }
        }

        /// <summary>
        /// 数字型编码的 Excel 文本保护：包成 <c>="0244"</c>，防止 Excel 吃掉前导零。
        /// </summary>
        private static string ExcelText(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return "=\"\"\"" + value.Replace("\"", "\"\"") + "\"\"\"";
        }

        /// <summary>普通字段的 CSV 转义（含逗号/引号/换行时加引号）。</summary>
        private static string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";

            bool needQuote = value.IndexOf(',') >= 0
                || value.IndexOf('"') >= 0
                || value.IndexOf('\n') >= 0
                || value.IndexOf('\r') >= 0;

            if (!needQuote) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
