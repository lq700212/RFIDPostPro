using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Abstractions;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Logging;
using RFIDPostPro.Infrastructure.Security;
using RFIDPostPro.Infrastructure.Storage;
using RFIDPostPro.Infrastructure.Tcp;

namespace RFIDPostPro.Tests
{
    /// <summary>
    /// 协议 golden 用例。全部断言对照厂家手册 V4.2.0 的示例帧或公开标准检查值，
    /// 不依赖真机。运行：<c>dotnet run --project tests\RFIDPostPro.Tests</c>
    /// </summary>
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            Section("帧构造（对照手册示例帧）", FrameBuildTests);
            Section("校验算法", ChecksumTests);
            Section("分帧器", FrameParserTests);
            Section("标签应答解析", TagReplyTests);
            Section("载体号解析与过滤", CarrierTests);
            Section("MES 报文与应答判定", MesTests);
            Section("MES 自测（回环 / 假服务器）", MesSelfTestTests);
            Section("MES 报文对照诊断探针", MesProbeTests);
            Section("调试助手手动上报与角色权限", ManualReportTests);
            Section("MES 客户端保活 / 分帧 / ERR 节流", MesClientBehaviorTests);
            Section("运行日志（十进制）", OperationLogTests);
            Section("配置 JSON 往返", ConfigTests);
            Section("在场跟踪与上报策略", PresenceTests);
            Section("新口径工位号（41 前缀 / 出站 _1）", StationIdSchemeTests);
            Section("读取记录持久化（SQLite）", ReadRecordStoreTests);
            Section("读写器轮询（启用天线动态生效 / 环形不重复）", ReaderPollerTests);
            Section("登录历史与记住密码（dev 不记住）", LoginHistoryTests);

            Console.WriteLine();
            Console.WriteLine("通过 " + _passed + "，失败 " + _failed);
            return _failed == 0 ? 0 : 1;
        }

        // ==================== 帧构造 ====================

        private static void FrameBuildTests()
        {
            FrameFormatSettings format = new FrameFormatSettings();
            IFrameChecksum checksum = format.CreateChecksum();

            ReaderSettings reader = new ReaderSettings();

            // 手册第 8 页：读固件 A0 03 01 72 EA
            byte[] firmware = Build("72", 1, reader, format, checksum);
            EqualHex("读固件", "A0 03 01 72 EA", firmware);

            // 手册第 48 页：设 1 号天线（天线号 0）A0 04 01 74 00 E7
            Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(1, reader);
            vars["ant"] = 0;
            string error;
            byte[] setAntenna = ReaderCommandSet.BuildFrame("74 {ant}", vars, format, checksum, out error);
            EqualHex("设天线 0", "A0 04 01 74 00 E7", setAntenna);

            // 无帧头、长度口径 1、CRC16 的另一种协议：只验证"结构自洽"，不比对厂家帧
            FrameFormatSettings alt = new FrameFormatSettings();
            alt.HasHeader = false;
            alt.LengthOffset = 1;
            alt.Checksum = ChecksumAlgorithm.Crc16Mcrf4xx.ToString();
            byte[] altFrame = Build("8B 01 00 01", 1, reader, alt, alt.CreateChecksum());
            True("无帧头帧首字节是 LEN", altFrame[0] == altFrame.Length - 1);
            True("无帧头帧能被自己解析回来",
                ReaderFrame.Parse(altFrame, alt) != null);
        }

        // ==================== 校验 ====================

        private static void ChecksumTests()
        {
            // CRC16 标准检查值：字符串 "123456789"
            byte[] data = Encoding.ASCII.GetBytes("123456789");

            byte[] modbus = FrameChecksum.Create(ChecksumAlgorithm.Crc16Modbus).Compute(data, 0, data.Length);
            EqualHex("CRC16/Modbus(\"123456789\")", "37 4B", modbus);

            byte[] mcrf = FrameChecksum.Create(ChecksumAlgorithm.Crc16Mcrf4xx).Compute(data, 0, data.Length);
            EqualHex("CRC16/MCRF4XX(\"123456789\")", "91 6F", mcrf);

            byte[] sample = { 0xA0, 0x03, 0x01, 0x72 };
            EqualHex("NegSum8(A0 03 01 72)", "EA", FrameChecksum.Create(ChecksumAlgorithm.NegSum8).Compute(sample, 0, 4));
            EqualHex("Sum8(A0 03 01 72)", "16", FrameChecksum.Create(ChecksumAlgorithm.Sum8).Compute(sample, 0, 4));
            EqualHex("Xor8(A0 03 01 72)", "D0", FrameChecksum.Create(ChecksumAlgorithm.Xor8).Compute(sample, 0, 4));
        }

        // ==================== 分帧 ====================

        private static void FrameParserTests()
        {
            FrameFormatSettings format = new FrameFormatSettings();
            ReaderFrameParser parser = new ReaderFrameParser(format);

            byte[] first = Hex("A0 03 01 72 EA");
            byte[] second = Hex("A0 04 01 74 10 D7");

            // 两帧粘在一起，前面还有 2 字节噪声
            parser.Append(new byte[] { 0x11, 0x22 }, 2);
            parser.Append(first, first.Length);
            parser.Append(second, second.Length);

            byte[] frame;
            True("第 1 帧", parser.TryExtractFrame(out frame) && SameBytes(frame, first));
            True("第 2 帧", parser.TryExtractFrame(out frame) && SameBytes(frame, second));
            True("没有第 3 帧", !parser.TryExtractFrame(out frame));
            True("丢弃了 2 字节噪声", parser.DiscardedBytes == 2);

            // 半帧：只喂前半截，不应出帧；补齐后出帧
            ReaderFrameParser half = new ReaderFrameParser(format);
            half.Append(first, 3);
            True("半帧不出帧", !half.TryExtractFrame(out frame));
            half.Append(new byte[] { first[3], first[4] }, 2);
            True("补齐后出帧", half.TryExtractFrame(out frame) && SameBytes(frame, first));

            // LEN 非法（声称 250 字节）时丢 1 字节重找，后面的好帧仍能取到
            ReaderFrameParser noisy = new ReaderFrameParser(format);
            noisy.Append(new byte[] { 0xA0, 0x00, 0x01 }, 3);
            noisy.Append(first, first.Length);
            True("LEN 非法后仍能重同步", noisy.TryExtractFrame(out frame) && SameBytes(frame, first));
        }

        // ==================== 标签应答 ====================

        private static void TagReplyTests()
        {
            FrameFormatSettings format = new FrameFormatSettings();
            TagReplyFormat tag = new TagReplyFormat();

            // FreqAnt=01（天线 1）PC=3000（EPC 12 字节）EPC=E20034120133FE0001533435 RSSI=4F（-50 dBm）
            byte[] frameBytes = Hex("A0 13 01 8B 01 30 00 E2 00 34 12 01 33 FE 00 01 53 34 35 4F 2A");
            ReaderFrame frame = ReaderFrame.Parse(frameBytes, format);

            True("帧可解析", frame != null);
            True("校验正确", frame != null && frame.VerifyChecksum(format, format.CreateChecksum()));

            InventoryReplyKind kind = TagReplyParser.Classify(frame, format, tag, 0x8B, 0x8A);
            True("识别为标签帧", kind == InventoryReplyKind.Tag);

            TagReply reply;
            string error;
            True("标签解析成功", TagReplyParser.TryParseTag(frame, tag, 0, out reply, out error));
            Equal("EPC", "E20034120133FE0001533435", reply.Epc);
            Equal("天线", "1", reply.Antenna.ToString());
            Equal("RSSI", "-50", reply.RssiDbm.ToString());

            // 结束帧：数据区 7 字节
            ReaderFrame end = ReaderFrame.Parse(
                Hex("A0 0A 01 8B 00 00 00 00 00 00 00 CA"), format);
            True("识别为结束帧",
                TagReplyParser.Classify(end, format, tag, 0x8B, 0x8A) == InventoryReplyKind.End);

            // 普通命令应答（设天线成功）
            ReaderFrame ack = ReaderFrame.Parse(Hex("A0 04 01 74 10 D7"), format);
            True("普通应答不是盘存帧",
                TagReplyParser.Classify(ack, format, tag, 0x8B, 0x8A) == InventoryReplyKind.NotInventory);
            True("成功状态码 0x10", ack.IsSuccess(format));
            True("应答命令字与请求相同", ack.IsReplyTo(0x74, format));
        }

        // ==================== 载体号 ====================

        private static void CarrierTests()
        {
            // 十六进制转 ASCII，整串当载体号：30 32 34 34 = "0244"
            BusinessSettings ascii = new BusinessSettings();
            ascii.EpcDecode = EpcDecodeMode.HexToAscii.ToString();
            ascii.EpcExtract = EpcExtractMode.Whole.ToString();
            Equal("ASCII 解码", "0244", ParseCarrier(ascii, "30323434"));

            // 取末 4 位（十六进制文本，不解码）
            BusinessSettings last4 = new BusinessSettings();
            last4.EpcDecode = EpcDecodeMode.None.ToString();
            last4.EpcExtract = EpcExtractMode.LastN.ToString();
            last4.CarrierLastN = 4;
            Equal("末 4 位", "3435", ParseCarrier(last4, "E20034120133FE0001533435"));

            // 正则 + 补零
            BusinessSettings regex = new BusinessSettings();
            regex.EpcDecode = EpcDecodeMode.None.ToString();
            regex.EpcParseRegex = @"^(?<carrier>\d+)$";
            regex.CarrierPadWidth = 4;
            Equal("正则 + 补零", "0244", ParseCarrier(regex, "244"));

            // 默认规则（整串透传）必须任何标签都解析得出，不能静默丢弃。
            // 换线用整串 hex 透传时载体号就是 24 个字符，必须同步把「载体号最大位数」关掉（0），
            // 否则会被本线出厂口径（默认 8）当成长串丢弃。
            BusinessSettings pass = new BusinessSettings();
            pass.EpcDecode = EpcDecodeMode.None.ToString();
            pass.CarrierMaxLength = 0;
            Equal("默认整串透传", "E20034120133FE0001533435", ParseCarrier(pass, "E20034120133FE0001533435"));

            // 本线口径：24 字节 EPC 的前 12 字节是大端序列号，转十进制即盘子号。
            // 现场计算器核对：0x751 = 1873（X1873），0x752 = 1874（X1874）。
            BusinessSettings ptm = new BusinessSettings();
            Equal("前 12 字节转十进制 1873", "1873", ParseCarrier(ptm, "000000000000000000000751E280117120000062E9FA09B1"));
            Equal("前 12 字节转十进制 1874", "1874", ParseCarrier(ptm, "000000000000000000000752E280117120000062E9FA09B1"));

            // 0 = 整串（老口径 / 短标签），不能因为新增截断把整串解析弄坏
            // 整串十进制是 29 位，同样按换线口径关掉本线的最大位数闸门
            BusinessSettings wholeDecimal = new BusinessSettings();
            wholeDecimal.CarrierDecimalBytes = 0;
            wholeDecimal.CarrierMaxLength = 0;
            Equal("整串转十进制", "69943858114809180173949416501", ParseCarrier(wholeDecimal, "E20034120133FE0001533435"));

            // 端到端：真实 24 字节 EPC → 载体号 1873 → 上报报文 @X1873&0004:OK
            // （现场计算器核对：HEX 751 = DEC 1873；0x752 = 1874 对应另一盘）
            string realCarrier = ParseCarrier(new BusinessSettings(), "000000000000000000000751E280117120000062E9FA09B1");
            Equal("端到端载体号", "1873", realCarrier);
            ReadRecord realRecord = new ReadRecord();
            realRecord.CarrierId = realCarrier;
            realRecord.StationId = "0004";
            Equal("端到端上报报文", "@X1873&0004:OK",
                MesMessageCodec.BuildUpText(realRecord, new MesSettings(), 1));

            // 批量补零：不足 4 位左补零（客户口径 28 → 0028），5 位不截断
            string padCarrier = ParseCarrier(new BusinessSettings(), "00000000000000000000001CE280117120000062E9FA09B1");
            Equal("前端补零到 4 位", "0028", padCarrier);
            ReadRecord padRecord = new ReadRecord();
            padRecord.CarrierId = padCarrier;
            padRecord.StationId = "4106_1";
            Equal("端到端出工位报文", "@X0028&4106_1:OK",
                MesMessageCodec.BuildUpText(padRecord, new MesSettings(), 1));

            // 过滤：信号门限 / 忽略前缀
            BusinessSettings filterCfg = new BusinessSettings();
            filterCfg.RssiMinDbm = -70;
            TagFilter filter = new TagFilter(filterCfg);
            True("弱信号被过滤", filter.Reject("E200", -80) != null);
            True("强信号通过", filter.Reject("E200", -50) == null);

            BusinessSettings ignoreCfg = new BusinessSettings();
            ignoreCfg.EpcIgnorePrefixes = "E1;0xAA";
            TagFilter ignore = new TagFilter(ignoreCfg);
            True("忽略前缀命中", ignore.Reject("AA11", TagReply.RssiUnknown) != null);
            True("忽略前缀未命中", ignore.Reject("BB11", TagReply.RssiUnknown) == null);

            // 载体号最大位数闸门（2026-12-19 现场日志）：ASCII 文本标签 "CUX_PMES041M"
            // （43 55 58 5F 50 4D 45 53 30 34 31 4D）按「前 12 字节转十进制」会变成 29 位大数，
            // 不是本线 4 位盘子号，必须判为非本线标签丢弃，不能当载体号上报。
            BusinessSettings maxLen = new BusinessSettings();
            string longCarrier, longReject;
            bool longOk = new CarrierParser(maxLen).TryParse("4355585F504D45533034314D", out longCarrier, out longReject);
            True("超长载体号被拦下", !longOk && longReject != null);
            Equal("超长载体号仍给出原值（试算页要显示）", "20838671679174899935430848845", longCarrier);

            // 另一个现场标签 "*PTM_NWLE001" → 29 位
            string textCarrier, textReject;
            bool textOk = new CarrierParser(maxLen).TryParse("2A50544D5F4E574C45303031", out textCarrier, out textReject);
            True("文本标签被拦下", !textOk && textReject != null);

            // 0 = 不限制：换线载体号本来就超 8 位时关掉这道闸门
            BusinessSettings unlimited = new BusinessSettings();
            unlimited.CarrierMaxLength = 0;
            string allowedCarrier, ignoredReject;
            True("0 = 不限制时放行",
                new CarrierParser(unlimited).TryParse("4355585F504D45533034314D", out allowedCarrier, out ignoredReject));
            Equal("不限制时原样输出", "20838671679174899935430848845", allowedCarrier);

            // 正常 4 位盘子号在默认上限 8 下不受影响
            True("正常 4 位载体号通过上限", ParseCarrier(maxLen, "000000000000000000000751E280117120000062E9FA09B1") == "1873");
        }

        private static string ParseCarrier(BusinessSettings settings, string raw)
        {
            CarrierParser parser = new CarrierParser(settings);
            string carrier;
            return parser.TryParse(raw, out carrier) ? carrier : "<解析失败>";
        }

        // ==================== MES ====================

        private static void MesTests()
        {
            MesSettings mes = new MesSettings();

            ReadRecord record = new ReadRecord();
            record.CarrierId = "1351";
            record.StationId = "0003";
            record.ReadAt = new DateTime(2026, 12, 7, 10, 15, 31);

            Equal("首发报文", "@X1351&0003:OK", MesMessageCodec.BuildUpText(record, mes, 1));

            record.ResendCount = 1;
            Equal("重发报文（默认不加工位号后缀）", "@X1351&0003:OK",
                MesMessageCodec.BuildUpText(record, mes, 2));

            // 应答判定：回显核对（默认按载体 + 工位）
            record.ResendCount = 0;
            MesReply ok = MesMessageCodec.ClassifyReply("REC@X1351&0003:OK", mes, record);
            True("REC 判定为成功", ok != null && ok.Result == MesResult.Rec);

            MesReply err = MesMessageCodec.ClassifyReply("ERR@X1351&0003:OK", mes, record);
            True("ERR 判定为失败", err != null && err.Result == MesResult.Err);

            MesReply other = MesMessageCodec.ClassifyReply("REC@X9999&0003:OK", mes, record);
            True("别的载体的应答被忽略", other == null);

            // 出工位号带 _1（新口径：同站第 2 个读点为出站读点，_1 是工位号的一部分）
            record.StationId = "4101_1";
            Equal("出工位报文", "@X1351&4101_1:OK", MesMessageCodec.BuildUpText(record, mes, 3));
            MesReply outOk = MesMessageCodec.ClassifyReply("REC@X1351&4101_1:OK", mes, record);
            True("出工位回显命中", outOk != null && outOk.Result == MesResult.Rec);

            MesReply echoOut = MesMessageCodec.ParseEcho("REC@X1351&4101_1:OK");
            True("回显解析保留 _1", echoOut != null && echoOut.StationId == "4101_1");

            record.StationId = "4101";
            MesReply prefixClash = MesMessageCodec.ClassifyReply("REC@X1351&4101_1:OK", mes, record);
            True("4101_1 的应答不误认成 4101", prefixClash == null);
            record.StationId = "0003";

            // 默认工位号格式：4 位数字，允许出站 _n 后缀
            BusinessSettings biz = new BusinessSettings();
            True("工位号 4101 通过", biz.IsValidStationId("4101"));
            True("出站工位号 4101_1 通过", biz.IsValidStationId("4101_1"));
            True("工位号 4101_1_1 被拒", !biz.IsValidStationId("4101_1_1"));

            // 按流水号核对
            MesSettings seq = new MesSettings();
            seq.EchoMode = EchoMode.Sequence.ToString();
            record.Sequence = 42;
            True("流水号命中",
                MesMessageCodec.ClassifyReply("REC 000042", seq, record) != null);
            True("流水号不符",
                MesMessageCodec.ClassifyReply("REC 000043", seq, record) == null);

            // 模板转义与行结束符
            MesSettings custom = new MesSettings();
            custom.MessageTemplate = "{carrier}|{station}|{direction}\\r\\n";
            record.Direction = ReadDirection.Out;
            Equal("模板转义", "1351|0003|OUT\r\n", MesMessageCodec.BuildUpText(record, custom, 1));

            Equal("行结束符显示", "\\r\\n", TextTemplate.LineEndingToDisplay("\r\n"));
            Equal("真实控制字符行结束符", "\r\n", TextTemplate.ResolveLineEnding("\r\n", ""));
            Equal("字面转义行结束符", "\r\n", TextTemplate.ResolveLineEnding("\\r\\n", ""));
            Equal("HEX 行结束符", "\u0003", TextTemplate.ResolveLineEnding("HEX:03", ""));

            // 默认口径（2026-12-21 旧线抓包实测）：业务帧 / ALIVE 都不带换行，约每秒一条 ALIVE，
            // 收到 ERR 后到下一条出队至少间隔 1 秒（避免毫秒级清空积压队列形成发送风暴）。
            True("默认行结束符为空（不带换行）", string.IsNullOrEmpty(mes.LineEnding));
            True("默认开启保活", mes.AliveEnabled && mes.AliveIntervalMs == 1000 && mes.AliveText == "ALIVE");
            True("默认 ERR 节流 1 秒", mes.ErrThrottleMs == 1000);

            // 发送行：默认不追加换行；显式配置了换行符才补，已带不重复、留空不补
            MesSettings lineMes = new MesSettings();
            Equal("默认发送不追加换行", "@X1351&0003:OK",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
            Equal("默认模式已带 CRLF 不重复", "@X1351&0003:OK\r\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK\r\n", lineMes));
            lineMes.LineEnding = "\\n";
            Equal("自定义发送行结束符 LF", "@X1351&0003:OK\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
            lineMes.LineEnding = "\\r\\n";
            Equal("显式 CRLF 追加", "@X1351&0003:OK\r\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
            lineMes.LineEnding = "";
            Equal("行结束符留空不补", "@X1351&0003:OK",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));

            // ---- 无换行下行分帧（旧线 12-21 抓包：ERR 回包无换行、短于 19 字节补空格；欢迎语粘连）----
            string paddedErr = "ERR@X1871&0013:OK".PadRight(MesMessageCodec.LegacyReplyWidth, ' ');
            Equal("19 字节填充样本长度", "19", paddedErr.Length.ToString());

            List<byte> buf = new List<byte>(Encoding.ASCII.GetBytes(paddedErr));
            List<string> cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("19 字节空格填充 ERR 立刻切出",
                cut.Count == 1 && cut[0] == "ERR@X1871&0013:OK" && buf.Count == 0);

            // 粘包：上一条 REC（17 字节）紧跟下一条 19 字节填充 ERR，按下一条 REC/ERR 头切开
            string twoFrames = "REC@X1351&0003:OK" + paddedErr;
            buf = new List<byte>(Encoding.ASCII.GetBytes(twoFrames));
            cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("无换行粘包按 REC/ERR 头切开",
                cut.Count == 2 && cut[0] == "REC@X1351&0003:OK" && cut[1] == "ERR@X1871&0013:OK"
                && buf.Count == 0);

            // 欢迎语粘连首条 ERR（12-21 日志实测 Connect Success!ERR@X1872&0016:OK）
            buf = new List<byte>(Encoding.ASCII.GetBytes("Connect Success!" + paddedErr));
            cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("欢迎语粘连 ERR 被剥离",
                cut.Count == 1 && cut[0] == "ERR@X1871&0013:OK" && buf.Count == 0);

            MesReply gluedPeek = MesMessageCodec.PeekReply("Connect Success!ERR@X1872&0016:OK", mes);
            True("PeekReply 剥欢迎语后判 ERR",
                gluedPeek != null && gluedPeek.Result == MesResult.Err
                && gluedPeek.CarrierId == "1872" && gluedPeek.StationId == "0016")
                ;
            True("粘连欢迎语的 RawText 不含欢迎语",
                gluedPeek != null && gluedPeek.RawText == "ERR@X1872&0016:OK");

            // 只有欢迎语前缀半截：非 flush 等后续，不提前吐垃圾
            buf = new List<byte>(Encoding.ASCII.GetBytes("Connect Succ"));
            cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("欢迎语半截先等待", cut.Count == 0 && buf.Count == 12);

            // 静默冲刷：无填充短应答（旧线部分时段 17 字节无填充）等静默边界再吐出
            buf = new List<byte>(Encoding.ASCII.GetBytes("REC@X1351&0003:OK"));
            cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("无填充短应答先等待静默", cut.Count == 0 && buf.Count == 17);
            cut = MesMessageCodec.FlushPending(buf, Encoding.ASCII);
            True("静默冲刷吐出无填充短应答",
                cut.Count == 1 && cut[0] == "REC@X1351&0003:OK" && buf.Count == 0);

            // 兼容带 CRLF 的回包时段（服务端某些时段按行回）
            buf = new List<byte>(Encoding.ASCII.GetBytes("REC@X1351&0003:OK\r\n"));
            cut = MesMessageCodec.ExtractLines(buf, "", Encoding.ASCII);
            True("无换行模式兼容带 CRLF 回包",
                cut.Count == 1 && cut[0] == "REC@X1351&0003:OK" && buf.Count == 0);

            // 显式配置换行符仍走按行切分
            buf = new List<byte>(Encoding.ASCII.GetBytes("INFO\r\nREC@X1351&0003:OK\r\n"));
            cut = MesMessageCodec.ExtractLines(buf, "\r\n", Encoding.ASCII);
            True("显式 CRLF 配置按行切分",
                cut.Count == 2 && cut[0] == "INFO" && cut[1] == "REC@X1351&0003:OK" && buf.Count == 0);
        }

        // ==================== MES 自测 ====================

        private static void MesSelfTestTests()
        {
            // ---- 组装口径：与生产 SendLine 一致（默认不带换行）----
            MesSelfTestOptions options = new MesSelfTestOptions();
            options.Host = "127.0.0.1";
            options.Port = 6001;
            options.MessageText = "@X1351&0003:OK";

            Equal("自测默认行结束符为空", "", MesSelfTest.ResolveLineEndingText(options));
            Equal("自测发送文本默认不带换行", "@X1351&0003:OK", MesSelfTest.BuildPayloadText(options));
            byte[] defaultPayload = MesSelfTest.BuildPayloadBytes(options);
            True("自测发送字节末尾无 CR/LF",
                defaultPayload.Length == Encoding.ASCII.GetByteCount("@X1351&0003:OK")
                && defaultPayload[defaultPayload.Length - 2] != 0x0D
                && defaultPayload[defaultPayload.Length - 1] != 0x0A);
            Equal("空行结束符说明", "无（不带换行）", MesSelfTest.DescribeEnding(""));

            options.LineEndingText = "\\r\\n";
            Equal("自测发送文本 CRLF", "@X1351&0003:OK\r\n", MesSelfTest.BuildPayloadText(options));
            Equal("自测发送 HEX 末尾 0D 0A", "0D 0A", LastTwoBytesHex(MesSelfTest.BuildPayloadBytes(options)));
            Equal("行结束符说明", "\\r\\n（0D 0A）", MesSelfTest.DescribeEnding(MesSelfTest.ResolveLineEndingText(options)));

            options.LineEndingText = "\\n";
            Equal("自测发送文本 LF", "@X1351&0003:OK\n", MesSelfTest.BuildPayloadText(options));
            options.LineEndingText = "";
            Equal("自测发送文本不带换行", "@X1351&0003:OK", MesSelfTest.BuildPayloadText(options));

            // ---- 本地回环：默认通过（默认无换行不再报“需注意”）；发送字节与预期一致 ----
            MesSelfTestResult loopOk = MesSelfTest.RunLoopback(options);
            True("回环默认通过", loopOk.Success && loopOk.Tag == MesSelfTest.TagLoopbackOk
                                 && loopOk.Level == MesSelfTestLevel.Pass);
            True("回环步骤数 5", loopOk.Steps.Count == 5);
            True("回环发送字节与预期一致", SameBytes(loopOk.SentBytes, MesSelfTest.BuildPayloadBytes(options)));

            // 显式带 CRLF：回环同样通过
            MesSelfTestOptions crlfOptions = Clone(options);
            crlfOptions.LineEndingText = "\\r\\n";
            True("回环带 CRLF 通过", MesSelfTest.RunLoopback(crlfOptions).Success);

            // 回环不依赖目标 IP / 端口（连不上 MES 时也能先自证本机）
            MesSelfTestOptions noTarget = Clone(options);
            noTarget.Host = "";
            noTarget.Port = 0;
            True("回环不校验目标 IP / 端口",
                MesSelfTest.RunLoopback(noTarget).Tag == MesSelfTest.TagLoopbackOk);

            // 回环应答由配置的成功 / 失败关键字决定
            MesSelfTestOptions customKw = Clone(options);
            customKw.SuccessKeywords = "ACK";
            customKw.FailureKeywords = "NAK";
            True("回环尊重自定义成功关键字",
                MesSelfTest.RunLoopback(customKw).Success);

            MesSelfTestOptions emptyKw = Clone(options);
            emptyKw.SuccessKeywords = "";
            True("回环成功关键字留空按有应答即成功",
                MesSelfTest.RunLoopback(emptyKw).Success);

            // 关键字冲突：失败关键字盖住成功关键字时不能假装通过
            MesSelfTestOptions clashKw = Clone(options);
            clashKw.SuccessKeywords = "OK";
            clashKw.FailureKeywords = "OK";
            MesSelfTestResult loopClash = MesSelfTest.RunLoopback(clashKw);
            True("回环关键字冲突判失败", !loopClash.Success && loopClash.Tag == MesSelfTest.TagLoopbackFailed);

            // ---- 参数校验：发真 MES 前拦住明显错误 ----
            MesSelfTestOptions badHost = Clone(options);
            badHost.Host = "";
            MesSelfTestResult badHostResult = MesSelfTest.Run(badHost);
            True("目标 IP 为空判参数有误", badHostResult.Tag == MesSelfTest.TagInvalidInput
                                         && badHostResult.Level == MesSelfTestLevel.Fail);

            MesSelfTestOptions badMessage = Clone(options);
            badMessage.MessageText = "  ";
            True("测试报文为空判参数有误",
                MesSelfTest.Run(badMessage).Tag == MesSelfTest.TagInvalidInput);

            // ---- 假 MES 服务器：成功 / 多行 / 失败 / 未知 / 一发送即断开 / 不回包 / 连不上 ----
            Thread serverThread;

            int port = StartFakeMes("REC@X1351&0003:OK\r\n", true, out serverThread);
            MesSelfTestResult replyOk = MesSelfTest.Run(LocalOptions(port));
            serverThread.Join(3000);
            True("成功应答判通过", replyOk.Success && replyOk.Tag == MesSelfTest.TagReplyOk
                                   && replyOk.Level == MesSelfTestLevel.Pass);
            Equal("成功应答原文", "REC@X1351&0003:OK\r\n", replyOk.ReceivedText);

            port = StartFakeMes("INFO ...\r\nREC@X1351&0003:OK\r\n", true, out serverThread);
            MesSelfTestResult multiLine = MesSelfTest.Run(LocalOptions(port));
            serverThread.Join(3000);
            True("多行回包命中其中一行即通过", multiLine.Success && multiLine.Tag == MesSelfTest.TagReplyOk);

            port = StartFakeMes("ERR@X1351&0003:BAD\r\n", true, out serverThread);
            MesSelfTestResult replyErr = MesSelfTest.Run(LocalOptions(port));
            serverThread.Join(3000);
            True("失败关键字应答判失败", !replyErr.Success && replyErr.Tag == MesSelfTest.TagReplyErr
                                          && replyErr.Level == MesSelfTestLevel.Fail);

            port = StartFakeMes("HELLO\r\n", true, out serverThread);
            MesSelfTestResult replyUnknown = MesSelfTest.Run(LocalOptions(port));
            serverThread.Join(3000);
            True("未知应答判注意", !replyUnknown.Success && replyUnknown.Tag == MesSelfTest.TagReplyUnknown
                                   && replyUnknown.Level == MesSelfTestLevel.Warn);

            // 复现现场：连接能建立，一发送服务器就断开且 0 回包
            port = StartFakeMes(null, true, out serverThread);
            MesSelfTestResult closed = MesSelfTest.Run(LocalOptions(port));
            serverThread.Join(3000);
            True("一发送即被断开无回包", !closed.Success && closed.Tag == MesSelfTest.TagClosedNoReply
                                          && closed.Level == MesSelfTestLevel.Fail
                                          && closed.ReceivedBytes.Length == 0);

            port = StartFakeMes(null, false, out serverThread);
            MesSelfTestOptions slow = LocalOptions(port);
            slow.ReplyTimeoutMs = 300;
            MesSelfTestResult timeout = MesSelfTest.Run(slow);
            serverThread.Join(3000);
            True("不回包判超时", !timeout.Success && timeout.Tag == MesSelfTest.TagTimeoutNoReply);

            int deadPort = ReserveFreePort();
            MesSelfTestOptions dead = LocalOptions(deadPort);
            dead.ConnectTimeoutMs = 500;
            dead.ReplyTimeoutMs = 500;
            MesSelfTestResult connectFailed = MesSelfTest.Run(dead);
            True("连不上判连接失败", !connectFailed.Success && connectFailed.Tag == MesSelfTest.TagConnectFailed
                                      && connectFailed.Level == MesSelfTestLevel.Fail);
        }

        // ==================== MES 报文对照诊断探针 ====================

        private static void MesProbeTests()
        {
            List<MesProbeVariant> variants = MesProbeRunner.BuildDefaultVariants("1871", "4101", "");
            True("默认变体 7 组（对照组 + 6 种格式）", variants.Count == 7
                                                      && variants[0].Key == MesProbeRunner.KeyControl
                                                      && variants[1].Payload.Length > 0);
            Equal("第 1 组与生产报文一致（默认无换行）", "@X1871&4101:OK",
                Encoding.ASCII.GetString(variants[1].Payload));
            Equal("第 2 组按基础站号加 _1", "@X1871&4101_1:OK",
                Encoding.ASCII.GetString(variants[2].Payload));
            Equal("第 3 组客户确认新原例", "@X0028&4106_1:OK",
                Encoding.ASCII.GetString(variants[3].Payload));
            Equal("第 5 组不带行结束符", "@X1871&4101:OK",
                Encoding.ASCII.GetString(variants[5].Payload));
            List<MesProbeVariant> crlfVariants = MesProbeRunner.BuildDefaultVariants("1871", "4101", "\r\n");
            Equal("显式 CRLF 时第 1 组带换行", "@X1871&4101:OK\r\n",
                Encoding.ASCII.GetString(crlfVariants[1].Payload));

            // station 本身已带 _1：第 2 组仍只能得到合法的 4101_1，不能拼出 4101_1_1
            List<MesProbeVariant> suffixedVariants = MesProbeRunner.BuildDefaultVariants("1871", "4101_1", "");
            Equal("已带 _1 时第 2 组不重复拼后缀", "@X1871&4101_1:OK",
                Encoding.ASCII.GetString(suffixedVariants[2].Payload));

            // ---- 真发送成功才置 Sent；对照组只连接不发 ----
            Thread serverThread;
            int port = StartFakeMes("REC\r\n", true, out serverThread);
            MesProbeResult sent = MesProbeRunner.RunOne("127.0.0.1", port, variants[1], 2000, 1500);
            serverThread.Join(3000);
            True("发送并收到回包", sent.Sent && sent.Outcome == MesProbeOutcome.ReplyReceived);
            True("回包原文包含 REC", sent.ReceivedText != null && sent.ReceivedText.Contains("REC"));

            port = StartFakeMes(null, false, out serverThread);
            MesProbeResult control = MesProbeRunner.RunOne("127.0.0.1", port, variants[0], 2000, 400);
            True("对照组只连接不发（Sent=false 且无回包）",
                !control.Sent && control.Outcome == MesProbeOutcome.Timeout
                && (control.ReceivedBytes == null || control.ReceivedBytes.Length == 0));

            // ---- 对照组失败：后面全部 Skipped，且不得标成已发送（2026-12-18 假抓包回归） ----
            int deadPort = ReserveFreePort();
            int stepCount = 0;
            List<MesProbeResult> runAll = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                stepCount = 0;
                // ReserveFreePort 拿到的端口可能被瞬时占用，换一个端口重试
                runAll = MesProbeRunner.RunAll("127.0.0.1", deadPort, variants,
                    500, 300, delegate { stepCount++; });
                if (runAll.Count > 0 && runAll[0].Outcome == MesProbeOutcome.ConnectFailed) break;
                deadPort = ReserveFreePort();
            }

            True("对照组连不上", runAll.Count == 7 && runAll[0].Outcome == MesProbeOutcome.ConnectFailed);
            True("对照组失败后其余组全部 Skipped",
                runAll[1].Outcome == MesProbeOutcome.Skipped
                && runAll[6].Outcome == MesProbeOutcome.Skipped);
            bool anySent = false;
            for (int i = 0; i < runAll.Count; i++) if (runAll[i].Sent) anySent = true;
            True("短路整轮没有任何一组标记已发送", !anySent);
            True("短路时仍逐组回调（界面行能补齐）", stepCount == 7);

            // 对照组 RST 的结论口径：检验新文案不再断言"端口不接受本机连接"
            List<MesProbeResult> rstResults = new List<MesProbeResult>();
            rstResults.Add(new MesProbeResult
            {
                Key = MesProbeRunner.KeyControl,
                Outcome = MesProbeOutcome.ClosedRst,
                Detail = "连接被重置（RST / 10054），零字节"
            });
            for (int i = 1; i < variants.Count; i++)
            {
                rstResults.Add(new MesProbeResult
                {
                    Key = variants[i].Key,
                    Outcome = MesProbeOutcome.Skipped,
                    Detail = "对照组已证明链路不通，跳过（不必再打）"
                });
            }

            string tone, nextAction;
            string conclusion = MesProbeRunner.BuildConclusion(rstResults, out tone, out nextAction);
            True("对照组 RST 结论不再断言端口不接受本机连接",
                tone == "Ng" && !conclusion.Contains("不接受本机连接")
                && (conclusion.Contains("单连接") || nextAction.Contains("单连接")));
        }

        // ==================== 调试助手：手动上报 + 角色权限 ====================

        /// <summary>
        /// 手动上报（现场输入载体号 + 工位号直接发给 MES）与角色权限口径。
        ///
        /// <para>
        /// 【为什么这些要进 golden】手动上报是现场排障的主力入口：
        /// 组帧一旦走偏（模板取错、工位号被裁掉 _1、空值没拦住），
        /// 现场就会拿着"假失败"去找 MES 工程师；必须有不依赖真机的断言锁住。
        /// </para>
        /// </summary>
        private static void ManualReportTests()
        {
            // ---- 1. 组帧走生产同一套模板 ----
            MesSettings mes = new MesSettings();
            string body, error;

            True("手动上报默认模板组帧",
                MesSelfTest.TryBuildManualReportBody("0028", "4101", mes, 1, out body, out error)
                && body == "@X0028&4101:OK");

            // 出站工位号必须原样保留 _1（不是重发后缀，不能裁）
            True("手动上报保留出站 _1 后缀",
                MesSelfTest.TryBuildManualReportBody("0028", "4106_1", mes, 1, out body, out error)
                && body == "@X0028&4106_1:OK");

            // 前导零载体号不能丢（0028 不能变成 28）
            True("手动上报保留载体号前导零",
                MesSelfTest.TryBuildManualReportBody("0028", "4101", mes, 1, out body, out error)
                && body.Contains("X0028") && !body.Contains("X28&"));

            // ---- 2. 自定义模板 + 占位符（证明没有另写一套模板） ----
            MesSettings custom = new MesSettings();
            custom.MessageTemplate = "{carrier}|{station}|{seq}";
            True("手动上报尊重自定义模板与 {seq} 占位符",
                MesSelfTest.TryBuildManualReportBody("1871", "4101", custom, 7, out body, out error)
                && body == "1871|4101|000007");

            // ---- 3. 空值必须拦住（否则会发出一条没有盘子的脏帧） ----
            True("空载体号被拦下",
                !MesSelfTest.TryBuildManualReportBody("  ", "4101", mes, 1, out body, out error)
                && error != null);
            True("空工位号被拦下",
                !MesSelfTest.TryBuildManualReportBody("0028", "", mes, 1, out body, out error)
                && error != null);

            // ---- 4. 端到端：手动组的帧发给假 MES，能收到并判定 REC ----
            MesSelfTest.TryBuildManualReportBody("0028", "4101", mes, 1, out body, out error);
            Thread serverThread;
            int port = StartFakeMes("REC@X0028&4101:OK\r\n", true, out serverThread);

            MesSelfTestOptions options = new MesSelfTestOptions();
            options.Host = "127.0.0.1";
            options.Port = port;
            options.MessageText = body;
            options.LineEndingText = MesMessageCodec.ResolveLineEnding(mes);
            options.ConnectTimeoutMs = 2000;
            options.ReplyTimeoutMs = 1500;

            MesSelfTestResult result = MesSelfTest.Run(options);
            serverThread.Join(3000);

            True("手动上报端到端：MES 回 REC 判通过",
                result != null && result.Success && result.Tag == MesSelfTest.TagReplyOk);
            True("手动上报端到端：回包原文可读",
                result != null && result.ReceivedText != null && result.ReceivedText.Contains("REC@X0028&4101:OK"));
            True("手动上报端到端：发出的就是生产报文",
                result != null && result.SentBytes != null
                && Encoding.ASCII.GetString(result.SentBytes) == "@X0028&4101:OK");

            // ---- 5. 角色权限：调试助手 dev + admin，建线工具仅 dev ----
            True("调试助手：开发者可用",
                UserRolePolicy.CanUseDiagnostics(UserRole.Developer));
            True("调试助手：管理员可用（现场排障）",
                UserRolePolicy.CanUseDiagnostics(UserRole.Admin));
            True("调试助手：普通账号不可用",
                !UserRolePolicy.CanUseDiagnostics(UserRole.User));

            True("工位映射/通用配置：仅开发者",
                UserRolePolicy.CanUseDeveloperTools(UserRole.Developer)
                && !UserRolePolicy.CanUseDeveloperTools(UserRole.Admin)
                && !UserRolePolicy.CanUseDeveloperTools(UserRole.User));
        }

        private static string LastTwoBytesHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 2) return "";
            return bytes[bytes.Length - 2].ToString("X2") + " " + bytes[bytes.Length - 1].ToString("X2");
        }

        private static MesSelfTestOptions LocalOptions(int port)
        {
            MesSelfTestOptions opt = new MesSelfTestOptions();
            opt.Host = "127.0.0.1";
            opt.Port = port;
            opt.MessageText = "@X1351&0003:OK";
            opt.ConnectTimeoutMs = 2000;
            opt.ReplyTimeoutMs = 1500;
            return opt;
        }

        private static MesSelfTestOptions Clone(MesSelfTestOptions src)
        {
            MesSelfTestOptions dst = new MesSelfTestOptions();
            dst.Host = src.Host;
            dst.Port = src.Port;
            dst.MessageText = src.MessageText;
            dst.LineEndingText = src.LineEndingText;
            dst.EncodingName = src.EncodingName;
            dst.ConnectTimeoutMs = src.ConnectTimeoutMs;
            dst.ReplyTimeoutMs = src.ReplyTimeoutMs;
            dst.SuccessKeywords = src.SuccessKeywords;
            dst.FailureKeywords = src.FailureKeywords;
            return dst;
        }

        private static int ReserveFreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>
        /// 起一个只处理一次连接的本机假 MES：读一帧 → 按参数回包/不回包 → 关闭或保持。
        /// 返回监听端口；后台线程负责收尾。
        /// </summary>
        private static int StartFakeMes(string replyText, bool closeAfter, out Thread thread)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            thread = new Thread(() =>
            {
                try
                {
                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        NetworkStream stream = client.GetStream();
                        byte[] buffer = new byte[1024];
                        try
                        {
                            stream.ReadTimeout = 2000;
                            stream.Read(buffer, 0, buffer.Length);
                        }
                        catch { }

                        if (!string.IsNullOrEmpty(replyText))
                        {
                            byte[] bytes = Encoding.ASCII.GetBytes(replyText);
                            stream.Write(bytes, 0, bytes.Length);
                            stream.Flush();
                        }

                        if (closeAfter)
                        {
                            try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                            Thread.Sleep(60);
                        }
                        else
                        {
                            Thread.Sleep(1200);
                        }
                    }
                }
                catch { }
                finally
                {
                    try { listener.Stop(); } catch { }
                }
            });
            thread.IsBackground = true;
            thread.Start();
            return port;
        }

        // ==================== MES 客户端联调（本机假 MES，长连接） ====================

        private static void MesClientBehaviorTests()
        {
            MesClientKeepAliveAndFramingTest();
            MesErrThrottleTest();
        }

        /// <summary>
        /// 保活（约每秒裸 ALIVE）+ 业务帧无换行发送 + 无换行回包分帧：
        /// 欢迎语粘连、19 字节空格填充、CRLF 兼容、无填充短应答静默冲刷。
        /// </summary>
        private static void MesClientKeepAliveAndFramingTest()
        {
            MesSettings mes = new MesSettings();
            mes.Ip = "127.0.0.1";
            mes.LineEnding = "";
            mes.AliveEnabled = true;
            mes.AliveIntervalMs = 200;      // 加速测试（生产默认 1000）
            mes.AliveText = "ALIVE";
            mes.SendTimeoutMs = 2000;

            using (LocalMesEndpoint endpoint = new LocalMesEndpoint())
            {
                mes.Port = endpoint.Port;

                string[] replies = new[]
                {
                    "Connect Success!ERR@X1351&0003:OK",           // 欢迎语粘连 + 无填充短应答
                    "ERR@X1351&0003:OK".PadRight(19, ' '),        // 19 字节空格填充
                    "REC@X1351&0003:OK\r\n",                       // 兼容带 CRLF 的回包
                    "REC@X1351&0003:OK"                            // 无填充短 REC（静默冲刷）
                };
                endpoint.ReplyBuilder = delegate (string frame, int index)
                {
                    return index < replies.Length ? replies[index] : null;
                };

                List<MesReplyEventArgs> gotReplies = new List<MesReplyEventArgs>();
                object replyLock = new object();

                using (IMesClient client = MesClientFactory.Create(mes))
                {
                    client.ReplyReceived += delegate (object s, MesReplyEventArgs e)
                    {
                        lock (replyLock) { gotReplies.Add(e); }
                    };

                    True("客户端连接成功", client.EnsureConnected());
                    True("连接后自动按间隔发送 ALIVE",
                        WaitUntil(delegate { return endpoint.AliveCount >= 1; }, 2500));

                    // 业务帧：默认不追加换行
                    True("业务帧发送成功", client.SendLine("@X1351&0003:OK"));
                    True("服务端收到首帧", WaitUntil(delegate
                    {
                        return endpoint.FrameSnapshot().Count >= 1;
                    }, 2000));
                    List<string> frames = endpoint.FrameSnapshot();
                    True("首帧为无换行 @X1351&0003:OK",
                        frames.Count >= 1 && frames[0] == "@X1351&0003:OK");

                    // 1) 欢迎语粘连 ERR：剥离欢迎语，无填充靠 200ms 静默冲刷吐出
                    True("欢迎语粘连 ERR 被分帧并判定",
                        WaitUntil(delegate { return ReplyCount(gotReplies, replyLock) >= 1; }, 2500));
                    MesReplyEventArgs first = ReplyAt(gotReplies, replyLock, 0);
                    True("首条应答剥离欢迎语", first != null && first.RawLine == "ERR@X1351&0003:OK");
                    True("首条应答判 ERR", first != null && first.Reply != null
                        && first.Reply.Result == MesResult.Err);

                    // 2) 19 字节空格填充 ERR：按定长边界立刻切出
                    True("第二帧发送成功", client.SendLine("@X1351&0003:OK"));
                    True("19 字节填充 ERR 到达",
                        WaitUntil(delegate { return ReplyCount(gotReplies, replyLock) >= 2; }, 2000));
                    MesReplyEventArgs second = ReplyAt(gotReplies, replyLock, 1);
                    True("19 字节填充 ERR 去尾空格并判 ERR", second != null
                        && second.RawLine == "ERR@X1351&0003:OK"
                        && second.Reply != null && second.Reply.Result == MesResult.Err);

                    // 3) 带 CRLF 的回包兼容
                    True("第三帧发送成功", client.SendLine("@X1351&0003:OK"));
                    True("带 CRLF 的 REC 到达",
                        WaitUntil(delegate { return ReplyCount(gotReplies, replyLock) >= 3; }, 2000));
                    MesReplyEventArgs third = ReplyAt(gotReplies, replyLock, 2);
                    True("CRLF 回包判 REC", third != null
                        && third.RawLine == "REC@X1351&0003:OK"
                        && third.Reply != null && third.Reply.Result == MesResult.Rec);

                    // 4) 无填充短 REC：静默冲刷
                    True("第四帧发送成功", client.SendLine("@X1351&0003:OK"));
                    True("无填充短 REC 静默冲刷到达",
                        WaitUntil(delegate { return ReplyCount(gotReplies, replyLock) >= 4; }, 2500));
                    MesReplyEventArgs fourth = ReplyAt(gotReplies, replyLock, 3);
                    True("无填充短 REC 判 REC", fourth != null
                        && fourth.RawLine == "REC@X1351&0003:OK"
                        && fourth.Reply != null && fourth.Reply.Result == MesResult.Rec);

                    // 客户端全程收到自己发出的字节不含 CR/LF（ALIVE 与业务帧都不带换行）
                    byte[] raw = endpoint.RawSnapshot();
                    bool hasCrLf = false;
                    for (int i = 0; i < raw.Length; i++)
                    {
                        if (raw[i] == 0x0D || raw[i] == 0x0A) { hasCrLf = true; break; }
                    }
                    True("客户端发出的字节全程无 CR/LF", raw.Length > 0 && !hasCrLf);

                    // 保活持续发送（连接已维持约 1 秒，至少应发过 3 次）
                    True("保活按间隔持续发送",
                        WaitUntil(delegate { return endpoint.AliveCount >= 3; }, 2500));
                }
            }
        }

        /// <summary>
        /// ERR 节流：RetryOnReject=false 时调度器出队后必须等 ErrThrottleMs 再发下一条，
        /// 防止毫秒级清空积压队列形成发送风暴（12-21 现场断开诱因）。
        /// </summary>
        private static void MesErrThrottleTest()
        {
            string dir = Path.Combine(Path.GetTempPath(), "rfidpostpro-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            IMesClient client = null;
            ResendScheduler scheduler = null;
            PendingQueue queue = null;

            try
            {
                using (LocalMesEndpoint endpoint = new LocalMesEndpoint())
                {
                    endpoint.ReplyBuilder = delegate (string frame, int index)
                    {
                        // 回显各自记录的载体 / 工位，19 字节空格填充（立即切出）
                        return ("ERR" + frame).PadRight(19, ' ');
                    };

                    MesSettings mesCfg = new MesSettings();
                    mesCfg.Ip = "127.0.0.1";
                    mesCfg.Port = endpoint.Port;
                    mesCfg.LineEnding = "";
                    mesCfg.AliveEnabled = false;
                    mesCfg.ErrThrottleMs = 700;
                    mesCfg.SendTimeoutMs = 2000;

                    queue = new PendingQueue(100, Path.Combine(dir, "pending.json"), 0);
                    BusinessSettings biz = new BusinessSettings();
                    biz.RetryOnReject = false;
                    biz.EnableResend = true;

                    ReadRecord r1 = new ReadRecord { Id = 1, CarrierId = "1351", StationId = "0003" };
                    ReadRecord r2 = new ReadRecord { Id = 2, CarrierId = "1352", StationId = "0004" };

                    client = MesClientFactory.Create(mesCfg);
                    scheduler = new ResendScheduler(client, queue, biz, mesCfg, delegate { return 1L; });
                    scheduler.Start();

                    queue.Enqueue(r1);
                    queue.Enqueue(r2);
                    scheduler.NotifyEnqueued();

                    True("两条 ERR 在节流下仍能处理完",
                        WaitUntil(delegate { return queue.Count == 0; }, 8000));

                    List<long> times = endpoint.FrameTimeSnapshot();
                    True("两条上报各发一次", times.Count == 2);
                    long gap = times.Count == 2 ? times[1] - times[0] : -1;
                    True("ERR 后到下一条发送间隔 ≥ 500ms（配置 700ms）", gap >= 500);
                    True("两条记录均判 Rejected",
                        r1.Status == ReadStatus.Rejected && r1.MesResult == MesResult.Err
                        && r2.Status == ReadStatus.Rejected && r2.MesResult == MesResult.Err);
                }
            }
            finally
            {
                if (scheduler != null) { try { scheduler.Dispose(); } catch { } }
                if (client != null) { try { client.Dispose(); } catch { } }
                if (queue != null) { try { queue.Dispose(); } catch { } }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static bool WaitUntil(Func<bool> condition, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                bool ok = false;
                try { ok = condition(); } catch { }
                if (ok) return true;
                Thread.Sleep(20);
            }
            return false;
        }

        private static int ReplyCount(List<MesReplyEventArgs> replies, object gate)
        {
            lock (gate) { return replies.Count; }
        }

        private static MesReplyEventArgs ReplyAt(List<MesReplyEventArgs> replies, object gate, int index)
        {
            lock (gate) { return index < replies.Count ? replies[index] : null; }
        }

        /// <summary>
        /// 本机假 MES 端点（长连接）：复用生产字节流口径解析裸 ALIVE 与无换行业务帧，
        /// 按 <see cref="ReplyBuilder"/> 回包；记录客户端发来的原始字节与各业务帧到达时间。
        /// </summary>
        private sealed class LocalMesEndpoint : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly object _lock = new object();
            private readonly List<string> _frames = new List<string>();
            private readonly List<long> _frameTimes = new List<long>();
            private readonly List<byte> _raw = new List<byte>();
            private volatile bool _stopped;
            private NetworkStream _stream;

            public int Port { get; private set; }
            public volatile int AliveCount;
            public Func<string, int, string> ReplyBuilder;

            public LocalMesEndpoint()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(Serve);
                _thread.IsBackground = true;
                _thread.Start();
            }

            public List<string> FrameSnapshot()
            {
                lock (_lock) { return new List<string>(_frames); }
            }

            public List<long> FrameTimeSnapshot()
            {
                lock (_lock) { return new List<long>(_frameTimes); }
            }

            public byte[] RawSnapshot()
            {
                lock (_lock) { return _raw.ToArray(); }
            }

            private void Serve()
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    using (client)
                    using (NetworkStream stream = client.GetStream())
                    {
                        _stream = stream;
                        byte[] chunk = new byte[1024];
                        List<byte> buffer = new List<byte>();

                        while (!_stopped)
                        {
                            int n;
                            try { n = stream.Read(chunk, 0, chunk.Length); }
                            catch { break; }
                            if (n <= 0) break;

                            lock (_lock)
                            {
                                for (int i = 0; i < n; i++) _raw.Add(chunk[i]);
                            }
                            for (int i = 0; i < n; i++) buffer.Add(chunk[i]);

                            while (true)
                            {
                                while (buffer.Count > 0 && IsAsciiSpace(buffer[0])) buffer.RemoveAt(0);
                                if (buffer.Count == 0) break;

                                if (StartsWithAscii(buffer, "ALIVE"))
                                {
                                    buffer.RemoveRange(0, 5);
                                    AliveCount++;
                                    continue;
                                }

                                string text = Encoding.ASCII.GetString(buffer.ToArray());
                                if (!text.StartsWith("@X", StringComparison.Ordinal)) break;

                                int ok = text.IndexOf(":OK", StringComparison.Ordinal);
                                if (ok < 0) break;

                                int end = ok + 3;
                                string frame = text.Substring(0, end);
                                buffer.RemoveRange(0, end);

                                int index;
                                lock (_lock)
                                {
                                    index = _frames.Count;
                                    _frames.Add(frame);
                                    _frameTimes.Add(_clock.ElapsedMilliseconds);
                                }

                                string reply = null;
                                try { reply = ReplyBuilder == null ? null : ReplyBuilder(frame, index); }
                                catch { }

                                if (!string.IsNullOrEmpty(reply))
                                {
                                    byte[] bytes = Encoding.ASCII.GetBytes(reply);
                                    try
                                    {
                                        stream.Write(bytes, 0, bytes.Length);
                                        stream.Flush();
                                    }
                                    catch { }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    try { if (client != null) client.Close(); } catch { }
                }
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

            public void Dispose()
            {
                _stopped = true;
                try { if (_stream != null) _stream.Close(); } catch { }
                try { _listener.Stop(); } catch { }
                try { _thread.Join(1000); } catch { }
            }
        }

        // ==================== 运行日志（十进制） ====================

        private static void OperationLogTests()
        {
            ReadRecord r = new ReadRecord();
            r.CarrierId = "0028";
            r.StationId = "4106_1";
            r.ReaderName = "设备一";
            r.Antenna = 3;

            Equal("读到标签日志（十进制）", "【读到标签】：X0028 @ 4106_1（设备一/天线3）",
                OperationLog.FormatTagRead(r, true));
            Equal("闸门关闭时读到标签日志", "【读到标签】：X0028 @ 4106_1（设备一/天线3）（未上报：上报闸门关闭）",
                OperationLog.FormatTagRead(r, false));
            r.Direction = ReadDirection.Out;
            Equal("离开记录日志", "【离开记录】：X0028 @ 4106_1（设备一/天线3）",
                OperationLog.FormatTagRead(r, true));
            r.Direction = ReadDirection.In;

            // 带天线感应时刻：读到标签行附上感应时间与「感应 → 生成记录」耗时
            r.ObservedAt = new DateTime(2026, 12, 31, 14, 3, 22, 118);
            r.ReadAt = new DateTime(2026, 12, 31, 14, 3, 22, 145);
            Equal("读到标签日志（含天线感应与耗时）",
                "【读到标签】：X0028 @ 4106_1（设备一/天线3）｜天线感应 14:03:22.118，耗时 27 ms",
                OperationLog.FormatTagRead(r, true));
            Equal("闸门关闭时读到标签日志（含天线感应与耗时）",
                "【读到标签】：X0028 @ 4106_1（设备一/天线3）｜天线感应 14:03:22.118，耗时 27 ms（未上报：上报闸门关闭）",
                OperationLog.FormatTagRead(r, false));
            r.ReadAt = new DateTime(2026, 12, 31, 14, 3, 22, 100);
            Equal("时钟回拨时耗时夹到 0 ms",
                "【读到标签】：X0028 @ 4106_1（设备一/天线3）｜天线感应 14:03:22.118，耗时 0 ms",
                OperationLog.FormatTagRead(r, true));
            r.ObservedAt = null;
            r.ReadAt = default(DateTime);

            Equal("上传 MES 成功日志", "【上传MES成功】：@X0028&4106_1:OK",
                OperationLog.FormatUpload("@X0028&4106_1:OK", false));
            Equal("重发 MES 成功日志", "【重发MES成功】：@X0028&4106_1:OK",
                OperationLog.FormatUpload("@X0028&4106_1:OK", true));
            Equal("MES 回复成功日志", "【MES回复成功】：REC@X0028&4106_1:OK",
                OperationLog.FormatMesReply("REC@X0028&4106_1:OK", true));
            Equal("MES 回复失败日志", "【MES回复失败】：ERR@X0028&4106_1:OK",
                OperationLog.FormatMesReply("ERR@X0028&4106_1:OK", false));

            // 日志器异步落盘：Write 只入队（不阻塞调用线程），Dispose 排干后行数与顺序完整
            string logDir = Path.Combine(Path.GetTempPath(), "rfidpostpro-log-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (DailyFileLogger logger = new DailyFileLogger(logDir, 1))
                {
                    for (int i = 0; i < 200; i++) logger.Write("行" + i);
                }

                string[] files = Directory.GetFiles(logDir, "*RunLog.txt");
                True("异步日志落盘文件存在", files.Length == 1);
                string[] lines = files.Length == 1 ? File.ReadAllLines(files[0], Encoding.UTF8) : new string[0];
                True("异步日志 Dispose 后行数与顺序完整",
                    lines.Length == 200
                    && lines[0].EndsWith(" 行0", StringComparison.Ordinal)
                    && lines[199].EndsWith(" 行199", StringComparison.Ordinal));
            }
            finally
            {
                try { Directory.Delete(logDir, true); } catch { }
            }
        }

        // ==================== 配置 ====================

        private static void ConfigTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "rfidpostpro-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "appsettings.json");

            try
            {
                AppSettings original = DefaultSettingsFactory.Create();
                original.Business.EpcParseRegex = @"^(?<carrier>\d{4})$";
                original.Mes.ReportEnabled = true;
                original.Reader.Frame.Header = 0xE1;
                original.Reader.TagReply.EndFrameDataLengths = "7,9";
                original.Reader.Devices[0].Antennas[0].StationId = "4101";
                original.Reader.Devices[0].Antennas[0].Enabled = true;
                original.Reader.Devices[0].Antennas[0].PointName = "缓存";
                original.Reader.Devices[0].Antennas[0].ReportEnabled = false;

                JsonConfigRepository repo = new JsonConfigRepository(path);
                repo.Save(original);

                AppSettings loaded;
                True("能读回", repo.Load(out loaded));

                Equal("正则往返", original.Business.EpcParseRegex, loaded.Business.EpcParseRegex);
                True("闸门往返", loaded.Mes.ReportEnabled);
                Equal("帧头往返", "E1", loaded.Reader.Frame.Header.ToString("X2"));
                Equal("结束帧长度往返", "7,9", loaded.Reader.TagReply.EndFrameDataLengths);
                Equal("映射往返", "4101", loaded.Reader.Devices[0].Antennas[0].StationId);
                Equal("读点名往返", "缓存", loaded.Reader.Devices[0].Antennas[0].PointName);
                True("上报开关往返", !loaded.Reader.Devices[0].Antennas[0].ReportEnabled);

                // 旧配置没有 PointName / ReportEnabled 字段：必须保持"上报开启"，
                // 否则升级后现场所有天线都变成"只采集不上报"，MES 一条都收不到。
                string legacy = "{ \"Reader\": { \"Devices\": [ { \"Id\": \"R1\", \"Name\": \"设备一\","
                    + " \"Antennas\": [ { \"ReaderId\": \"R1\", \"Index\": 0,"
                    + " \"StationId\": \"0003\", \"Enabled\": true } ] } ] } }";
                File.WriteAllText(path, legacy, Encoding.UTF8);
                AppSettings legacyLoaded;
                repo.Load(out legacyLoaded);
                True("旧配置缺 ReportEnabled 默认上报",
                    legacyLoaded.Reader.Devices[0].Antennas[0].ReportEnabled);
                True("旧配置读点名为空",
                    string.IsNullOrEmpty(legacyLoaded.Reader.Devices[0].Antennas[0].PointName));

                // 只读属性不该写进配置（现场手改时会误以为能改）
                string json = File.ReadAllText(path, Encoding.UTF8);
                True("不写 IsMapped", json.IndexOf("\"IsMapped\"", StringComparison.Ordinal) < 0);
                True("不写 AddressText", json.IndexOf("\"AddressText\"", StringComparison.Ordinal) < 0);
                True("不写 HeaderSet", json.IndexOf("\"HeaderSet\"", StringComparison.Ordinal) < 0);
                True("配置自检通过", loaded.Validate() == null);

                // 坏配置不崩：写一段残缺 JSON，应回落默认并给警告
                File.WriteAllText(path, "{ \"Reader\": { \"Devices\": [ }", Encoding.UTF8);
                AppSettings fallback;
                True("坏配置回落默认", !repo.Load(out fallback) && repo.LastWarning != null);
                True("回落配置仍可用", fallback.Validate() == null);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ==================== 在场跟踪 ====================

        private static void PresenceTests()
        {
            BusinessSettings settings = new BusinessSettings();
            settings.ReportMode = ReportMode.FirstSeen.ToString();
            settings.LeaveTimeoutSeconds = 10;

            PresenceTracker tracker = new PresenceTracker(settings);
            ReaderConfig reader = new ReaderConfig();
            TagReply tag = new TagReply();
            tag.Epc = "E200";

            PresenceState state;
            long now = 100000;

            True("首次进入要上报", tracker.ShouldReport("0244", "0003", tag, reader, now, out state));
            tracker.MarkReported(state, now);

            True("在场期间不重复", !tracker.ShouldReport("0244", "0003", tag, reader, now + 3000, out state));

            List<PresenceState> leaving = tracker.Sweep(now + 30000);
            True("FirstSeen 不产生离开记录", leaving.Count == 0);
            True("离开后再次进入要上报", tracker.ShouldReport("0244", "0003", tag, reader, now + 31000, out state));

            // 进出事件：离开时产生一条 OUT
            BusinessSettings leaveCfg = new BusinessSettings();
            leaveCfg.ReportMode = ReportMode.EnterLeave.ToString();
            leaveCfg.LeaveTimeoutSeconds = 10;

            PresenceTracker leaveTracker = new PresenceTracker(leaveCfg);
            True("进出事件：进入要上报",
                leaveTracker.ShouldReport("0318", "0004", tag, reader, now, out state));
            leaveTracker.MarkReported(state, now);

            List<PresenceState> outStates = leaveTracker.Sweep(now + 20000);
            True("进出事件：离开产生一条", outStates.Count == 1 && outStates[0].CarrierId == "0318");

            // 稳定确认：连续 N 次后才报
            BusinessSettings stableCfg = new BusinessSettings();
            stableCfg.ReportMode = ReportMode.Stable.ToString();
            stableCfg.ConfirmCount = 3;

            PresenceTracker stable = new PresenceTracker(stableCfg);
            True("稳定确认第 1 次不报", !stable.ShouldReport("0527", "0005", tag, reader, now, out state));
            True("稳定确认第 2 次不报", !stable.ShouldReport("0527", "0005", tag, reader, now + 200, out state));
            True("稳定确认第 3 次上报", stable.ShouldReport("0527", "0005", tag, reader, now + 400, out state));

            // 路线校验
            RouteChecker route = new RouteChecker(new[] { "0003", "0004", "0005" });
            string violation;
            True("第一站放行", route.Allow("1351", "0003", out violation));
            route.Record("1351", "0003");
            True("跳站被拦", !route.Allow("1351", "0005", out violation) && violation != null);
            True("下一站放行", route.Allow("1351", "0004", out violation));
        }

        // ==================== 新口径工位号（41 前缀 / 出站 _1） ====================

        private static void StationIdSchemeTests()
        {
            Equal("基础站号：出站 4101_1", "4101", StationIdFormat.BaseOf("4101_1"));
            Equal("基础站号：进站 4101", "4101", StationIdFormat.BaseOf("4101"));
            Equal("基础站号：换线 4203_1", "4203", StationIdFormat.BaseOf("4203_1"));
            Equal("基础站号：单读点 4107 无后缀", "4107", StationIdFormat.BaseOf("4107"));
            Equal("读点工位号：首读点", "4101", StationIdFormat.ForReadPoint("4101", 0));
            Equal("读点工位号：次读点", "4101_1", StationIdFormat.ForReadPoint("4101", 1));
            Equal("读点工位号：第 3 读点", "4101_2", StationIdFormat.ForReadPoint("4101", 2));

            AppSettings settings = DefaultSettingsFactory.Create();
            Equal("站表 24 站", "24", settings.Stations.Count.ToString());
            Equal("站表首站 4101", "4101", settings.Stations[0].StationId);
            Equal("站表末站 4124", "4124", settings.Stations[23].StationId);
            True("站表只存基础号（无 _1）",
                settings.Stations.TrueForAll(st => st.StationId.IndexOf('_') < 0));

            ReaderConfig d1 = settings.Reader.Devices[0];
            ReaderConfig d2 = settings.Reader.Devices[1];
            ReaderConfig d3 = settings.Reader.Devices[2];
            ReaderConfig d6 = settings.Reader.Devices[5];
            Equal("1号站首读点 4101", "4101", d1.Antennas[0].StationId);
            Equal("1号站次读点 4101_1", "4101_1", d1.Antennas[1].StationId);
            Equal("6号站出站 4106_1", "4106_1", d2.Antennas[3].StationId);
            Equal("7号站口子胶 4107", "4107", d2.Antennas[4].StationId);
            Equal("7号站空口也 4107（无 _1）", "4107", d2.Antennas[5].StationId);
            True("7号站空口停用", !d2.Antennas[5].Enabled);
            Equal("10号站进料 4110", "4110", d3.Antennas[2].StationId);
            Equal("10号站空口也 4110（无 _1）", "4110", d3.Antennas[3].StationId);
            True("10号站空口停用", !d3.Antennas[3].Enabled);
            Equal("24号站次读点 4124_1", "4124_1", d6.Antennas[7].StationId);

            // —— 读点名称新口径（2026-12-22 确认表）：双读点站 进站（类型）/出站（类型），
            //    单读点站（7/10 号站）保留原工艺名、空口为"空" ——
            Equal("1号站进站读点名", "进站（缓存）", d1.Antennas[0].PointName);
            Equal("1号站出站读点名", "出站（人工）", d1.Antennas[1].PointName);
            Equal("6号站出站螺丝机读点名", "出站（螺丝机）", d2.Antennas[3].PointName);
            Equal("7号站单读点保留口子胶", "口子胶", d2.Antennas[4].PointName);
            Equal("7号站空口读点名", "空", d2.Antennas[5].PointName);
            Equal("9号站进站人工读点名", "进站（人工）", d3.Antennas[0].PointName);
            Equal("9号站出站缓存读点名", "出站（缓存）", d3.Antennas[1].PointName);
            Equal("10号站单读点保留重合机进料", "重合机进料", d3.Antennas[2].PointName);
            Equal("11号站出站重合机出料读点名", "出站（重合机出料）", d3.Antennas[5].PointName);
            Equal("23号站进站缓存读点名", "进站（缓存）", d6.Antennas[4].PointName);
            Equal("23号站出站缓存读点名", "出站（缓存）", d6.Antennas[5].PointName);

            // 全表规则：启用读点 46 个，双读点站按进/出站前缀，单读点站不带前缀，空口为"空"
            int prefixedIn = 0, prefixedOut = 0, singleKeep = 0, emptyKeep = 0;
            bool pointNameRuleOk = true;
            for (int di = 0; di < settings.Reader.Devices.Count; di++)
            {
                ReaderConfig rc = settings.Reader.Devices[di];
                for (int ai = 0; ai < rc.Antennas.Count; ai++)
                {
                    AntennaMapping m = rc.Antennas[ai];
                    if (!m.Enabled)
                    {
                        if (m.PointName == "空") emptyKeep++; else pointNameRuleOk = false;
                    }
                    else if (m.StationId.IndexOf('_') >= 0)
                    {
                        if (m.PointName.StartsWith("出站（", StringComparison.Ordinal)
                            && m.PointName.EndsWith("）", StringComparison.Ordinal)) prefixedOut++;
                        else pointNameRuleOk = false;
                    }
                    else
                    {
                        bool hasPair = false;
                        for (int aj = 0; aj < rc.Antennas.Count; aj++)
                        {
                            if (aj != ai && rc.Antennas[aj].Enabled && rc.Antennas[aj].StationId == m.StationId + "_1")
                                hasPair = true;
                        }
                        if (hasPair)
                        {
                            if (m.PointName.StartsWith("进站（", StringComparison.Ordinal)
                                && m.PointName.EndsWith("）", StringComparison.Ordinal)) prefixedIn++;
                            else pointNameRuleOk = false;
                        }
                        else
                        {
                            if (m.PointName == "口子胶" || m.PointName == "重合机进料") singleKeep++;
                            else pointNameRuleOk = false;
                        }
                    }
                }
            }
            True("全部 48 口读点名称符合进/出站规范", pointNameRuleOk);
            Equal("进站读点 22 个", "22", prefixedIn.ToString());
            Equal("出站读点 22 个", "22", prefixedOut.ToString());
            Equal("单读点站保留原工艺名 2 个", "2", singleKeep.ToString());
            Equal("空口读点名为空 2 个", "2", emptyKeep.ToString());

            int enabled = 0;
            int reportEnabled = 0;
            bool allBasesInStations = true;
            for (int di = 0; di < settings.Reader.Devices.Count; di++)
            {
                ReaderConfig rc = settings.Reader.Devices[di];
                for (int ai = 0; ai < rc.Antennas.Count; ai++)
                {
                    AntennaMapping m = rc.Antennas[ai];
                    if (m.Enabled) enabled++;
                    if (m.Enabled && m.ReportEnabled) reportEnabled++;

                    string baseId = StationIdFormat.BaseOf(m.StationId);
                    if (!settings.Stations.Exists(s => s.StationId == baseId)) allBasesInStations = false;
                }
            }
            Equal("48 口中启用 46 口", "46", enabled.ToString());
            Equal("启用读点全部上报（46 个）", "46", reportEnabled.ToString());
            True("每个映射的出站号都归得到站表基础站", allBasesInStations);

            // —— 端到端管道：读点级工位号进入记录并原样进 MES 报文 ——
            TagPipeline pipeline = new TagPipeline(settings, null, delegate { return 1L; });
            const string epc28 = "00000000000000000000001CE280117120000062E9FA09B1";

            TagReply antOut = new TagReply();
            antOut.Epc = epc28;
            antOut.Antenna = 1;
            antOut.RssiDbm = TagReply.RssiUnknown;
            antOut.Frame = new ReaderFrame();
            antOut.Frame.ReceivedAt = new DateTime(2026, 12, 31, 14, 3, 22, 118);
            ReadRecord outRec = pipeline.Process(antOut, d1);
            True("1号站出站读点生成记录", outRec != null);
            True("进站记录带上帧的天线感应时刻", outRec.ObservedAt == antOut.Frame.ReceivedAt);
            Equal("出站记录工位号 4101_1", "4101_1", outRec.StationId);
            Equal("出站上报报文", "@X0028&4101_1:OK",
                MesMessageCodec.BuildUpText(outRec, new MesSettings(), 1));

            TagReply antCache = new TagReply();
            antCache.Epc = epc28;
            antCache.Antenna = 0;
            antCache.RssiDbm = TagReply.RssiUnknown;
            ReadRecord cacheRec = pipeline.Process(antCache, d1);
            True("1号站进站缓存位也上报（生成记录）", cacheRec != null);
            True("没有帧的标签记录感应时刻为 null", cacheRec.ObservedAt == null);
            Equal("缓存位记录工位号 4101", "4101", cacheRec.StationId);
            Equal("缓存位上报报文", "@X0028&4101:OK",
                MesMessageCodec.BuildUpText(cacheRec, new MesSettings(), 1));
            Equal("缓存位不再计入只采集不上报", "0", pipeline.SuppressedCount.ToString());

            TagReply ant7 = new TagReply();
            ant7.Epc = epc28;
            ant7.Antenna = 4;
            ant7.RssiDbm = TagReply.RssiUnknown;
            ant7.Frame = new ReaderFrame();   // ReceivedAt 为默认值：没打到达时刻，不算感应时刻
            ReadRecord rec7 = pipeline.Process(ant7, d2);
            True("7号站口子胶生成记录", rec7 != null);
            True("帧没打到达时刻时感应时刻为 null", rec7.ObservedAt == null);
            Equal("7号站工位号 4107（无 _1）", "4107", rec7.StationId);
            Equal("7号站上报报文", "@X0028&4107:OK",
                MesMessageCodec.BuildUpText(rec7, new MesSettings(), 1));

            TagReply ant10 = new TagReply();
            ant10.Epc = epc28;
            ant10.Antenna = 2;
            ant10.RssiDbm = TagReply.RssiUnknown;
            ReadRecord rec10 = pipeline.Process(ant10, d3);
            True("10号站重合机进料生成记录", rec10 != null);
            Equal("10号站工位号 4110（无 _1）", "4110", rec10.StationId);
            Equal("10号站上报报文", "@X0028&4110:OK",
                MesMessageCodec.BuildUpText(rec10, new MesSettings(), 1));

            TagReply ant6 = new TagReply();
            ant6.Epc = epc28;
            ant6.Antenna = 3;
            ant6.RssiDbm = TagReply.RssiUnknown;
            ReadRecord rec6 = pipeline.Process(ant6, d2);
            True("6号站螺丝机出站生成记录", rec6 != null);
            Equal("6号站出站上报报文", "@X0028&4106_1:OK",
                MesMessageCodec.BuildUpText(rec6, new MesSettings(), 1));

            TagReply antEmpty = new TagReply();
            antEmpty.Epc = epc28;
            antEmpty.Antenna = 5;
            antEmpty.RssiDbm = TagReply.RssiUnknown;
            True("7号站空口停用不上报", pipeline.Process(antEmpty, d2) == null);

            // —— 工艺路线按基础站匹配：出站读点 4101_1 属于 4101 站 ——
            AppSettings routeSettings = DefaultSettingsFactory.Create();
            routeSettings.Business.RouteCheckEnabled = true;
            routeSettings.Business.RouteStations = "4101,4102";
            routeSettings.Business.RouteAction = RouteAction.Block.ToString();
            TagPipeline routePipe = new TagPipeline(routeSettings, null, delegate { return 2L; });
            ReaderConfig rd1 = routeSettings.Reader.Devices[0];

            TagReply route1 = new TagReply();
            route1.Epc = epc28;
            route1.Antenna = 1;       // 4101_1
            route1.RssiDbm = TagReply.RssiUnknown;
            True("路线第一站：出站读点按 4101 识别放行", routePipe.Process(route1, rd1) != null);

            TagReply route2 = new TagReply();
            route2.Epc = epc28;
            route2.Antenna = 3;       // 4102_1
            route2.RssiDbm = TagReply.RssiUnknown;
            True("路线下一站：出站读点按 4102 识别放行", routePipe.Process(route2, rd1) != null);

            TagReply routeBack = new TagReply();
            routeBack.Epc = epc28;
            routeBack.Antenna = 1;    // 4101_1
            routeBack.RssiDbm = TagReply.RssiUnknown;
            True("路线回退被拦截（出站读点按基础站校验）",
                routePipe.Process(routeBack, rd1) == null && routePipe.RouteBlockedCount == 1);
        }

        // ==================== 读取记录持久化（SQLite） ====================

        /// <summary>
        /// 读取记录仓储回归：未注册安全降级 → 写入 → 关闭重开（模拟程序重启）→
        /// 多条件查询与统计 → 分页倒序 → 更新 / 更新回退插入 → 过期清理 → 重启幂等。
        /// 全部在临时目录建库，不碰 00_ExeBuild\data。
        /// </summary>
        private static void ReadRecordStoreTests()
        {
            string root = Path.Combine(Path.GetTempPath(), "rfidpostpro-readstore-" + Guid.NewGuid().ToString("N"));
            string dbPath = Path.Combine(root, "data", ReadRecordStore.DefaultFileName);

            try
            {
                // —— 未注册时安全降级（不抛异常、读空、写 false） ——
                ReadRecordStore unopened = new ReadRecordStore(dbPath);
                unopened.Log = delegate { };
                True("未注册时 IsReady=false", !unopened.IsReady);
                True("未注册时 EnqueueInsert 返回 false",
                    !unopened.EnqueueInsert(MakeRecord(1, "0028", "4101",
                        new DateTime(2026, 12, 23, 10, 0, 0, 0), MesResult.Rec, ReadStatus.Acked)));
                Equal("未注册时 GetMaxId=0", "0", unopened.GetMaxId().ToString());
                Equal("未注册时 Query 总数为 0", "0", unopened.Query(null, 0, 50).TotalCount.ToString());
                Equal("未注册时 QueryAll 为空", "0", unopened.QueryAll(null).Count.ToString());

                // —— 第一轮：建库写入 5 条不同维度记录，Close 排干（模拟程序退出） ——
                ReadRecordStore first = new ReadRecordStore(dbPath);
                List<string> logs = new List<string>();
                first.Log = delegate(string m) { lock (logs) { logs.Add(m); } };
                try
                {
                    True("首次 Register 成功", first.Register());
                    True("Register 后 IsReady=true", first.IsReady);
                    True("Register 后库文件已创建", File.Exists(dbPath));
                    True("DbFilePath 与构造入参一致", first.DbFilePath == dbPath);

                    ReadRecord r1 = MakeRecord(1, "0028", "4101",
                        new DateTime(2026, 12, 23, 10, 0, 0, 0), MesResult.Rec, ReadStatus.Acked);
                    r1.RssiDbm = -52;
                    r1.AckedAt = new DateTime(2026, 12, 23, 10, 0, 0, 250);
                    r1.MessageText = "@X0028&4101:OK";
                    r1.Sequence = 101;

                    ReadRecord r2 = MakeRecord(2, "0028", "4101_1",
                        new DateTime(2026, 12, 23, 10, 0, 59, 999), MesResult.Err, ReadStatus.Rejected);
                    r2.Direction = ReadDirection.Out;
                    r2.RssiDbm = null;
                    r2.AckedAt = null;
                    r2.ResendCount = 1;
                    r2.LastError = "ERR@X0028&4101_1:NG";
                    r2.MessageText = "@X0028&4101_1:OK";
                    r2.Sequence = 102;

                    ReadRecord r3 = MakeRecord(3, "1873", "4106_1",
                        new DateTime(2026, 12, 23, 10, 1, 0, 0), MesResult.None, ReadStatus.Skipped);
                    r3.RssiDbm = null;
                    r3.RawEpc = null;
                    r3.AckedAt = null;
                    r3.MessageText = null;
                    r3.Sequence = 103;

                    ReadRecord r4 = MakeRecord(4, "0029", "4101",
                        new DateTime(2026, 12, 22, 23, 59, 59, 999), MesResult.Rec, ReadStatus.Acked);
                    r4.RssiDbm = -40;
                    r4.AckedAt = new DateTime(2026, 12, 23, 0, 0, 0, 0);
                    r4.MessageText = "@X0029&4101:OK";
                    r4.Sequence = 104;

                    ReadRecord r5 = MakeRecord(5, "AB9999CD", "4102",
                        new DateTime(2026, 12, 23, 10, 5, 0, 0), MesResult.Rec, ReadStatus.Acked);
                    r5.Antenna = 7;
                    r5.RssiDbm = -61;
                    r5.AckedAt = new DateTime(2026, 12, 23, 10, 5, 0, 100);
                    r5.MessageText = "@XAB9999CD&4102:OK";
                    r5.Sequence = 105;

                    True("入队 #1", first.EnqueueInsert(r1));
                    True("入队 #2", first.EnqueueInsert(r2));
                    True("入队 #3", first.EnqueueInsert(r3));
                    True("入队 #4", first.EnqueueInsert(r4));
                    True("入队 #5", first.EnqueueInsert(r5));
                    // 入队后写线程异步落库；Close 会排干队列
                    first.Close();
                    True("Close 后 IsReady=false", !first.IsReady);
                }
                finally
                {
                    first.Dispose();
                }

                // —— 第二轮：重新打开同一库文件（等价于程序重启后查询历史） ——
                ReadRecordStore second = new ReadRecordStore(dbPath);
                second.Log = delegate { };
                try
                {
                    True("重开 Register 成功", second.Register());
                    Equal("重启后 GetMaxId=5", "5", second.GetMaxId().ToString());

                    ReadRecordQueryResult all = second.Query(null, 0, 50);
                    Equal("重启后总记录数 5", "5", all.TotalCount.ToString());
                    Equal("REC 统计 3", "3", all.RecCount.ToString());
                    Equal("ERR 统计 1", "1", all.ErrCount.ToString());
                    Equal("去重载体数 4", "4", all.CarrierCount.ToString());
                    Equal("默认按时间倒序完整顺序", "5,3,2,1,4", IdsOf(all.Records));

                    // 字段逐项往返（含 NULL 字段与毫秒精度）
                    ReadRecord got2 = FindRecord(all.Records, 2);
                    True("#2 存在", got2 != null);
                    if (got2 != null)
                    {
                        Equal("#2 载体号", "0028", got2.CarrierId);
                        Equal("#2 工位号", "4101_1", got2.StationId);
                        Equal("#2 工位名", "站-4101_1", got2.StationName);
                        Equal("#2 设备 Id", "R1", got2.ReaderId);
                        Equal("#2 设备名", "设备一", got2.ReaderName);
                        Equal("#2 天线", "2", got2.Antenna.ToString());
                        True("#2 读取时刻精确到毫秒",
                            got2.ReadAt == new DateTime(2026, 12, 23, 10, 0, 59, 999));
                        Equal("#2 方向 Out", "Out", got2.Direction.ToString());
                        Equal("#2 原始标签", "000000000000000000000752", got2.RawEpc);
                        True("#2 RSSI 为 null", !got2.RssiDbm.HasValue);
                        Equal("#2 重发次数 1", "1", got2.ResendCount.ToString());
                        Equal("#2 状态 Rejected", "Rejected", got2.Status.ToString());
                        Equal("#2 结果 Err", "Err", got2.MesResult.ToString());
                        True("#2 确认时刻为 null", !got2.AckedAt.HasValue);
                        Equal("#2 失败原因", "ERR@X0028&4101_1:NG", got2.LastError);
                        Equal("#2 报文", "@X0028&4101_1:OK", got2.MessageText);
                        Equal("#2 流水号 102", "102", got2.Sequence.ToString());
                    }

                    ReadRecord got1 = FindRecord(all.Records, 1);
                    True("#1 存在", got1 != null);
                    if (got1 != null)
                    {
                        True("#1 RSSI=-52", got1.RssiDbm.HasValue && got1.RssiDbm.Value == -52);
                        True("#1 确认时刻精确到毫秒",
                            got1.AckedAt.HasValue &&
                            got1.AckedAt.Value == new DateTime(2026, 12, 23, 10, 0, 0, 250));
                        Equal("#1 状态 Acked", "Acked", got1.Status.ToString());
                        Equal("#1 结果 Rec", "Rec", got1.MesResult.ToString());
                        Equal("#1 流水号 101", "101", got1.Sequence.ToString());
                    }

                    ReadRecord got3 = FindRecord(all.Records, 3);
                    True("#3 存在", got3 != null);
                    if (got3 != null)
                    {
                        True("#3 可空字段 NULL 往返（RawEpc）", got3.RawEpc == null);
                        True("#3 可空字段 NULL 往返（MessageText）", got3.MessageText == null);
                        True("#3 可空字段 NULL 往返（AckedAt）", !got3.AckedAt.HasValue);
                        True("#3 可空字段 NULL 往返（LastError）", got3.LastError == null);
                        Equal("#3 状态 Skipped", "Skipped", got3.Status.ToString());
                        Equal("#3 结果 None", "None", got3.MesResult.ToString());
                    }

                    // 时间范围：终点包含该整分钟（#2 在 10:00:59.999 应命中，#3 在 10:01 不命中）
                    ReadRecordQuery byMinute = new ReadRecordQuery();
                    byMinute.From = new DateTime(2026, 12, 23, 0, 0, 0);
                    byMinute.To = new DateTime(2026, 12, 23, 10, 0, 0);
                    ReadRecordQueryResult minuteHit = second.Query(byMinute, 0, 50);
                    Equal("终点含整分钟：命中 #1/#2", "2", minuteHit.TotalCount.ToString());
                    Equal("终点含整分钟：顺序 #2,#1", "2,1", IdsOf(minuteHit.Records));
                    Equal("终点含整分钟：REC=1", "1", minuteHit.RecCount.ToString());
                    Equal("终点含整分钟：ERR=1", "1", minuteHit.ErrCount.ToString());
                    Equal("终点含整分钟：去重载体=1", "1", minuteHit.CarrierCount.ToString());

                    // 跨天范围（昨日 23:59:59.999 也在内）
                    ReadRecordQuery crossDay = new ReadRecordQuery();
                    crossDay.From = new DateTime(2026, 12, 22, 0, 0, 0);
                    crossDay.To = new DateTime(2026, 12, 23, 10, 0, 0);
                    Equal("跨天范围命中 3 条", "3", second.Query(crossDay, 0, 50).TotalCount.ToString());
                    Equal("跨天范围顺序 #2,#1,#4", "2,1,4", IdsOf(second.Query(crossDay, 0, 50).Records));

                    // 载体筛选：前导 X/x 剥离、部分匹配、区分大小写
                    ReadRecordQuery carrierX = new ReadRecordQuery();
                    carrierX.CarrierFilter = "X0028";
                    Equal("载体筛选 X0028 命中 #2,#1", "2,1", IdsOf(second.Query(carrierX, 0, 50).Records));
                    carrierX.CarrierFilter = "x0028";
                    Equal("载体筛选 x0028 同样命中 2 条", "2", second.Query(carrierX, 0, 50).TotalCount.ToString());
                    carrierX.CarrierFilter = "  X0028  ";
                    Equal("载体筛选前后空白忽略", "2", second.Query(carrierX, 0, 50).TotalCount.ToString());
                    carrierX.CarrierFilter = "0028";
                    Equal("载体部分匹配 0028", "2", second.Query(carrierX, 0, 50).TotalCount.ToString());
                    carrierX.CarrierFilter = "AB";
                    Equal("载体匹配 AB 命中 #5", "5", IdsOf(second.Query(carrierX, 0, 50).Records));
                    carrierX.CarrierFilter = "ab";
                    Equal("载体匹配区分大小写（ab 不命中）", "0", second.Query(carrierX, 0, 50).TotalCount.ToString());
                    carrierX.CarrierFilter = "   ";
                    Equal("载体空白视为不过滤", "5", second.Query(carrierX, 0, 50).TotalCount.ToString());

                    // 工位精确筛选
                    ReadRecordQuery station = new ReadRecordQuery();
                    station.StationId = "4101";
                    Equal("工位 4101 命中 #1/#4", "1,4", IdsOf(second.Query(station, 0, 50).Records));
                    station.StationId = "4101_1";
                    Equal("工位 4101_1 只命中 #2", "2", IdsOf(second.Query(station, 0, 50).Records));

                    // 结果筛选
                    ReadRecordQuery resultQuery = new ReadRecordQuery();
                    resultQuery.Result = MesResult.Rec;
                    Equal("结果 Rec 命中 3 条", "3", second.Query(resultQuery, 0, 50).TotalCount.ToString());
                    resultQuery.Result = MesResult.Err;
                    Equal("结果 Err 只命中 #2", "2", IdsOf(second.Query(resultQuery, 0, 50).Records));
                    resultQuery.Result = MesResult.None;
                    Equal("结果 None 只命中 #3", "3", IdsOf(second.Query(resultQuery, 0, 50).Records));

                    // 组合条件：日期 + 工位 + 结果
                    ReadRecordQuery combo = new ReadRecordQuery();
                    combo.From = new DateTime(2026, 12, 23, 0, 0, 0);
                    combo.To = new DateTime(2026, 12, 23, 23, 59, 0);
                    combo.StationId = "4101";
                    combo.Result = MesResult.Rec;
                    Equal("组合条件命中 #1", "1", IdsOf(second.Query(combo, 0, 50).Records));

                    // 无命中日期范围
                    ReadRecordQuery emptyRange = new ReadRecordQuery();
                    emptyRange.From = new DateTime(2026, 12, 20, 0, 0, 0);
                    emptyRange.To = new DateTime(2026, 12, 21, 23, 59, 0);
                    ReadRecordQueryResult emptyHit = second.Query(emptyRange, 0, 50);
                    Equal("空范围总数 0", "0", emptyHit.TotalCount.ToString());
                    Equal("空范围当页无记录", "0", emptyHit.Records.Count.ToString());

                    // 分页（每页 2 条）
                    ReadRecordQueryResult page0 = second.Query(null, 0, 2);
                    Equal("分页第 1 页 [#5,#3]", "5,3", IdsOf(page0.Records));
                    Equal("分页第 1 页总数仍 5", "5", page0.TotalCount.ToString());
                    ReadRecordQueryResult page1 = second.Query(null, 1, 2);
                    Equal("分页第 2 页 [#2,#1]", "2,1", IdsOf(page1.Records));
                    ReadRecordQueryResult page2 = second.Query(null, 2, 2);
                    Equal("分页第 3 页 [#4]", "4", IdsOf(page2.Records));
                    ReadRecordQueryResult page3 = second.Query(null, 3, 2);
                    Equal("分页越界当页为空", "0", page3.Records.Count.ToString());
                    Equal("分页越界总数仍 5", "5", page3.TotalCount.ToString());
                    Equal("页号负数按第 1 页处理", "5,3", IdsOf(second.Query(null, -1, 2).Records));
                    Equal("每页条数 0 按 50 处理", "5", second.Query(null, 0, 0).Records.Count.ToString());

                    // QueryAll（不分页，导出路径）
                    station.StationId = "4101";
                    List<ReadRecord> all4101 = second.QueryAll(station);
                    True("QueryAll 工位 4101 命中 2 条", all4101.Count == 2);
                    Equal("QueryAll 工位 4101 顺序 #1,#4", "1,4", IdsOf(all4101));

                    // 更新：改 #1 的终态与重发次数（原记录在库中仍为 Rec/Acked）
                    ReadRecord edited = FindRecord(all4101, 1);
                    True("取到 #1 用于更新", edited != null);
                    if (edited != null)
                    {
                        edited.ResendCount = 2;
                        edited.Status = ReadStatus.Rejected;
                        edited.MesResult = MesResult.Err;
                        edited.AckedAt = null;
                        edited.LastError = "MES 超时";
                        edited.MessageText = "@X0028&4101:OK";
                        True("更新入队成功", second.EnqueueUpdate(edited));
                        WaitDrained(second);

                        ReadRecordQueryResult afterUpdate = second.Query(null, 0, 50);
                        ReadRecord gotEdited = FindRecord(afterUpdate.Records, 1);
                        True("更新后 #1 仍存在", gotEdited != null);
                        if (gotEdited != null)
                        {
                            Equal("更新后重发次数 2", "2", gotEdited.ResendCount.ToString());
                            Equal("更新后结果 Err", "Err", gotEdited.MesResult.ToString());
                            Equal("更新后状态 Rejected", "Rejected", gotEdited.Status.ToString());
                            True("更新后确认时刻被清空", !gotEdited.AckedAt.HasValue);
                            Equal("更新后失败原因", "MES 超时", gotEdited.LastError);
                            Equal("更新后其他字段未丢：载体号", "0028", gotEdited.CarrierId);
                            Equal("更新后其他字段未丢：工位号", "4101", gotEdited.StationId);
                        }
                        Equal("更新后总数仍 5", "5", afterUpdate.TotalCount.ToString());
                        Equal("更新后 REC 统计 2", "2", afterUpdate.RecCount.ToString());
                        Equal("更新后 ERR 统计 2", "2", afterUpdate.ErrCount.ToString());
                        Equal("更新后去重载体仍 4", "4", afterUpdate.CarrierCount.ToString());
                    }

                    // 更新回退插入：目标 Id 不在库里时整行补齐（新增时被保险丝丢弃的兜底）
                    ReadRecord ghost = MakeRecord(6, "7777", "4103",
                        new DateTime(2026, 12, 23, 11, 0, 0, 0), MesResult.Rec, ReadStatus.Acked);
                    ghost.MessageText = "@X7777&4103:OK";
                    True("不存在的 Id 更新入队成功", second.EnqueueUpdate(ghost));
                    WaitDrained(second);

                    ReadRecord gotGhost = FindRecord(second.QueryAll(null), 6);
                    True("更新回退插入：#6 已落库", gotGhost != null);
                    if (gotGhost != null)
                    {
                        Equal("回退插入 #6 载体号", "7777", gotGhost.CarrierId);
                        Equal("回退插入 #6 工位号", "4103", gotGhost.StationId);
                        Equal("回退插入 #6 报文", "@X7777&4103:OK", gotGhost.MessageText);
                        Equal("回退插入 #6 状态 Acked", "Acked", gotGhost.Status.ToString());
                    }
                    Equal("回退插入后总数 6", "6", second.Query(null, 0, 50).TotalCount.ToString());
                    Equal("回退插入后 GetMaxId=6", "6", second.GetMaxId().ToString());

                    // 过期清理：cutoff=2026-12-23 00:00 只应删掉 #4（12-22 23:59:59.999）
                    int deleted = second.CleanupBefore(new DateTime(2026, 12, 23, 0, 0, 0));
                    Equal("清理过期记录删除 1 条", "1", deleted.ToString());
                    ReadRecordQueryResult afterClean = second.Query(null, 0, 50);
                    Equal("清理后总数 5", "5", afterClean.TotalCount.ToString());
                    True("清理后 #4 已不存在", FindRecord(afterClean.Records, 4) == null);
                    Equal("清理后顺序（不含 #4）#6 最前", "6,5,3,2,1", IdsOf(afterClean.Records));
                    Equal("清理后 REC 统计 2", "2", afterClean.RecCount.ToString());
                    Equal("清理后 ERR 统计 2", "2", afterClean.ErrCount.ToString());
                    Equal("清理后 None 统计 1（#3）", "1",
                        (afterClean.TotalCount - afterClean.RecCount - afterClean.ErrCount).ToString());
                    Equal("再次清理无记录可删返回 0", "0",
                        second.CleanupBefore(new DateTime(2026, 12, 23, 0, 0, 0)).ToString());

                    // Close 后同一实例可重启（幂等），数据仍在
                    second.Close();
                    True("Close 后再次 Register 成功", second.Register());
                    Equal("重启后数据仍为 5 条", "5", second.Query(null, 0, 50).TotalCount.ToString());
                    second.Close();
                }
                finally
                {
                    second.Dispose();
                }
            }
            finally
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>构造一条字段齐全的测试读取记录（个别测试再覆写差异字段）。</summary>
        private static ReadRecord MakeRecord(long id, string carrierId, string stationId, DateTime readAt,
            MesResult mesResult, ReadStatus status)
        {
            ReadRecord r = new ReadRecord();
            r.Id = id;
            r.CarrierId = carrierId;
            r.StationId = stationId;
            r.StationName = "站-" + stationId;
            r.ReaderId = "R1";
            r.ReaderName = "设备一";
            r.Antenna = (int)(id % 8);
            r.ReadAt = readAt;
            r.Direction = ReadDirection.In;
            r.RawEpc = "000000000000000000000752";
            r.RssiDbm = -50;
            r.ResendCount = 0;
            r.Status = status;
            r.MesResult = mesResult;
            r.AckedAt = mesResult == MesResult.Rec ? readAt.AddMilliseconds(100) : (DateTime?)null;
            r.LastError = null;
            r.MessageText = "@X" + carrierId + "&" + stationId + ":OK";
            r.Sequence = 100 + id;
            return r;
        }

        /// <summary>把记录列表拼成逗号分隔的 Id 串，便于断言排序。</summary>
        private static string IdsOf(List<ReadRecord> list)
        {
            string[] ids = new string[list.Count];
            for (int i = 0; i < list.Count; i++) ids[i] = list[i].Id.ToString();
            return string.Join(",", ids);
        }

        private static ReadRecord FindRecord(List<ReadRecord> list, long id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].Id == id) return list[i];
            return null;
        }

        /// <summary>等异步写队列空闲（连续 4 次 20ms 为空视为排干，最多等 5 秒）。</summary>
        private static void WaitDrained(ReadRecordStore store)
        {
            Stopwatch sw = Stopwatch.StartNew();
            int idle = 0;
            while (sw.ElapsedMilliseconds < 5000)
            {
                if (store.BacklogCount == 0)
                {
                    if (++idle >= 4) return;
                }
                else
                {
                    idle = 0;
                }
                Thread.Sleep(20);
            }
        }

        // ==================== 读写器轮询 ====================

        /// <summary>
        /// 回归：轮询器不能在构造时固化启用天线集合（现场第 6 站天线 2/3 读不到码的根因），
        /// 且逐口轮询每轮每口恰好一次（旧环形算法会重复某些口、漏掉另一些口）。
        /// </summary>
        private static void ReaderPollerTests()
        {
            // 1) 逐口轮询：启动后启用集合变化 → 下一轮即生效；每轮每口恰好一次
            ReaderSettings reader = new ReaderSettings();
            reader.PollIntervalMs = 20;
            reader.InventoryTimeoutMs = 200;
            reader.ReadTimeoutMs = 100;

            ReaderConfig cfg = new ReaderConfig();
            cfg.Id = "R2";
            cfg.Name = "测试设备";
            cfg.AntennaCount = 8;
            cfg.AntennaMask = 0xFF;
            for (int i = 0; i < 8; i++)
            {
                // 模拟现场：启动时只启用 0/1/4/6/7，2/3（第 6 站）与 5（空口）停用
                AntennaMapping m = new AntennaMapping("R2", i, "410" + (i + 1),
                    i != 2 && i != 3 && i != 5);
                cfg.Antennas.Add(m);
            }

            using (FakeReaderClient client = new FakeReaderClient(cfg, reader.Frame))
            using (ReaderPoller poller = new ReaderPoller(client, reader, null))
            {
                poller.Start();
                True("逐口轮询启动并完成首轮",
                    WaitFor(() => client.AntennaSnapshot().Length >= 5, 3000));
                poller.Stop();

                int[] first = client.AntennaSnapshot();
                HashSet<int> firstSet = new HashSet<int>();
                for (int i = 0; i < 5 && i < first.Length; i++) firstSet.Add(first[i]);
                True("首轮每口恰好一次（5 口无重复）",
                    first.Length >= 5 && firstSet.Count == 5 && firstSet.SetEquals(new[] { 0, 1, 4, 6, 7 }));

                // 运行中启用第 6 站两个口（等价映射页保存 / 批量建线：只改同一份 ReaderConfig 对象）
                cfg.FindAntenna(2).Enabled = true;
                cfg.FindAntenna(3).Enabled = true;

                client.ClearAntennas();
                poller.Start();
                bool got7 = WaitFor(() => client.AntennaSnapshot().Length >= 7, 3000);
                poller.Stop();
                True("运行中启用天线 2/3 后下一轮即参与轮询", got7);

                int[] second = client.AntennaSnapshot();
                HashSet<int> secondSet = new HashSet<int>();
                for (int i = 0; i < 7 && i < second.Length; i++) secondSet.Add(second[i]);
                True("新启用集合每口恰好一次（7 口含 2/3）",
                    second.Length >= 7 && secondSet.Count == 7
                    && secondSet.SetEquals(new[] { 0, 1, 2, 3, 4, 6, 7 }));
            }

            // 2) 快速轮询：启用集合变化后快速盘存帧随之重建（antN 从 255 变成实际口号）
            ReaderSettings fast = new ReaderSettings();
            fast.PollIntervalMs = 20;
            fast.InventoryTimeoutMs = 200;
            fast.ReadTimeoutMs = 100;
            fast.InventoryMode = InventoryMode.FastRoundRobin.ToString();

            ReaderConfig fastCfg = new ReaderConfig();
            fastCfg.Id = "R1";
            fastCfg.Name = "测试设备";
            fastCfg.AntennaCount = 8;
            fastCfg.AntennaMask = 0xFF;
            for (int i = 0; i < 8; i++)
            {
                AntennaMapping m = new AntennaMapping("R1", i, "410" + (i + 1), i == 0 || i == 1);
                fastCfg.Antennas.Add(m);
            }

            using (FakeReaderClient client = new FakeReaderClient(fastCfg, fast.Frame))
            using (ReaderPoller poller = new ReaderPoller(client, fast, null))
            {
                List<byte[]> fastFrames = new List<byte[]>();
                object gate = new object();
                poller.ReadAttempt += delegate (object s, ReadAttemptEventArgs e)
                {
                    if (e == null || !e.IsSend || e.Raw == null || e.Raw.Length < 5) return;
                    ReaderFrame f = ReaderFrame.Parse(e.Raw, fast.Frame);
                    if (f == null || f.Command != 0x8A) return;
                    lock (gate) fastFrames.Add(e.Raw);
                };

                poller.Start();
                True("快速轮询启动并发出首帧",
                    WaitFor(() =>
                    {
                        lock (gate) return fastFrames.Count >= 1;
                    }, 3000));

                fastCfg.FindAntenna(2).Enabled = true;

                bool rebuilt = WaitFor(() =>
                {
                    lock (gate)
                    {
                        if (fastFrames.Count < 2) return false;
                        return !SameBytes(fastFrames[0], fastFrames[fastFrames.Count - 1]);
                    }
                }, 3000);
                poller.Stop();
                True("运行中启用天线 2 后快速盘存帧重建", rebuilt);

                if (rebuilt)
                {
                    ReaderFrame firstFrame, lastFrame;
                    lock (gate)
                    {
                        firstFrame = ReaderFrame.Parse(fastFrames[0], fast.Frame);
                        lastFrame = ReaderFrame.Parse(fastFrames[fastFrames.Count - 1], fast.Frame);
                    }

                    // 默认快速盘存模板：8A {ant0} {stay} {ant1} {stay} {ant2} ...
                    // Data[0]=ant0, Data[2]=ant1, Data[4]=ant2（每口后跟一个 stay 字节）
                    True("首帧 ant0=0 / ant1=1 / ant2=255",
                        firstFrame != null && firstFrame.Data.Length > 4
                        && firstFrame.Data[0] == 0 && firstFrame.Data[2] == 1 && firstFrame.Data[4] == 255);
                    True("重建后 ant0=0 / ant1=1 / ant2=2",
                        lastFrame != null && lastFrame.Data.Length > 4
                        && lastFrame.Data[0] == 0 && lastFrame.Data[2] == 1 && lastFrame.Data[4] == 2);
                }
            }

            // 3) 设天线无应答（回包丢失）：帧内带天线号时仍继续盘存，标签不因一次回包丢失而整口漏读
            ReaderSettings tolerant = new ReaderSettings();
            tolerant.PollIntervalMs = 20;
            tolerant.InventoryTimeoutMs = 200;
            tolerant.ReadTimeoutMs = 100;

            ReaderConfig tolerantCfg = new ReaderConfig();
            tolerantCfg.Id = "R9";
            tolerantCfg.Name = "测试设备";
            tolerantCfg.AntennaCount = 8;
            tolerantCfg.AntennaMask = 0xFF;
            for (int i = 0; i < 8; i++)
                tolerantCfg.Antennas.Add(new AntennaMapping("R9", i, "410" + (i + 1), i == 0 || i == 1));

            using (FakeReaderClient client = new FakeReaderClient(tolerantCfg, tolerant.Frame))
            {
                client.FailSetAntenna = true;
                client.TagOnInventory = true;

                using (ReaderPoller poller = new ReaderPoller(client, tolerant, null))
                {
                    poller.Start();
                    bool delivered = WaitFor(() => client.InventoryCount >= 1 && poller.HitCount >= 1, 3000);
                    poller.Stop();

                    True("设天线无应答仍继续盘存", client.InventoryCount >= 1);
                    True("设天线无应答时标签仍交付（帧内天线号校正）", delivered);
                }
            }
        }

        private static bool WaitFor(Func<bool> condition, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                Thread.Sleep(5);
            }
            return condition();
        }

        // ==================== 登录历史与记住密码 ====================

        private static void LoginHistoryTests()
        {
            string dir = Path.Combine(Path.GetTempPath(), "rfidpostpro-login-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string historyPath = Path.Combine(dir, "login-history.json");

                // ① dev 完全不进历史、不写上次登录
                LoginHistoryStore store = new LoginHistoryStore(historyPath);
                store.Remember("dev");
                store.Remember(" DEV ");
                store.Remember("Dev");
                True("dev 不进登录历史", store.UserNames.Count == 0);
                Equal("dev 不写上次登录账号", "", store.LastUserName);

                // ② 非 dev：去重忽略大小写、最近置顶
                store.Remember("admin");
                store.Remember("operator1");
                store.Remember("Admin");
                Equal("历史第一条为最近登录", "Admin", store.UserNames[0]);
                Equal("历史去重忽略大小写（只剩 2 个）", "2", store.UserNames.Count.ToString());
                Equal("上次登录为最近账号", "Admin", store.LastUserName);

                // ③ 最多 MaxEntries 个
                for (int i = 0; i < 12; i++) store.Remember("user" + i);
                True("历史最多 8 个", store.UserNames.Count == LoginHistoryStore.MaxEntries);
                Equal("最近登录置顶", "user11", store.UserNames[0]);
                True("更早的账号被挤掉", !ListContains(store.UserNames, "admin"));

                // ④ 非法账号名被忽略
                int before = store.UserNames.Count;
                store.Remember("");
                store.Remember("bad name");
                store.Remember("含中文");
                True("非法账号名不进历史", store.UserNames.Count == before);

                // ⑤ 落盘后可重新加载（保留顺序与上次登录）
                LoginHistoryStore reload = new LoginHistoryStore(historyPath);
                Equal("重载后上次登录一致", "user11", reload.LastUserName);
                True("重载后条数一致", reload.UserNames.Count == LoginHistoryStore.MaxEntries);
                Equal("重载后第一条一致", "user11", reload.UserNames[0]);

                // ⑥ 记住密码：DPAPI 加密落盘、按账号大小写不敏感读取
                reload.Remember("admin");
                reload.SavePassword("admin", "s3cret-密码");
                string pwdFile = Path.Combine(dir, LoginHistoryStore.RememberedFilePrefix + "admin.dat");
                True("记住密码文件已生成（remembered_admin.dat）", File.Exists(pwdFile));
                True("记住密码文件不是明文",
                    !Encoding.UTF8.GetString(File.ReadAllBytes(pwdFile)).Contains("s3cret"));
                string pwd;
                True("读取记住密码成功（账号忽略大小写）", reload.TryLoadPassword("Admin", out pwd));
                Equal("记住密码内容一致", "s3cret-密码", pwd);

                // ⑦ dev 不保存密码；dev 残留文件被清掉
                reload.SavePassword("dev", "dev-pwd");
                string devFile = Path.Combine(dir, LoginHistoryStore.RememberedFilePrefix + "dev.dat");
                True("dev 不生成记住密码文件", !File.Exists(devFile));
                True("dev 读取记住密码恒失败", !reload.TryLoadPassword("dev", out pwd));
                File.WriteAllText(devFile, "stale");
                reload.ClearDevResidue();
                True("ClearDevResidue 清掉 dev 残留文件", !File.Exists(devFile));

                // ⑧ 文件内账号不匹配 / 文件损坏 → 当没记住
                string bobFile = Path.Combine(dir, LoginHistoryStore.RememberedFilePrefix + "bob.dat");
                File.Copy(pwdFile, bobFile);
                True("被改名的记住密码文件不匹配（bob）", !reload.TryLoadPassword("bob", out pwd));
                File.WriteAllBytes(bobFile, new byte[] { 1, 2, 3 });
                True("损坏的记住密码文件按未记住处理", !reload.TryLoadPassword("bob", out pwd));

                // ⑨ 统计 / 清密码 / 删除历史
                True("CountRememberedPasswords 只数历史中的账号", reload.CountRememberedPasswords() == 1);
                reload.ClearPassword("admin");
                True("ClearPassword 删除文件", !File.Exists(pwdFile));
                True("删除后读取失败", !reload.TryLoadPassword("admin", out pwd));
                reload.Forget("admin");
                True("Forget 移除账号", !ListContains(reload.UserNames, "admin"));

                // ⑩ 旧历史文件含 dev：加载时自动过滤，上次登录回落到合法账号
                string dirtyPath = Path.Combine(dir, "dirty.json");
                File.WriteAllText(dirtyPath,
                    "{\"LastUserName\":\"dev\",\"UserNames\":[\"dev\",\"admin\",\"DEV\",\"operator1\"]}",
                    new UTF8Encoding(false));
                LoginHistoryStore dirty = new LoginHistoryStore(dirtyPath);
                Equal("脏历史过滤 dev 后上次登录回落", "admin", dirty.LastUserName);
                Equal("脏历史过滤 dev 后只剩合法账号", "2", dirty.UserNames.Count.ToString());

                // ⑪ 非法账号名不保存密码
                dirty.SavePassword("bad name", "x");
                string badFile = Path.Combine(dir, LoginHistoryStore.RememberedFilePrefix + "bad name.dat");
                True("非法账号名不写密码文件", !File.Exists(badFile));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static bool ListContains(IReadOnlyList<string> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>测试用假读写器客户端：设天线一律成功应答，盘存返回结束帧，记录每次设的天线号。</summary>
        private sealed class FakeReaderClient : IReaderClient
        {
            private readonly ReaderConfig _config;
            private readonly FrameFormatSettings _format;
            private readonly ReaderFrame _ack;
            private readonly ReaderFrame _end;
            private readonly ReaderFrame _tagFrame;
            private readonly object _gate = new object();
            private readonly List<int> _antennas = new List<int>();
            private int _inventoryCalls;

            public FakeReaderClient(ReaderConfig config, FrameFormatSettings format)
            {
                _config = config;
                _format = format;
                _ack = ReaderFrame.Parse(Hex("A0 04 01 74 10 D7"), format);
                _end = ReaderFrame.Parse(Hex("A0 0A 01 8B 00 00 00 00 00 00 00 CA"), format);
                // 合法标签帧：FreqAnt=01（天线 1）PC=3000 EPC=E20034120133FE0001533435 RSSI=-50dBm
                _tagFrame = ReaderFrame.Parse(
                    Hex("A0 13 01 8B 01 30 00 E2 00 34 12 01 33 FE 00 01 53 34 35 4F 2A"), format);
            }

            /// <summary>true = 设天线命令一律无应答（模拟回包丢失）。</summary>
            public bool FailSetAntenna { get; set; }

            /// <summary>true = 盘存返回一条标签帧（天线 1）并回调 onFrame。</summary>
            public bool TagOnInventory { get; set; }

            public int InventoryCount { get { lock (_gate) return _inventoryCalls; } }

            public ReaderConfig Config { get { return _config; } }
            public bool IsConnected { get { return true; } }
            public event EventHandler<bool> ConnectionChanged { add { } remove { } }
            public event EventHandler<ReaderFrameIssueEventArgs> FrameIssue { add { } remove { } }
            public event EventHandler<ReaderFrameEventArgs> FrameArrived { add { } remove { } }
            public event EventHandler<string> Notice { add { } remove { } }

            public bool EnsureConnected() { return true; }

            public ReaderFrame Transact(byte[] frame, byte command, int timeoutMs)
            {
                ReaderFrame parsed = ReaderFrame.Parse(frame, _format);
                if (parsed != null && parsed.Command == 0x74 && parsed.Data != null && parsed.Data.Length > 0)
                {
                    lock (_gate) _antennas.Add(parsed.Data[0]);
                    if (FailSetAntenna) return null;
                }
                return _ack;
            }

            public List<ReaderFrame> TransactMulti(byte[] frame, byte command, int timeoutMs,
                Func<ReaderFrame, bool> endPredicate, Action<ReaderFrame> onFrame = null)
            {
                lock (_gate) _inventoryCalls++;
                if (TagOnInventory && _tagFrame != null)
                {
                    if (onFrame != null) onFrame(_tagFrame);
                    return new List<ReaderFrame> { _tagFrame, _end };
                }
                return new List<ReaderFrame> { _end };
            }

            public bool SendOnly(byte[] frame) { return true; }
            public void Disconnect() { }
            public string LastError { get { return null; } }
            public void Dispose() { }

            public int[] AntennaSnapshot()
            {
                lock (_gate) return _antennas.ToArray();
            }

            public void ClearAntennas()
            {
                lock (_gate) _antennas.Clear();
            }
        }

        // ==================== 断言工具 ====================

        private static byte[] Build(string template, int address, ReaderSettings reader,
            FrameFormatSettings format, IFrameChecksum checksum)
        {
            string error;
            return ReaderCommandSet.BuildFrame(template,
                ReaderCommandSet.BaseVariables(address, reader), format, checksum, out error);
        }

        private static byte[] Hex(string text)
        {
            byte[] bytes;
            if (!HexTemplate.TryParseBytes(text, out bytes))
                throw new InvalidOperationException("测试数据不是合法十六进制：" + text);
            return bytes;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static void Section(string name, Action test)
        {
            Console.WriteLine();
            Console.WriteLine("== " + name + " ==");

            try
            {
                test();
            }
            catch (Exception ex)
            {
                Fail(name + " 抛异常：" + ex.Message);
            }
        }

        private static void True(string name, bool condition)
        {
            if (condition) Pass(name); else Fail(name);
        }

        private static void Equal(string name, string expected, string actual)
        {
            if (string.Equals(expected, actual, StringComparison.Ordinal)) Pass(name);
            else Fail(name + "（期望 [" + expected + "]，实际 [" + actual + "]）");
        }

        private static void EqualHex(string name, string expected, byte[] actual)
        {
            string text = actual == null ? "<null>" : HexTemplate.ToHex(actual);
            if (string.Equals(expected, text, StringComparison.OrdinalIgnoreCase)) Pass(name);
            else Fail(name + "（期望 [" + expected + "]，实际 [" + text + "]）");
        }

        private static void Pass(string name)
        {
            _passed++;
            Console.WriteLine("  PASS  " + name);
        }

        private static void Fail(string name)
        {
            _failed++;
            Console.WriteLine("  FAIL  " + name);
        }
    }
}
