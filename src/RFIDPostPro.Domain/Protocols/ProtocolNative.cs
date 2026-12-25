using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RFIDPostPro.Domain.Protocols
{
    /// <summary>
    /// KxSecurityNative.dll 协议核心导出（序号 16~24）的唯一托管入口。
    ///
    /// <para>
    /// 【为什么放 Domain 且直接 P/Invoke】协议类（<see cref="MesMessageCodec"/> /
    /// <see cref="ReaderFrame"/> / <see cref="FrameChecksum"/> / <see cref="TagReplyParser"/>）
    /// 就在 Domain 层。协议算法下沉 native 后托管侧不再保留算法实现（避免双份实现漂移，
    /// 也避免「patch 授权后重写一遍托管算法」绕过）。Domain 仍不引任何第三方库，只是多了
    /// kernel32 的 LoadLibraryEx/GetProcAddress（与库 KxNative 相同做法：绝对路径加载 +
    /// .def 序号 NONAME 取指针）。
    /// </para>
    ///
    /// <para>
    /// 【失败语义】native 未加载 / 版本过旧（缺序号）/ Guard 失败（-6）一律返回错误或空结果，
    /// 绝不静默回落托管算法（发布包少带 DLL 或文件被改时宁可协议不工作，也不给绕过留后门）。
    /// </para>
    /// </summary>
    internal static class ProtocolNative
    {
        internal const int Ok = 0;
        internal const int ErrIntegrity = -6;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddressOrdinal(IntPtr hModule, IntPtr ordinal);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MesRenderFn(int featureId, ulong nonce, IntPtr token, int tokenLen,
            IntPtr templateUtf8, IntPtr varsBlob, int varsLen, IntPtr outUtf8, int outCap, out int outLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MesAppendLineEndingFn(IntPtr lineUtf8, IntPtr lineEndingRaw,
            IntPtr outUtf8, int outCap, out int outLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MesClassifyReplyFn(IntPtr lineUtf8, IntPtr successKw, IntPtr failKw, int echoMode,
            int hasInFlight, long inFlightSeq, IntPtr inCarrier, IntPtr inStation,
            out int outResult, out int outHasIds,
            IntPtr outCarrier, int carrierCap, IntPtr outStation, int stationCap,
            IntPtr outRaw, int rawCap, out int outRawLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MesParseEchoFn(IntPtr lineUtf8, out int outResult, out int outHasIds,
            IntPtr outCarrier, int carrierCap, IntPtr outStation, int stationCap,
            IntPtr outRaw, int rawCap, out int outRawLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ChecksumFn(int algo, IntPtr data, int offset, int count, IntPtr outTwo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FrameParseFn(IntPtr frame, int frameLen, IntPtr headerSet, int headerSetLen, int hasHeader,
            int lengthIndex, int lengthOffset, int commandIndex, int addressIndex,
            int prefixLength, int checksumSize, int minFrameLength,
            out int outLength, out int outAddress, out int outCommand,
            IntPtr outData, int dataCap, out int outDataLen,
            IntPtr outChecksum, int checksumCap);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FrameBuildFn(int address, int command, IntPtr data, int dataLen,
            int hasHeader, int header, int lengthIndex, int lengthOffset,
            int commandIndex, int addressIndex, int prefixLength, int checksumStart,
            int checksumSize, int algo, IntPtr outBuf, int outCap, out int outLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TagClassifyFn(IntPtr data, int dataLen, int command, int replyXor,
            int leadBytes, int tailBytes, int epcFromPc, int pcByte,
            int minTagLen, int tagLenEven, IntPtr endLens, int endCnt, IntPtr errLens, int errCnt,
            int inventoryCmd, int fastCmd, out int outKind);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TagParseFn(IntPtr data, int dataLen, int leadBytes, int tailBytes,
            int epcFromPc, int pcByte, int antennaByte, int antennaMask, int antennaOffset,
            int rssiByte, int rssiHighBit, int rssiBase, int currentAntenna,
            IntPtr outEpcHex, int epcCap, out int outAntenna, out int outRssi);

        private static MesRenderFn _render;
        private static MesAppendLineEndingFn _appendLineEnding;
        private static MesClassifyReplyFn _classifyReply;
        private static MesParseEchoFn _parseEcho;
        private static ChecksumFn _checksum;
        private static FrameParseFn _frameParse;
        private static FrameBuildFn _frameBuild;
        private static TagClassifyFn _tagClassify;
        private static TagParseFn _tagParse;

        internal static bool IsLoaded { get; private set; }

        static ProtocolNative()
        {
            IsLoaded = false;
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory ?? "";
                if (dir.Length > 0 && !dir.EndsWith("\\", StringComparison.Ordinal)) dir += "\\";
                IntPtr module = LoadLibraryExW(dir + "KxSecurityNative.dll", IntPtr.Zero, 0x1100);
                if (module == IntPtr.Zero) return;
                _render = Resolve<MesRenderFn>(module, 16);
                _appendLineEnding = Resolve<MesAppendLineEndingFn>(module, 17);
                _classifyReply = Resolve<MesClassifyReplyFn>(module, 18);
                _parseEcho = Resolve<MesParseEchoFn>(module, 19);
                _checksum = Resolve<ChecksumFn>(module, 20);
                _frameParse = Resolve<FrameParseFn>(module, 21);
                _frameBuild = Resolve<FrameBuildFn>(module, 22);
                _tagClassify = Resolve<TagClassifyFn>(module, 23);
                _tagParse = Resolve<TagParseFn>(module, 24);
                if (_render == null || _appendLineEnding == null || _classifyReply == null ||
                    _parseEcho == null || _checksum == null || _frameParse == null ||
                    _frameBuild == null || _tagClassify == null || _tagParse == null)
                    return;
                IsLoaded = true;
            }
            catch (Exception)
            {
                IsLoaded = false;
            }
        }

        private static T Resolve<T>(IntPtr module, int ordinal) where T : class
        {
            try
            {
                IntPtr p = GetProcAddressOrdinal(module, new IntPtr(ordinal));
                if (p == IntPtr.Zero) return null;
                return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- 封送辅助 ----
        private static byte[] Utf8(string s)
        {
            return s == null ? null : Encoding.UTF8.GetBytes(s);
        }

        private static IntPtr PinBytes(byte[] data, out GCHandle h)
        {
            if (data == null || data.Length == 0)
            {
                // 空数组也要给一个非空指针（避免 native 把 NULL 当缺省）
                h = GCHandle.Alloc(Array.Empty<byte>(), GCHandleType.Pinned);
                return h.AddrOfPinnedObject();
            }
            h = GCHandle.Alloc(data, GCHandleType.Pinned);
            return h.AddrOfPinnedObject();
        }

        private static void FreeHandle(ref GCHandle h)
        {
            if (h.IsAllocated) h.Free();
            h = default(GCHandle);
        }

        private static string ReadCString(byte[] buf)
        {
            if (buf == null) return null;
            int n = 0;
            while (n < buf.Length && buf[n] != 0) n++;
            return Encoding.UTF8.GetString(buf, 0, n);
        }

        // ---- MES ----
        internal static string MesRender(int featureId, ulong nonce, byte[] token, string template, byte[] varsBlob)
        {
            if (!IsLoaded) return null;
            byte[] tmplBytes = Utf8(template);
            byte[] outBuf = new byte[65536];
            GCHandle hTok = default(GCHandle), hTmpl = default(GCHandle), hVars = default(GCHandle), hOut = default(GCHandle);
            try
            {
                IntPtr pTok = PinBytes(token, out hTok);
                IntPtr pTmpl = PinBytes(tmplBytes, out hTmpl);
                IntPtr pVars = PinBytes(varsBlob, out hVars);
                hOut = GCHandle.Alloc(outBuf, GCHandleType.Pinned);
                int outLen;
                int rc = _render(featureId, nonce, pTok, token == null ? 0 : token.Length,
                    pTmpl, pVars, varsBlob == null ? 0 : varsBlob.Length,
                    hOut.AddrOfPinnedObject(), outBuf.Length, out outLen);
                if (rc != Ok) return null;
                return ReadCString(outBuf);
            }
            catch (Exception) { return null; }
            finally
            {
                FreeHandle(ref hTok); FreeHandle(ref hTmpl); FreeHandle(ref hVars); FreeHandle(ref hOut);
            }
        }

        internal static string MesAppendLineEnding(string line, string lineEndingRaw)
        {
            if (!IsLoaded) return null;
            byte[] bLine = Utf8(line);
            byte[] bRaw = Utf8(lineEndingRaw);
            byte[] outBuf = new byte[65536];
            GCHandle hLine = default(GCHandle), hRaw = default(GCHandle), hOut = default(GCHandle);
            try
            {
                IntPtr pLine = PinBytes(bLine, out hLine);
                IntPtr pRaw = PinBytes(bRaw, out hRaw);
                hOut = GCHandle.Alloc(outBuf, GCHandleType.Pinned);
                int outLen;
                int rc = _appendLineEnding(pLine, pRaw, hOut.AddrOfPinnedObject(), outBuf.Length, out outLen);
                if (rc != Ok) return null;
                return ReadCString(outBuf);
            }
            catch (Exception) { return null; }
            finally
            {
                FreeHandle(ref hLine); FreeHandle(ref hRaw); FreeHandle(ref hOut);
            }
        }

        internal static bool MesClassifyReply(string line, string successKeywords, string failureKeywords,
            int echoMode, bool hasInFlight, long inFlightSeq, string inCarrier, string inStation,
            out int result, out bool hasIds, out string carrier, out string station, out string raw)
        {
            result = 0; hasIds = false; carrier = null; station = null; raw = null;
            if (!IsLoaded) return false;
            byte[] bLine = Utf8(line ?? "");
            byte[] bS = Utf8(successKeywords);
            byte[] bF = Utf8(failureKeywords);
            byte[] bC = Utf8(inCarrier);
            byte[] bSt = Utf8(inStation);
            byte[] oCar = new byte[4096];
            byte[] oSta = new byte[4096];
            byte[] oRaw = new byte[65536];
            GCHandle hLine = default(GCHandle), hS = default(GCHandle), hF = default(GCHandle),
                hC = default(GCHandle), hSt = default(GCHandle), hOCar = default(GCHandle),
                hOSta = default(GCHandle), hORaw = default(GCHandle);
            try
            {
                IntPtr pLine = PinBytes(bLine, out hLine);
                IntPtr pS = PinBytes(bS, out hS);
                IntPtr pF = PinBytes(bF, out hF);
                IntPtr pC = PinBytes(bC, out hC);
                IntPtr pSt = PinBytes(bSt, out hSt);
                hOCar = GCHandle.Alloc(oCar, GCHandleType.Pinned);
                hOSta = GCHandle.Alloc(oSta, GCHandleType.Pinned);
                hORaw = GCHandle.Alloc(oRaw, GCHandleType.Pinned);
                int res, ids, rawLen;
                int rc = _classifyReply(pLine, pS, pF, echoMode, hasInFlight ? 1 : 0, inFlightSeq, pC, pSt,
                    out res, out ids,
                    hOCar.AddrOfPinnedObject(), oCar.Length,
                    hOSta.AddrOfPinnedObject(), oSta.Length,
                    hORaw.AddrOfPinnedObject(), oRaw.Length, out rawLen);
                if (rc != Ok) return false;
                result = res;
                hasIds = ids != 0;
                carrier = ReadCString(oCar);
                station = ReadCString(oSta);
                raw = ReadCString(oRaw);
                return true;
            }
            catch (Exception) { return false; }
            finally
            {
                FreeHandle(ref hLine); FreeHandle(ref hS); FreeHandle(ref hF);
                FreeHandle(ref hC); FreeHandle(ref hSt); FreeHandle(ref hOCar);
                FreeHandle(ref hOSta); FreeHandle(ref hORaw);
            }
        }

        internal static bool MesParseEcho(string line, out int result, out bool hasIds,
            out string carrier, out string station, out string raw)
        {
            result = 0; hasIds = false; carrier = null; station = null; raw = null;
            if (!IsLoaded) return false;
            byte[] bLine = Utf8(line ?? "");
            byte[] oCar = new byte[4096];
            byte[] oSta = new byte[4096];
            byte[] oRaw = new byte[65536];
            GCHandle hLine = default(GCHandle), hOCar = default(GCHandle), hOSta = default(GCHandle), hORaw = default(GCHandle);
            try
            {
                IntPtr pLine = PinBytes(bLine, out hLine);
                hOCar = GCHandle.Alloc(oCar, GCHandleType.Pinned);
                hOSta = GCHandle.Alloc(oSta, GCHandleType.Pinned);
                hORaw = GCHandle.Alloc(oRaw, GCHandleType.Pinned);
                int res, ids, rawLen;
                int rc = _parseEcho(pLine, out res, out ids,
                    hOCar.AddrOfPinnedObject(), oCar.Length,
                    hOSta.AddrOfPinnedObject(), oSta.Length,
                    hORaw.AddrOfPinnedObject(), oRaw.Length, out rawLen);
                if (rc != Ok) return false;
                result = res;
                hasIds = ids != 0;
                carrier = ReadCString(oCar);
                station = ReadCString(oSta);
                raw = ReadCString(oRaw);
                return true;
            }
            catch (Exception) { return false; }
            finally
            {
                FreeHandle(ref hLine); FreeHandle(ref hOCar); FreeHandle(ref hOSta); FreeHandle(ref hORaw);
            }
        }

        // ---- 帧校验 / 帧拆装 / 标签解析 ----
        internal static int Checksum(int algo, byte[] data, int offset, int count, byte[] outTwo)
        {
            if (!IsLoaded || outTwo == null || outTwo.Length < 2) return ErrIntegrity;
            GCHandle hData = default(GCHandle), hOut = default(GCHandle);
            try
            {
                IntPtr pData = PinBytes(data, out hData);
                hOut = GCHandle.Alloc(outTwo, GCHandleType.Pinned);
                return _checksum(algo, pData, offset, count, hOut.AddrOfPinnedObject());
            }
            catch (Exception) { return ErrIntegrity; }
            finally
            {
                FreeHandle(ref hData); FreeHandle(ref hOut);
            }
        }

        internal static int FrameParse(byte[] frame, byte[] headerSet, bool hasHeader,
            int lengthIndex, int lengthOffset, int commandIndex, int addressIndex,
            int prefixLength, int checksumSize, int minFrameLength,
            out int length, out int address, out int command, out byte[] data, out byte[] checksum)
        {
            length = 0; address = 0; command = 0; data = null; checksum = null;
            if (!IsLoaded) return ErrIntegrity;
            int frameLen = frame == null ? 0 : frame.Length;
            byte[] outData = new byte[Math.Max(1, frameLen)];
            byte[] outChk = new byte[2];
            GCHandle hFrame = default(GCHandle), hHeader = default(GCHandle), hOutData = default(GCHandle), hOutChk = default(GCHandle);
            try
            {
                IntPtr pFrame = PinBytes(frame, out hFrame);
                IntPtr pHeader = PinBytes(headerSet, out hHeader);
                hOutData = GCHandle.Alloc(outData, GCHandleType.Pinned);
                hOutChk = GCHandle.Alloc(outChk, GCHandleType.Pinned);
                int outLength, outAddress, outCommand, outDataLen;
                int rc = _frameParse(pFrame, frameLen, pHeader, headerSet == null ? 0 : headerSet.Length, hasHeader ? 1 : 0,
                    lengthIndex, lengthOffset, commandIndex, addressIndex,
                    prefixLength, checksumSize, minFrameLength,
                    out outLength, out outAddress, out outCommand,
                    hOutData.AddrOfPinnedObject(), outData.Length, out outDataLen,
                    hOutChk.AddrOfPinnedObject(), outChk.Length);
                if (rc != Ok) return rc;
                length = outLength;
                address = outAddress;
                command = outCommand;
                data = new byte[outDataLen];
                if (outDataLen > 0) Array.Copy(outData, 0, data, 0, outDataLen);
                checksum = new byte[checksumSize];
                if (checksumSize > 0) Array.Copy(outChk, 0, checksum, 0, checksumSize);
                return Ok;
            }
            catch (Exception) { return ErrIntegrity; }
            finally
            {
                FreeHandle(ref hFrame); FreeHandle(ref hHeader); FreeHandle(ref hOutData); FreeHandle(ref hOutChk);
            }
        }

        internal static int FrameBuild(byte[] data, int address, int command,
            bool hasHeader, int header, int lengthIndex, int lengthOffset,
            int commandIndex, int addressIndex, int prefixLength, int checksumStart,
            int checksumSize, int algo, out byte[] frame)
        {
            frame = null;
            if (!IsLoaded) return ErrIntegrity;
            int dataLen = data == null ? 0 : data.Length;
            int total = prefixLength + dataLen + checksumSize;
            if (total <= 0 || total > ReaderFrame.MaxFrameLength) return -1;
            byte[] outBuf = new byte[total];
            GCHandle hData = default(GCHandle), hOut = default(GCHandle);
            try
            {
                IntPtr pData = PinBytes(data, out hData);
                hOut = GCHandle.Alloc(outBuf, GCHandleType.Pinned);
                int outLen;
                int rc = _frameBuild(address, command, pData, dataLen,
                    hasHeader ? 1 : 0, header, lengthIndex, lengthOffset,
                    commandIndex, addressIndex, prefixLength, checksumStart,
                    checksumSize, algo, hOut.AddrOfPinnedObject(), outBuf.Length, out outLen);
                if (rc != Ok) return rc;
                frame = new byte[outLen];
                Array.Copy(outBuf, 0, frame, 0, outLen);
                return Ok;
            }
            catch (Exception) { return ErrIntegrity; }
            finally
            {
                FreeHandle(ref hData); FreeHandle(ref hOut);
            }
        }

        internal static int TagClassify(byte[] data, int command, int replyXor,
            int leadBytes, int tailBytes, int epcFromPc, int pcByte, int minTagLen, int tagLenEven,
            int[] endLens, int[] errLens, int inventoryCmd, int fastCmd, out int kind)
        {
            kind = 0;
            if (!IsLoaded) return ErrIntegrity;
            GCHandle hData = default(GCHandle), hEnd = default(GCHandle), hErr = default(GCHandle);
            try
            {
                IntPtr pData = PinBytes(data, out hData);
                IntPtr pEnd = PinIntArray(endLens, out hEnd);
                IntPtr pErr = PinIntArray(errLens, out hErr);
                int k;
                int rc = _tagClassify(pData, data == null ? 0 : data.Length, command, replyXor,
                    leadBytes, tailBytes, epcFromPc, pcByte, minTagLen, tagLenEven,
                    pEnd, endLens == null ? 0 : endLens.Length,
                    pErr, errLens == null ? 0 : errLens.Length,
                    inventoryCmd, fastCmd, out k);
                if (rc != Ok) return rc;
                kind = k;
                return Ok;
            }
            catch (Exception) { return ErrIntegrity; }
            finally
            {
                FreeHandle(ref hData); FreeHandle(ref hEnd); FreeHandle(ref hErr);
            }
        }

        private static IntPtr PinIntArray(int[] arr, out GCHandle h)
        {
            if (arr == null || arr.Length == 0)
            {
                h = GCHandle.Alloc(Array.Empty<int>(), GCHandleType.Pinned);
                return h.AddrOfPinnedObject();
            }
            h = GCHandle.Alloc(arr, GCHandleType.Pinned);
            return h.AddrOfPinnedObject();
        }

        internal static int TagParse(byte[] data,
            int leadBytes, int tailBytes, int epcFromPc, int pcByte,
            int antennaByte, int antennaMask, int antennaOffset,
            int rssiByte, int rssiHighBit, int rssiBase, int currentAntenna,
            out string epcHex, out int antenna, out int rssi)
        {
            epcHex = null; antenna = 0; rssi = int.MinValue;
            if (!IsLoaded) return ErrIntegrity;
            byte[] eb = new byte[4096];
            GCHandle hData = default(GCHandle), hOutEpc = default(GCHandle);
            try
            {
                IntPtr pData = PinBytes(data, out hData);
                hOutEpc = GCHandle.Alloc(eb, GCHandleType.Pinned);
                int ant, rssiOut;
                int rc = _tagParse(pData, data == null ? 0 : data.Length, leadBytes, tailBytes, epcFromPc, pcByte,
                    antennaByte, antennaMask, antennaOffset, rssiByte, rssiHighBit, rssiBase, currentAntenna,
                    hOutEpc.AddrOfPinnedObject(), eb.Length, out ant, out rssiOut);
                if (rc != Ok) return rc;
                epcHex = ReadCString(eb);
                antenna = ant;
                rssi = rssiOut;
                return Ok;
            }
            catch (Exception) { return ErrIntegrity; }
            finally
            {
                FreeHandle(ref hData); FreeHandle(ref hOutEpc);
            }
        }
    }
}
