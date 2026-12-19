using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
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
            Section("运行日志（十进制）", OperationLogTests);
            Section("配置 JSON 往返", ConfigTests);
            Section("在场跟踪与上报策略", PresenceTests);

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
            padRecord.StationId = "0006_1";
            Equal("端到端出工位报文", "@X0028&0006_1:OK",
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

            // 出工位号带 _1（2026-12-17 上海现场确认：_1 是出工位，不是重发后缀）
            record.StationId = "4107_1";
            Equal("出工位报文", "@X1351&4107_1:OK", MesMessageCodec.BuildUpText(record, mes, 3));
            MesReply outOk = MesMessageCodec.ClassifyReply("REC@X1351&4107_1:OK", mes, record);
            True("出工位回显命中", outOk != null && outOk.Result == MesResult.Rec);

            MesReply echoOut = MesMessageCodec.ParseEcho("REC@X1351&4107_1:OK");
            True("回显解析保留 _1", echoOut != null && echoOut.StationId == "4107_1");

            record.StationId = "4107";
            MesReply prefixClash = MesMessageCodec.ClassifyReply("REC@X1351&4107_1:OK", mes, record);
            True("4107_1 的应答不误认成 4107", prefixClash == null);
            record.StationId = "0003";

            // 默认工位号格式：4 位数字，允许出工位 _n 后缀
            BusinessSettings biz = new BusinessSettings();
            True("工位号 4107 通过", biz.IsValidStationId("4107"));
            True("出工位号 4107_1 通过", biz.IsValidStationId("4107_1"));
            True("工位号 4107_1_1 被拒", !biz.IsValidStationId("4107_1_1"));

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

            // 发送行：TCP / 串口按配置补行结束符（默认 CRLF）；已带不重复、留空不补
            MesSettings lineMes = new MesSettings();
            Equal("默认发送带 CRLF", "@X1351&0003:OK\r\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
            Equal("已带结束符不重复", "@X1351&0003:OK\r\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK\r\n", lineMes));
            lineMes.LineEnding = "\\n";
            Equal("自定义发送行结束符 LF", "@X1351&0003:OK\n",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
            lineMes.LineEnding = "";
            Equal("行结束符留空不补", "@X1351&0003:OK",
                MesMessageCodec.WithLineEnding("@X1351&0003:OK", lineMes));
        }

        // ==================== MES 自测 ====================

        private static void MesSelfTestTests()
        {
            // ---- 组装口径：与生产 SendLine 一致（默认 CRLF）----
            MesSelfTestOptions options = new MesSelfTestOptions();
            options.Host = "127.0.0.1";
            options.Port = 6001;
            options.MessageText = "@X1351&0003:OK";

            Equal("自测发送文本带 CRLF", "@X1351&0003:OK\r\n", MesSelfTest.BuildPayloadText(options));
            Equal("自测发送 HEX 末尾 0D 0A", "0D 0A", LastTwoBytesHex(MesSelfTest.BuildPayloadBytes(options)));
            Equal("行结束符说明", "\\r\\n（0D 0A）", MesSelfTest.DescribeEnding(MesSelfTest.ResolveLineEndingText(options)));
            Equal("空行结束符说明", "无（不带换行）", MesSelfTest.DescribeEnding(""));

            options.LineEndingText = "\\n";
            Equal("自测发送文本 LF", "@X1351&0003:OK\n", MesSelfTest.BuildPayloadText(options));
            options.LineEndingText = "";
            Equal("自测发送文本不带换行", "@X1351&0003:OK", MesSelfTest.BuildPayloadText(options));
            options.LineEndingText = "\\r\\n";

            // ---- 本地回环：默认通过；发送字节与预期一致 ----
            MesSelfTestResult loopOk = MesSelfTest.RunLoopback(options);
            True("回环默认通过", loopOk.Success && loopOk.Tag == MesSelfTest.TagLoopbackOk
                                 && loopOk.Level == MesSelfTestLevel.Pass);
            True("回环步骤数 5", loopOk.Steps.Count == 5);
            True("回环发送字节与预期一致", SameBytes(loopOk.SentBytes, MesSelfTest.BuildPayloadBytes(options)));

            // 不带换行：回环能通但结论是注意（多数 MES 按行读，不能报"全过"）
            MesSelfTestOptions noEnding = Clone(options);
            noEnding.LineEndingText = "";
            MesSelfTestResult loopNoEnding = MesSelfTest.RunLoopback(noEnding);
            True("回环无换行给注意", !loopNoEnding.Success && loopNoEnding.Tag == MesSelfTest.TagLoopbackOkNoEnding
                                     && loopNoEnding.Level == MesSelfTestLevel.Warn);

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
            List<MesProbeVariant> variants = MesProbeRunner.BuildDefaultVariants("1871", "0013", "\r\n");
            True("默认变体 7 组（对照组 + 6 种格式）", variants.Count == 7
                                                      && variants[0].Key == MesProbeRunner.KeyControl
                                                      && variants[1].Payload.Length > 0);
            Equal("第 1 组与生产报文一致", "@X1871&0013:OK\r\n",
                Encoding.ASCII.GetString(variants[1].Payload));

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

        // ==================== 运行日志（十进制） ====================

        private static void OperationLogTests()
        {
            ReadRecord r = new ReadRecord();
            r.CarrierId = "0028";
            r.StationId = "0006_1";
            r.ReaderName = "设备一";
            r.Antenna = 3;

            Equal("读到标签日志（十进制）", "读到标签：X0028 @ 0006_1（设备一/天线3）",
                OperationLog.FormatTagRead(r, true));
            Equal("闸门关闭时读到标签日志", "读到标签：X0028 @ 0006_1（设备一/天线3）（未上报：上报闸门关闭）",
                OperationLog.FormatTagRead(r, false));
            r.Direction = ReadDirection.Out;
            Equal("离开记录日志", "离开记录：X0028 @ 0006_1（设备一/天线3）",
                OperationLog.FormatTagRead(r, true));
            r.Direction = ReadDirection.In;

            Equal("上传数据日志", "上传数据 @X0028&0006_1:OK",
                OperationLog.FormatUpload("@X0028&0006_1:OK", false));
            Equal("重发数据日志", "重发数据 @X0028&0006_1:OK",
                OperationLog.FormatUpload("@X0028&0006_1:OK", true));
            Equal("服务器回复日志", "服务器回复数据  REC@X0028&0006_1:OK",
                OperationLog.FormatMesReply("REC@X0028&0006_1:OK"));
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
                original.Reader.Devices[0].Antennas[0].StationId = "0003";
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
                Equal("映射往返", "0003", loaded.Reader.Devices[0].Antennas[0].StationId);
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
