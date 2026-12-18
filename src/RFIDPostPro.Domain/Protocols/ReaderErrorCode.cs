using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// 读写器应答里的错误码释义（QBG985N 手册 V4.2.0 第 40~41 页）。
    ///
    /// <para>
    /// 【为什么要有这张表】诊断页只显示 <c>0x22</c> 的话现场看不懂；
    /// 显示"0x22 天线未连接"就能直接去查线。其它厂家的错误码表可能不同，
    /// 认不出的码原样显示十六进制，不影响使用。
    /// </para>
    /// </summary>
    public static class ReaderErrorCode
    {
        private static readonly Dictionary<int, string> Table = BuildTable();

        private static Dictionary<int, string> BuildTable()
        {
            Dictionary<int, string> t = new Dictionary<int, string>();
            t[0x10] = LocCore.T("命令成功");
            t[0x11] = LocCore.T("命令执行失败");
            t[0x20] = LocCore.T("CPU 复位错误");
            t[0x21] = LocCore.T("打开 CW 错误");
            t[0x22] = LocCore.T("天线未连接");
            t[0x23] = LocCore.T("写 Flash 错误");
            t[0x24] = LocCore.T("读 Flash 错误");
            t[0x25] = LocCore.T("设置发射功率错误");
            t[0x31] = LocCore.T("盘存标签错误");
            t[0x32] = LocCore.T("读标签错误");
            t[0x33] = LocCore.T("写标签错误");
            t[0x34] = LocCore.T("锁定标签错误");
            t[0x35] = LocCore.T("灭活标签错误");
            t[0x36] = LocCore.T("无可操作标签");
            t[0x37] = LocCore.T("成功盘存但访问失败");
            t[0x38] = LocCore.T("缓存为空");
            t[0x3C] = LocCore.T("NXP 自定义指令失败");
            t[0x40] = LocCore.T("访问标签错误或访问密码错误");
            t[0x41] = LocCore.T("无效的参数");
            t[0x42] = LocCore.T("wordCnt 超过规定长度");
            t[0x43] = LocCore.T("MemBank 超出范围");
            t[0x44] = LocCore.T("Lock 数据区超出范围");
            t[0x45] = LocCore.T("LockType 超出范围");
            t[0x46] = LocCore.T("读写器地址无效");
            t[0x47] = LocCore.T("天线号超出范围");
            t[0x48] = LocCore.T("输出功率超出范围");
            t[0x49] = LocCore.T("射频规范区域参数超出范围");
            t[0x4A] = LocCore.T("波特率参数超出范围");
            t[0x4B] = LocCore.T("蜂鸣器设置参数超出范围");
            t[0x4C] = LocCore.T("EPC 匹配长度越界");
            t[0x4D] = LocCore.T("EPC 匹配长度错误");
            t[0x4E] = LocCore.T("EPC 匹配参数超出范围");
            t[0x4F] = LocCore.T("频率范围设置参数错误");
            t[0x50] = LocCore.T("无法接收标签的 RN16");
            t[0x51] = LocCore.T("DRM 设置参数错误");
            t[0x52] = LocCore.T("PLL 不能锁定");
            t[0x53] = LocCore.T("射频芯片无响应");
            t[0x54] = LocCore.T("输出达不到指定的输出功率");
            t[0x55] = LocCore.T("版权认证未通过");
            t[0x56] = LocCore.T("频谱规范设置错误");
            t[0x57] = LocCore.T("输出功率过低");
            t[0xEE] = LocCore.T("测量回波损耗失败");
            return t;
        }

        /// <summary>
        /// 错误码的可读释义：<c>0x22 天线未连接</c>；认不出的码只给十六进制。
        /// </summary>
        public static string Describe(int code)
        {
            if (code < 0 || code > 255) return LocCore.T("无状态码");

            string text;
            return Table.TryGetValue(code, out text)
                ? "0x" + code.ToString("X2") + " " + text
                : "0x" + code.ToString("X2");
        }
    }
}
