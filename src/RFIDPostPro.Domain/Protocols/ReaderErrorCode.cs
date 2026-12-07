using System;
using System.Collections.Generic;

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
            t[0x10] = "命令成功";
            t[0x11] = "命令执行失败";
            t[0x20] = "CPU 复位错误";
            t[0x21] = "打开 CW 错误";
            t[0x22] = "天线未连接";
            t[0x23] = "写 Flash 错误";
            t[0x24] = "读 Flash 错误";
            t[0x25] = "设置发射功率错误";
            t[0x31] = "盘存标签错误";
            t[0x32] = "读标签错误";
            t[0x33] = "写标签错误";
            t[0x34] = "锁定标签错误";
            t[0x35] = "灭活标签错误";
            t[0x36] = "无可操作标签";
            t[0x37] = "成功盘存但访问失败";
            t[0x38] = "缓存为空";
            t[0x3C] = "NXP 自定义指令失败";
            t[0x40] = "访问标签错误或访问密码错误";
            t[0x41] = "无效的参数";
            t[0x42] = "wordCnt 超过规定长度";
            t[0x43] = "MemBank 超出范围";
            t[0x44] = "Lock 数据区超出范围";
            t[0x45] = "LockType 超出范围";
            t[0x46] = "读写器地址无效";
            t[0x47] = "天线号超出范围";
            t[0x48] = "输出功率超出范围";
            t[0x49] = "射频规范区域参数超出范围";
            t[0x4A] = "波特率参数超出范围";
            t[0x4B] = "蜂鸣器设置参数超出范围";
            t[0x4C] = "EPC 匹配长度越界";
            t[0x4D] = "EPC 匹配长度错误";
            t[0x4E] = "EPC 匹配参数超出范围";
            t[0x4F] = "频率范围设置参数错误";
            t[0x50] = "无法接收标签的 RN16";
            t[0x51] = "DRM 设置参数错误";
            t[0x52] = "PLL 不能锁定";
            t[0x53] = "射频芯片无响应";
            t[0x54] = "输出达不到指定的输出功率";
            t[0x55] = "版权认证未通过";
            t[0x56] = "频谱规范设置错误";
            t[0x57] = "输出功率过低";
            t[0xEE] = "测量回波损耗失败";
            return t;
        }

        /// <summary>
        /// 错误码的可读释义：<c>0x22 天线未连接</c>；认不出的码只给十六进制。
        /// </summary>
        public static string Describe(int code)
        {
            if (code < 0 || code > 255) return "无状态码";

            string text;
            return Table.TryGetValue(code, out text)
                ? "0x" + code.ToString("X2") + " " + text
                : "0x" + code.ToString("X2");
        }
    }
}
