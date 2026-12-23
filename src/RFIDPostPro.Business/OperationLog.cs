using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Business
{
    /// <summary>
    /// 运行日志里的业务行（现场看十进制，像参考程序那样）。
    ///
    /// <para>
    /// 【口径】日志只写人看得懂的十进制结果：载体号（<c>X0028</c>）、工位号（<c>4106_1</c>，进站 <c>4106</c>）、
    /// 实际发给 MES 的报文（<c>@X0028&amp;4106_1:OK</c>）与服务器回复原文（<c>REC@...</c>）。
    /// 原始 EPC 十六进制仍保存在记录的 <see cref="ReadRecord.RawEpc"/>、导出与调试助手里，
    /// 不灌进运行日志（2026-12-17 现场要求：十六进制可删，现场看十进制）。
    /// </para>
    ///
    /// <para>
    /// 【前缀标识】2026-12-23 起按参考程序日志加 <c>【...】：</c> 前缀（全角冒号后不空格），
    /// 现场扫一眼行首就知道是读到标签、上传成功还是 MES 回复。
    /// 前缀写在整句模板里（不拼 <c>"【" + ... + "】："</c>）——外语语序不同，拼接必错。
    /// </para>
    ///
    /// <para>
    /// 日志量：只在「去重后生成了新记录」时写一行「读到标签」，加上发送/回复各一行，
    /// 轮询反复读到的同一标签不会刷屏。
    /// </para>
    /// </summary>
    public static class OperationLog
    {
        /// <summary>
        /// 读到标签并生成一条记录：<c>【读到标签】：X0028 @ 4106_1（设备一/天线3）</c>。
        /// 闸门关闭时追加「未上报：上报闸门关闭」；进出事件模式的离开记录写「离开记录」。
        /// </summary>
        public static string FormatTagRead(ReadRecord record, bool reportEnabled)
        {
            if (record == null) return "";

            // 整句模板：语序因语言而异，不能拆段拼接
            string action = record.Direction == ReadDirection.Out
                ? LocCore.T("离开记录")
                : LocCore.T("读到标签");

            string line = LocCore.F("【{0}】：X{1} @ {2}（{3}）",
                action, record.CarrierId, record.StationId, record.SourceText);

            if (!reportEnabled) line += LocCore.T("（未上报：上报闸门关闭）");
            return line;
        }

        /// <summary>
        /// 发给 MES 的十进制报文：<c>【上传MES成功】：@X0028&amp;4106_1:OK</c> /
        /// <c>【重发MES成功】：@X0028&amp;4106_1:OK</c>（与参考程序日志同一写法）。
        /// </summary>
        public static string FormatUpload(string line, bool resend)
        {
            // 整句模板：不能拼"【重发MES成功】：" + line，外语语序各不相同
            return resend
                ? LocCore.F("【重发MES成功】：{0}", line ?? "")
                : LocCore.F("【上传MES成功】：{0}", line ?? "");
        }

        /// <summary>
        /// 服务器回复原文：成功 <c>【MES回复成功】：REC@X0028&amp;4106_1:OK</c> /
        /// 失败 <c>【MES回复失败】：ERR@...</c>（按 REC / ERR 区分）。
        /// </summary>
        public static string FormatMesReply(string rawLine, bool success)
        {
            return success
                ? LocCore.F("【MES回复成功】：{0}", rawLine ?? "")
                : LocCore.F("【MES回复失败】：{0}", rawLine ?? "");
        }

        /// <summary>保活心跳已成功写出：<c>【上传MES心跳成功】：ALIVE</c>。</summary>
        public static string FormatAlive(string aliveText)
        {
            return LocCore.F("【上传MES心跳成功】：{0}", aliveText ?? "");
        }
    }
}
