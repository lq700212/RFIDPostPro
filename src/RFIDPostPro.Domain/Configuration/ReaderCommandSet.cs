using System;
using System.Collections.Generic;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;

namespace RFIDPostPro.Domain.Configuration
{
    /// <summary>
    /// 读写器命令模板（<c>reader.commands</c>）。每个值都是
    /// <see cref="HexTemplate"/> 语法：第一个字节是命令码，其后是数据区。
    ///
    /// <para>
    /// 【可用变量】<c>{addr}</c> 设备地址、<c>{ant}</c> 天线号（0 基）、
    /// <c>{session}</c> <c>{target}</c> <c>{repeat}</c> 盘存参数、
    /// <c>{stay}</c> 每口重复轮询次数、<c>{interval}</c> 天线间休息毫秒、
    /// <c>{ant0}</c>~<c>{ant7}</c> 快速轮询的第 N 个天线位（该口不轮询时为 255）。
    /// </para>
    ///
    /// <para>
    /// 【默认值 = QBG985N 手册 V4.2.0】<br/>
    /// · 读固件 <c>72</c> → 应答 <c>A0 05 01 72 Major Minor CC</c>（手册第 8 页）<br/>
    /// · 设天线 <c>74 {ant}</c>，天线 0x00~0x07（第 48 页）<br/>
    /// · 查天线 <c>75</c>（第 49 页）<br/>
    /// · 盘存 <c>8B {session} {target} {repeat}</c>（第 25 页）<br/>
    /// · 快速轮询 <c>8A</c> + 八个天线位各带停留次数 + 间隔 + 重复（第 52 页，
    ///   整帧 LEN=0x15）。手册第 28 页另有一版带 Session/Target 的扩展布局
    ///   （LEN=0x20），现场若发现快速轮询不应答可换成：
    ///   <c>8A {ant0} {stay} … {ant7} {stay} {interval} 00 00 00 00 00 {session} {target} 00 00 00 00 {repeat}</c>
    /// </para>
    ///
    /// <para>
    /// 【模板留空 = 不发这条命令】例如设备不需要"设天线"（单口读写器），
    /// 把 <see cref="SetAntenna"/> 清空即可，轮询逻辑会自动跳过。
    /// </para>
    /// </summary>
    public sealed class ReaderCommandSet
    {
        /// <summary>快速轮询默认模板：八口各带停留次数（手册第 52 页）。</summary>
        public const string DefaultFastInventory =
            "8A {ant0} {stay} {ant1} {stay} {ant2} {stay} {ant3} {stay} {ant4} {stay} {ant5} {stay} {ant6} {stay} {ant7} {stay} {interval} {repeat}";

        public ReaderCommandSet()
        {
            GetFirmware = "72";
            SetAntenna = "74 {ant}";
            Inventory = "8B {session} {target} {repeat}";
            FastInventory = DefaultFastInventory;
            Heartbeat = "72";
        }

        /// <summary>读固件版本（体检与"设备是否按协议应答"的判据）。</summary>
        public string GetFirmware { get; set; }

        /// <summary>设置工作天线。</summary>
        public string SetAntenna { get; set; }

        /// <summary>盘存命令（逐口轮询模式用）。</summary>
        public string Inventory { get; set; }

        /// <summary>快速轮询盘存命令（快速轮询模式用）。</summary>
        public string FastInventory { get; set; }

        /// <summary>心跳命令（只用来确认设备还活着）。</summary>
        public string Heartbeat { get; set; }

        /// <summary>
        /// 取某条模板渲染后的命令码（模板首字节）。模板为空或不合法时返回 -1。
        /// 盘存应答的分类要用它，所以必须能在没有变量的情况下拿到命令码。
        /// </summary>
        public int GetCommandCode(string template)
        {
            if (string.IsNullOrWhiteSpace(template)) return -1;

            string[] tokens = template.Trim().Split(new[] { ' ', '\t', '\r', '\n', ',' },
                StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || tokens[0].Length != 2) return -1;

            byte[] one;
            return HexTemplate.TryParseBytes(tokens[0], out one) && one.Length == 1 ? one[0] : -1;
        }

        /// <summary>
        /// 命令模板的基础变量表：设备地址、盘存参数、快速轮询参数、
        /// <c>ant0</c>~<c>antN</c>（该天线口参与轮询填 0 基天线号，否则填 <c>255</c> 表示"不轮询"）。
        /// 调用方再往里加 <c>{ant}</c> 等本次命令专属的变量。
        /// </summary>
        /// <param name="address">设备地址</param>
        /// <param name="settings">读写器配置</param>
        /// <param name="activeAntennas">
        /// 参与轮询的天线口集合（快速轮询用）；传 null 表示全部参与。
        /// </param>
        /// <param name="antennaCount">
        /// 设备物理口数（决定生成多少个 <c>antN</c> 变量）。
        /// 至少生成 8 个，保证默认快速轮询模板在 4 口设备上也能渲染（多余口填 255）。
        /// </param>
        public static Dictionary<string, int> BaseVariables(int address, ReaderSettings settings,
            ISet<int> activeAntennas = null, int antennaCount = 8)
        {
            Dictionary<string, int> vars = new Dictionary<string, int>(24);
            vars["addr"] = address;
            vars["ant"] = 0;
            vars["session"] = settings == null ? 1 : settings.InventorySession;
            vars["target"] = settings == null ? 0 : settings.InventoryTarget;
            vars["repeat"] = settings == null ? 1 : settings.InventoryRepeat;
            vars["stay"] = settings == null ? 1 : settings.FastInventoryStay;
            vars["interval"] = settings == null ? 0 : settings.FastInventoryIntervalMs;

            int slots = Math.Max(8, antennaCount);
            for (int i = 0; i < slots; i++)
                vars["ant" + i] = activeAntennas == null || activeAntennas.Contains(i) ? i : 255;

            return vars;
        }

        /// <summary>
        /// 把一条命令模板渲染成完整帧（自动补帧头、LEN、地址与校验位）。
        /// 模板首字节是命令码，其后是数据区；帧头与 LEN 不用写进模板。
        /// 失败返回 null 并给出原因（<paramref name="variables"/> 里缺变量、模板写错等）。
        /// </summary>
        /// <param name="template">命令模板</param>
        /// <param name="variables">变量表；其中 <c>addr</c> 用作设备地址字节</param>
        /// <param name="format">帧格式</param>
        /// <param name="checksum">校验算法（null = 用格式自带的）</param>
        /// <param name="error">失败原因</param>
        public static byte[] BuildFrame(string template, IDictionary<string, int> variables,
            FrameFormatSettings format, IFrameChecksum checksum, out string error)
        {
            byte[] body;
            if (!HexTemplate.TryRender(template, variables, out body, out error))
                return null;

            // 不含校验位的前缀：[帧头] + LEN + [地址] + 命令码 + 数据区，各字段按帧格式的位置放
            byte[] prefix = new byte[format.PrefixLength - 1 + body.Length];
            if (format.AddressIndex >= 0)
            {
                int address;
                prefix[format.AddressIndex] = (byte)(variables != null && variables.TryGetValue("addr", out address) ? address : 0);
            }
            Array.Copy(body, 0, prefix, format.CommandIndex, body.Length);

            try
            {
                return ReaderFrame.Complete(prefix, format, checksum);
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// 自检：每条模板的首字节必须是合法的两位十六进制命令码。
        /// </summary>
        public string Validate()
        {
            string[] names = { LocCore.T("读固件"), LocCore.T("设天线"), LocCore.T("盘存"), LocCore.T("快速轮询"), LocCore.T("心跳") };
            string[] templates = { GetFirmware, SetAntenna, Inventory, FastInventory, Heartbeat };

            for (int i = 0; i < templates.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(templates[i])) continue;     // 留空 = 不用这条命令

                string[] tokens = templates[i].Trim().Split(new[] { ' ', '\t', '\r', '\n', ',' },
                    StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0 || tokens[0].Length != 2
                    || !Uri.IsHexDigit(tokens[0][0]) || !Uri.IsHexDigit(tokens[0][1]))
                    return LocCore.F("「{0}」命令模板必须以两位十六进制命令码开头，例如 74 {1}", names[i], "{ant}");

                byte[] rendered;
                string error;
                if (!HexTemplate.TryRender(templates[i], DummyVars, out rendered, out error))
                    return LocCore.F("「{0}」命令模板第 {1}", names[i], error);
            }

            return null;
        }

        /// <summary>
        /// 自检用的占位变量表：把所有已知变量名都填 1，只为验证模板结构合法
        /// （真正的值在运行期渲染时给）。
        /// </summary>
        private static readonly Dictionary<string, int> DummyVars = BuildDummyVars();

        private static Dictionary<string, int> BuildDummyVars()
        {
            Dictionary<string, int> vars = new Dictionary<string, int>();
            vars["addr"] = 1;
            vars["ant"] = 0;
            vars["session"] = 1;
            vars["target"] = 0;
            vars["repeat"] = 1;
            vars["stay"] = 1;
            vars["interval"] = 0;
            for (int i = 0; i < 32; i++) vars["ant" + i] = 0;
            return vars;
        }

        public void CopyFrom(ReaderCommandSet source)
        {
            if (source == null) return;
            GetFirmware = source.GetFirmware;
            SetAntenna = source.SetAntenna;
            Inventory = source.Inventory;
            FastInventory = source.FastInventory;
            Heartbeat = source.Heartbeat;
        }
    }
}
