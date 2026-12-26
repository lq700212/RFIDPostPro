extern alias kx;
using System;
using System.IO;
using System.Management;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Gate = kx::Kaleidoscope.Security.LicenseGate;
using Codec = kx::Kaleidoscope.Security.LicenseCodec;
using LicenseState = kx::Kaleidoscope.Security.LicenseState;
using LocalIssuer = Kaleidoscope.Security.LicenseIssuerCore;
using LocalCodec = Kaleidoscope.Security.LicenseCodec;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;

namespace LicenseNativeTests
{
    internal static class Program
    {
        private static int _pass;
        private static int _fail;
        private static string _repoRoot;

        private static void Check(bool cond, string name, string detail = "")
        {
            if (cond) { _pass++; Console.WriteLine("  PASS  " + name); }
            else { _fail++; Console.WriteLine("  FAIL  " + name + (detail.Length > 0 ? " :: " + detail : "")); }
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "RFIDPostPro.sln"))) return dir;
                dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/'));
            }
            return null;
        }

        private static string FindKeyFile(string root)
        {
            string dir = Path.Combine(root, "tools", "LicenseIssuer");
            if (!Directory.Exists(dir)) return null;
            foreach (string f in Directory.GetFiles(dir))
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                if (n == "readme.md" || n == "licenseissuer.exe") continue;
                return f;
            }
            return null;
        }

        // 旧托管指纹实现（对照用，复制自旧 LicenseGate.CollectFingerprint）
        private static string ManagedFingerprint()
        {
            string machineGuid = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey k = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                {
                    if (k != null) machineGuid = Convert.ToString(k.GetValue("MachineGuid"));
                }
            }
            catch (Exception) { }
            if (string.IsNullOrWhiteSpace(machineGuid)) return null;

            string board = WmiFirst("SELECT SerialNumber FROM Win32_BaseBoard", "SerialNumber");
            string disk = WmiFirst("SELECT SerialNumber FROM Win32_DiskDrive", "SerialNumber");
            string cpu = WmiFirst("SELECT ProcessorId FROM Win32_Processor", "ProcessorId");
            string bp = string.IsNullOrWhiteSpace(board) ? "N/A" : board.Trim();
            string dp = string.IsNullOrWhiteSpace(disk) ? "N/A" : disk.Trim();
            string cp = string.IsNullOrWhiteSpace(cpu) ? "N/A" : cpu.Trim();
            string raw = "MG=" + machineGuid + "|MB=" + bp + "|DS=" + dp + "|CP=" + cp;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                return LocalCodec.BytesToHex(new byte[] { h[0], h[1], h[2], h[3] });
            }
        }

        private static string WmiFirst(string wql, string prop)
        {
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(wql))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        object v = obj[prop];
                        if (v != null) return v.ToString();
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        private static string ManagedChallenge(string fp8)
        {
            long era = (long)(DateTime.UtcNow.Date - new DateTime(2026, 1, 1)).TotalDays / 30;
            if (era < 0) era = 0;
            string raw = "FPR=" + (fp8 ?? "") + "|ERA|" + era.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                return LocalCodec.BytesToHex(new byte[] { h[0], h[1], h[2], h[3] });
            }
        }

        private static void DeleteRegTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch (Exception) { }
        }

        private static void Main()
        {
            Console.OutputEncoding = Encoding.UTF8;
            // 关掉 Debug 开发自动授权兜底，按真实状态机断言（与现场 Release 同口径）
            Environment.SetEnvironmentVariable("KX_DEV_LICENSE", "0");
            _repoRoot = FindRepoRoot();
            Check(_repoRoot != null, "定位仓库根目录");
            if (_repoRoot == null) { Summary(); return; }

            string token = Guid.NewGuid().ToString("N");
            string tmpDir = Path.Combine(Path.GetTempPath(), "rfid-license-test-" + token);
            Directory.CreateDirectory(tmpDir);

            // ---- 完整性注入（库 V2.11.7）：构建期注入到托管 IntegrityGuard 的 header/公钥
            //      必须与仓库 tools\IntegrityKey\integrity-pubkey.txt 一致且非历史共用公钥 ----
            string pubFilePath = Path.Combine(_repoRoot, "tools", "IntegrityKey", "integrity-pubkey.txt");
            string expectedPub = File.Exists(pubFilePath) ? File.ReadAllText(pubFilePath, Encoding.ASCII).Trim() : "";
            Type guardType = typeof(Gate).Assembly.GetType("Kaleidoscope.Security.IntegrityGuard");
            BindingFlags staticNonPublic = BindingFlags.Static | BindingFlags.NonPublic;
            string injectedHeader = guardType == null ? null : (string)guardType.GetField("Header", staticNonPublic).GetValue(null);
            string injectedPub = guardType == null ? null : (string)guardType.GetField("PubKeyB64", staticNonPublic).GetValue(null);
            Check(injectedHeader == "RFIDPOSTPRO-INTEGRITY-V1", "IntegrityGuard.Header 为项目专属 header", injectedHeader ?? "null");
            Check(expectedPub.Length == 96 && injectedPub == expectedPub,
                "IntegrityGuard.PubKeyB64 == tools\\IntegrityKey\\integrity-pubkey.txt（项目专属公钥）",
                "injected=" + (injectedPub ?? "null") + " file=" + expectedPub);
            string ini1 = Path.Combine(tmpDir, "state1.ini");
            string ini2 = Path.Combine(tmpDir, "state2.ini");
            string regRoot = @"Software\RFIDPostPro\_LicenseNativeTests_" + token;
            string regRootSub = @"RFIDPostPro\_LicenseNativeTests_" + token;

            try
            {
                Gate.HostProductId = Codec.ProductRfid;
                Gate.StateIniPathOverride = ini1;
                Gate.RegRootOverride = regRoot;

                // ---- 初始未激活 ----
                Gate.Refresh();
                Check(Gate.CurrentState == LicenseState.NotActivated, "空状态=NotActivated", Gate.CurrentState.ToString());
                Check(!Gate.IsProductionAllowed(), "空状态 IsProductionAllowed=false");
                Check(!Gate.CheckFeature(1), "空状态 CheckFeature(1)=false");
                ulong noGrantNonce; byte[] noGrantToken;
                Check(!Gate.TryIssueGrant(out noGrantNonce, out noGrantToken), "空状态 TryIssueGrant 被拒（无放行票据）");

                // ---- 令牌消费口径：未激活时普通组帧（预览/试算）可用，带令牌的上报组帧被拒 ----
                ReadRecord tokRec = new ReadRecord();
                tokRec.CarrierId = "1351";
                tokRec.StationId = "0003";
                MesSettings tokMes = new MesSettings();
                ulong badNonce;
                byte[] badToken;
                Check(!Gate.TryCheckFeatureWithToken(3, out badNonce, out badToken),
                    "未激活 TryCheckFeatureWithToken(3)=false");
                Check(MesMessageCodec.BuildUpText(tokRec, tokMes, 1) == "@X1351&0003:OK",
                    "未激活普通组帧仍可用（配置/试算）");
                Check(string.IsNullOrEmpty(MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, 123, new byte[16])),
                    "未激活带令牌上报组帧被拒");

                // ---- 指纹对照 ----
                string fp; string err;
                bool ok = Gate.TryGetFingerprint(out fp, out err);
                Check(ok && !string.IsNullOrEmpty(fp), "native 指纹采集", err ?? "");
                string managedFp = ManagedFingerprint();
                Check(managedFp != null && string.Equals(fp, managedFp, StringComparison.OrdinalIgnoreCase),
                    "native 指纹 == 旧托管指纹（逐字节）", "native=" + fp + " managed=" + managedFp);

                // ---- 挑战/设备码对照 ----
                string ch = Gate.NewChallenge();
                Check(ch == ManagedChallenge(fp), "native 挑战值 == 旧托管算法", "native=" + ch + " managed=" + ManagedChallenge(fp));
                string dev = Codec.BuildDeviceCode(Codec.ProductRfid, fp, ch);
                string devManaged = LocalCodec.BuildDeviceCode(LocalCodec.ProductRfid, fp, ch);
                Check(dev == devManaged, "native 设备码 == 旧托管设备码", "native=" + dev + " managed=" + devManaged);
                Check(dev.StartsWith("RFID-") && dev.Length == 5 + 8 + 1 + 8 + 1 + 4, "设备码格式 RFID-8-8-4", dev);

                // ---- 非法激活码 ----
                string bad = Gate.TryActivate("NOT-A-CODE", ch);
                Check(bad != null && bad.Contains("格式不正确"), "非法激活码提示格式不正确", bad ?? "null");

                // ---- 签发私钥在则跑全链路 ----
                string keyFile = FindKeyFile(_repoRoot);
                bool hasKey = keyFile != null;
                if (hasKey)
                {
                    LocalIssuer.KeyFilePath = keyFile;
                    hasKey = LocalIssuer.HasPrivateKey();
                }
                if (!hasKey)
                {
                    Console.WriteLine("  SKIP  未找到本机签发私钥：跳过真实激活全链路用例");
                }
                else
                {
                    // 错误产品码（HUAJI 前缀）→ 产品隔离拒绝
                    string huaDev = LocalCodec.BuildDeviceCode(LocalCodec.ProductHuaJiVision, fp, ch);
                    ushort pid; string pf; string pc;
                    string huaCode = LocalIssuer.IssueActivationCode(huaDev, true, 0, null, out pid, out pf, out pc);
                    string mHua = Gate.TryActivate(huaCode, ch);
                    Check(mHua != null && mHua.Contains("HJVision") && mHua.Contains("RFIDPostPro"), "产品隔离：HUAJI 码不能激活 RFIDPostPro", mHua ?? "null");
                    Check(Gate.CurrentState == LicenseState.NotActivated, "产品隔离失败后仍 NotActivated");

                    // 指纹不符的码（fake fp）
                    string fakeDev = LocalCodec.BuildDeviceCode(LocalCodec.ProductRfid, "A1B2C3D4", "11223344");
                    string fakeCode = LocalIssuer.IssueActivationCode(fakeDev, true, 0, null, out pid, out pf, out pc);
                    string mFake = Gate.TryActivate(fakeCode, "11223344");
                    Check(mFake != null && mFake.Contains("不是签给本机的"), "指纹不符拒绝", mFake ?? "null");

                    // 挑战值不符（重放）→ 已失效
                    string realCode = LocalIssuer.IssueActivationCode(dev, false, 30, null, out pid, out pf, out pc);
                    string mCh = Gate.TryActivate(realCode, "00000000");
                    Check(mCh != null && mCh.Contains("已失效"), "挑战值不符拒绝（防重放）", mCh ?? "null");

                    // 正常试用激活 30 天
                    string e1 = Gate.TryActivate(realCode, ch);
                    Check(e1 == null, "试用码激活成功", e1 ?? "");
                    Check(Gate.CurrentState == LicenseState.Trial, "激活后状态=Trial", Gate.CurrentState.ToString());
                    Check(Gate.TrialExpiry.Date == DateTime.Today.AddDays(30), "试用到期日=今天+30", Gate.TrialExpiry.ToString("yyyy-MM-dd"));
                    Check(Gate.IsProductionAllowed(), "激活后 IsProductionAllowed=true");
                    Check(Gate.CheckFeature(1) && Gate.CheckFeature(2) && Gate.CheckFeature(3), "激活后多点 CheckFeature(1/2/3)=true");

                    // ---- 放行票据（库 V2.11.8）：主判定令牌化 = 签发 + 回传核销双向闭环 ----
                    ulong grantNonce; byte[] grantToken;
                    Check(Gate.TryIssueGrant(out grantNonce, out grantToken) &&
                          grantNonce != 0 && grantToken != null && grantToken.Length == 16,
                        "激活后 TryIssueGrant 签发放行票据（16 字节）");
                    Check(Gate.VerifyGrant(grantNonce, grantToken), "放行票据回传核销成功");
                    Check(!Gate.VerifyGrant(grantNonce, grantToken), "同一放行票据重复核销被拒（一次性）");
                    ulong g2Nonce; byte[] g2Token;
                    Check(Gate.TryIssueGrant(out g2Nonce, out g2Token), "可再次签发新放行票据");
                    byte[] badGrant = (byte[])(g2Token == null ? new byte[16] : g2Token.Clone());
                    badGrant[0] ^= 0xFF;
                    Check(!Gate.VerifyGrant(g2Nonce, badGrant), "篡改放行票据字节被拒");
                    Check(!Gate.VerifyGrant(0, new byte[16]), "空 nonce 放行票据被拒");

                    // ---- 令牌真消费：上报组帧必须带合法令牌（HMAC + 一次性 nonce）----
                    ulong tokNonce; byte[] tok;
                    bool hasTok = Gate.TryCheckFeatureWithToken(3, out tokNonce, out tok);
                    Check(hasTok && tok != null && tok.Length == 16 && tokNonce != 0, "激活后 TryCheckFeatureWithToken(3) 产出令牌");
                    string withTok = MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, tokNonce, tok);
                    Check(withTok == "@X1351&0003:OK", "带合法令牌组帧成功", withTok);
                    string reused = MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, tokNonce, tok);
                    Check(string.IsNullOrEmpty(reused), "同一令牌重复使用被拒（一次性）", reused);
                    ulong n2; byte[] t2;
                    Check(Gate.TryCheckFeatureWithToken(3, out n2, out t2), "可再次取得新令牌");
                    byte[] fakeTok = (byte[])(t2 == null ? new byte[16] : t2.Clone());
                    fakeTok[0] ^= 0xFF;
                    Check(string.IsNullOrEmpty(MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, n2, fakeTok)),
                        "篡改令牌字节被拒");
                    Check(string.IsNullOrEmpty(MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, 0, new byte[16])),
                        "空 nonce 被拒");
                    string fresh = MesMessageCodec.BuildUpTextForReport(tokRec, tokMes, 1, n2, t2);
                    Check(fresh == "@X1351&0003:OK", "未用过的合法令牌仍有效", fresh);

                    // ini 落盘格式（UTF-8 BOM + 键值）
                    byte[] iniBytes = File.ReadAllBytes(ini1);
                    Check(iniBytes.Length > 3 && iniBytes[0] == 0xEF && iniBytes[1] == 0xBB && iniBytes[2] == 0xBF, "ini 是 UTF-8 BOM");
                    string iniText = File.ReadAllText(ini1, Encoding.UTF8);
                    Check(iniText.Contains("Fingerprint=" + fp), "ini 写入 Fingerprint");
                    Check(iniText.Contains("LicenseCode=" + realCode.Trim()), "ini 写入 LicenseCode 原文");
                    Check(iniText.Contains("WaterMark="), "ini 写入水位");

                    // 重复 Refresh 保持 Trial
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.Trial, "二次 Refresh 仍 Trial");

                    // 时钟回拨：把 ini 水位改到未来 2 天 → Refresh 判 Expired
                    DateTime future = DateTime.Now.AddDays(2);
                    string futureMark = future.ToString("yyyy-MM-dd HH:mm");
                    string[] lines = File.ReadAllLines(ini1, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                        if (lines[i].StartsWith("WaterMark=", StringComparison.OrdinalIgnoreCase)) lines[i] = "WaterMark=" + futureMark;
                    File.WriteAllLines(ini1, lines, new UTF8Encoding(true));
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.Expired, "回拨→Expired", Gate.CurrentState + " / " + Gate.LastReason);
                    Check(Gate.LastReason != null && Gate.LastReason.Contains("回拨"), "回拨原因含'回拨'", Gate.LastReason ?? "");
                    Check(!Gate.IsProductionAllowed() && !Gate.CheckFeature(1), "回拨后放行/多点校验=false");
                    bool threw = false;
                    try { Codec.BuildDeviceCode(0x1234, fp, ch); } catch (ArgumentException) { threw = true; }
                    Check(threw, "未知产品 BuildDeviceCode 抛 ArgumentException");

                    // 清激活 → NotActivated
                    Gate.ClearActivation();
                    Gate.StateIniPathOverride = ini2; // 切新文件避免回拨水位干扰
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.NotActivated, "ClearActivation 后 NotActivated", Gate.CurrentState.ToString());

                    // 永久激活
                    string permCode = LocalIssuer.IssueActivationCode(dev, true, 0, null, out pid, out pf, out pc);
                    string e2 = Gate.TryActivate(permCode, ch);
                    Check(e2 == null, "永久码激活成功", e2 ?? "");
                    Check(Gate.CurrentState == LicenseState.Permanent, "永久状态=Permanent", Gate.CurrentState.ToString());
                    Check(Gate.IsProductionAllowed() && Gate.CheckFeature(4), "永久态放行");

                    // 指纹不符（篡改 ini 里的 Fingerprint）
                    string txt2 = File.ReadAllText(ini2, Encoding.UTF8);
                    string[] l2 = File.ReadAllLines(ini2, Encoding.UTF8);
                    for (int i = 0; i < l2.Length; i++)
                        if (l2[i].StartsWith("Fingerprint=", StringComparison.OrdinalIgnoreCase)) l2[i] = "Fingerprint=00000000";
                    File.WriteAllLines(ini2, l2, new UTF8Encoding(true));
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.FingerprintError, "ini 指纹不符→FingerprintError", Gate.CurrentState + " / " + Gate.LastReason);

                    // 过期码（签发起点 5 天前 + 1 天）→ 写盘后 Refresh 为 Expired
                    Gate.StateIniPathOverride = Path.Combine(tmpDir, "state3.ini");
                    Gate.Refresh();
                    string expiredCode = LocalIssuer.IssueActivationCode(dev, false, 1, DateTime.Today.AddDays(-5), out pid, out pf, out pc);
                    string e3 = Gate.TryActivate(expiredCode, ch);
                    Check(e3 != null, "过期试用码激活被拒（写入后校验非可用态）", e3 ?? "null");
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.Expired, "过期码落盘后状态=Expired", Gate.CurrentState.ToString());

                    // ---- 版本水位防降级：历史最高版本高于当前 exe 版本 → Expired ----
                    string ini4 = Path.Combine(tmpDir, "state4.ini");
                    File.WriteAllText(ini4, "[License]\r\nMaxVersion=99.0.0\r\n", new UTF8Encoding(true));
                    Gate.StateIniPathOverride = ini4;
                    Gate.Refresh();
                    Check(Gate.CurrentState == LicenseState.Expired,
                        "版本回退 → Expired", Gate.CurrentState + " / " + Gate.LastReason);
                    Check((Gate.LastReason ?? "").Contains("版本回退"),
                        "版本回退原因含'版本回退'", Gate.LastReason ?? "");
                }
            }
            catch (Exception ex)
            {
                Check(false, "测试异常", ex.ToString());
            }
            finally
            {
                DeleteRegTree(regRootSub);
                try { Directory.Delete(tmpDir, true); } catch (Exception) { }
            }
            Summary();
        }

        private static void Summary()
        {
            Console.WriteLine();
            Console.WriteLine(string.Format("LicenseNativeTests: pass={0} fail={1}", _pass, _fail));
            Environment.ExitCode = _fail == 0 ? 0 : 1;
        }
    }
}
