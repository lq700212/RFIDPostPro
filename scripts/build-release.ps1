# =============================================================================
# RFIDPostPro Release 打包脚本（v0.0.67 起改用库内加固工具链；v0.0.76 加 ConfuserEx + 独立完整性密钥）
#   Release 构建 -> Obfuscar 混淆 -> 补依赖 -> ConfuserEx 第二层加固 -> guard native
#   -> 代码签名 -> 完整性清单（独立密钥 + VERSION 行 + 27 文件）-> 加固后 golden 回归
#   -> 组装 -> zip -> 冒烟 -> SHA256SUMS
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -SkipBuild
#   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -SkipSign
#   （正式证书：-CertPfx xxx.pfx -CertPwd *** 或环境变量 RFID_SIGN_PFX / RFID_SIGN_PWD）
#
# 产物：
#   artifacts\RFIDPostPro-<版本>-win-x64.zip        发布包（根目录直接放文件）
#   artifacts\SHA256SUMS-<版本>.txt                 zip 与包内全部文件的 SHA256
#   artifacts\release-raw / release-obf / release-conf   中间产物（便于排查，不随包分发）
#
# 说明：
#   - 加固实现全部来自库 ThirdParty\Kaleidoscope\Tools（换项目接入不用重写）：
#       obfuscate-host.ps1  通用宿主混淆入口（-ProjectDir 约定模式取根目录 obfuscar.xml + 断言）
#       confuse-host.ps1    ConfuserEx 1.6.0 第二层加固（anti tamper/constants/ctrl flow/anti ildasm，不改名；
#                           工具缓存 Tools\ConfuserEx\ 不入库；OutDir 必须为空，依赖先补进 InDir）
#       obfuscar.xml        本项目的模块清单 / Skip 规则（工程根目录，随仓库入库；ViewModels 部分混淆）
#       build-native.ps1    原生授权核三档构建（-ReleaseGuard = 反调试 + 完整性自校验；-IntegrityPubKeyB64 /
#                           -IntegrityHeader / -RequireIntegrityVersion 注入本项目专属完整性公钥与清单 header，
#                           并强制清单 VERSION 行）
#       harden-release.ps1  加固统一入口（native 明文扫描 + 库混淆指纹 + 签 integrity.dat）
#       make-integrity.ps1  完整性清单生成/校验（-Header / -PubKeyB64 / -Version；支持子目录相对路径）
#   - 完整性按项目隔离（库 V2.11.7）：清单 header 取仓库根 Directory.Build.props 的 KxIntegrityHeader
#     （构建期注入托管 IntegrityGuard 与 native 同源）；完整性签发密钥独立于激活码私钥
#     （tools\IntegrityKey\integrity-signing.key 为 RFIDPostPro 专属 DPAPI 私钥，gitignore 不入库；
#     与它配对的 integrity-pubkey.txt 入库，同时是 Directory.Build.props 注入与 native 公钥的来源）。
#     换钥后必须整体重跑本脚本、现场整包替换（新程序 + 旧清单/旧 native 会验签失败）。
#   - 本项目把 Kaleidoscope.dll 与自家程序集放进同一批 Obfuscar 全量改名，
#     库内 KeepPublicApi 产物的公开名会被二次改名，因此 harden-release 必须带
#     -AllowRenamedPublicApi（否则“LicenseGate 必须保留”断言会误杀发布链）。
#   - native 授权核在发布包里是 **ReleaseGuard 版**（KX_RELEASE_GUARD：integrity.dat
#     清单签名/文件哈希自校验 + 自身代码页比对 + 反调试）；普通 dotnet build 产出的是非 guard 版。
#   - 未指定证书时自动使用（或首次生成）自签开发证书 %USERPROFILE%\.rfidpostpro\rfidpostpro-dev.pfx，
#     只用于打通签名→清单→打包流程；正式发布请换 OV/EV 证书（自签在客户机默认不受信任）。
#   - integrity.dat 的签名覆盖顺序：混淆定稿(含 ConfuserEx) -> guard native -> signtool 签名 -> 算哈希 -> 签清单 -> 打包。
# =============================================================================
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipBuild,
    [switch]$SkipSmoke,
    [switch]$SkipSign,
    [string]$CertPfx = '',
    [string]$CertPwd = '',
    [string]$TimestampUrl = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$exeDir = Join-Path $root '00_ExeBuild'
$testsOut = Join-Path $root 'tests\RFIDPostPro.Tests\bin\Release\net472'
$libTools = Join-Path $root 'ThirdParty\Kaleidoscope\Tools'
$obfuscateHost = Join-Path $libTools 'obfuscate-host.ps1'
$obfuscarXml = Join-Path $root 'obfuscar.xml'
$buildNative = Join-Path $libTools 'build-native.ps1'
$hardenScript = Join-Path $libTools 'harden-release.ps1'
$confuseHost = Join-Path $libTools 'confuse-host.ps1'
$rawDir = Join-Path $artifacts 'release-raw'
$obfDir = Join-Path $artifacts 'release-obf'
$confDir = Join-Path $artifacts 'release-conf'
# 完整性清单签发密钥（与激活码签发私钥分离：tools\LicenseIssuer 只签激活码）
$integrityKeyDir = Join-Path $root 'tools\IntegrityKey'
$integrityKeyFile = Join-Path $integrityKeyDir 'integrity-signing.key'
$integrityPubKeyFile = Join-Path $integrityKeyDir 'integrity-pubkey.txt'

# 发布包内受完整性保护的自家程序集（顺序固定，清单逐行）
$ownFiles = @(
    'RFIDPostPro.exe',
    'RFIDPostPro.Domain.dll',
    'RFIDPostPro.Infrastructure.dll',
    'RFIDPostPro.Business.dll',
    'Kaleidoscope.dll',
    'Kaleidoscope.UI.dll',
    'KxSecurityNative.dll'
)
# 完整性清单额外覆盖的第三方运行文件（替换它们=进程内任意代码执行，必须一起校验）；
# 只进清单不进 $ownFiles（不自签 Authenticode、不参与混淆）。
# v0.0.79 起把发布目录内全部第三方 DLL 与 RFIDPostPro.exe.config 一并纳入（P0 缺口封堵）：
#   · 第三方 DLL：System.Text.Json 等被替换后可在进程内执行任意代码，清单外等于没设防；
#   · RFIDPostPro.exe.config：CLR 启动阶段就读取，<codeBase>/<probing> 可把程序集加载重定向到
#     发布目录之外（Program.Main 的 ConfigGuard 启动守卫另拒绝这类配置，v0.0.79）。
$protectedFiles = $ownFiles + @(
    'System.Data.SQLite.dll',
    'x64\SQLite.Interop.dll',
    'x86\SQLite.Interop.dll',
    'GxIAPINET.dll',
    'HslCommunication.dll',
    'Microsoft.Bcl.AsyncInterfaces.dll',
    'Mv3dLpNet.dll',
    'MvCameraControl.Net.dll',
    'NModbus.Serial.dll',
    'NModbus.dll',
    'NModbus4.dll',
    'System.Buffers.dll',
    'System.Memory.dll',
    'System.Numerics.Vectors.dll',
    'System.Runtime.CompilerServices.Unsafe.dll',
    'System.Text.Encodings.Web.dll',
    'System.Text.Json.dll',
    'System.Threading.Tasks.Extensions.dll',
    'System.ValueTuple.dll',
    'RFIDPostPro.exe.config'
)

function Step([string]$msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Fail([string]$msg) { throw "[build-release] $msg" }

function Find-Signtool {
    $candidates = @(Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
        Where-Object { Test-Path $_ })
    if ($candidates.Count -eq 0) { return $null }
    return $candidates[0]
}

function Test-BytesContainText([string]$Path, [string]$Text) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $ascii = [Text.Encoding]::ASCII.GetString($bytes)
    if ($ascii.Contains($Text)) { return $true }
    foreach ($offset in 0, 1) {
        $remain = $bytes.Length - $offset
        if ($remain -lt 2) { continue }
        $len = [int]([Math]::Floor($remain / 2)) * 2
        if ([Text.Encoding]::Unicode.GetString($bytes, $offset, $len).Contains($Text)) { return $true }
    }
    return $false
}

# ---- 0. 版本号与前置检查 ----
if (-not $Version) {
    [xml]$proj = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'src\RFIDPostPro.App\RFIDPostPro.App.csproj')
    $Version = @($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
}
if (-not $Version) { Fail '无法从 RFIDPostPro.App.csproj 读取 <Version>' }
foreach ($p in @($obfuscateHost, $obfuscarXml, $buildNative, $hardenScript, $confuseHost)) {
    if (-not (Test-Path $p)) { Fail "找不到库加固工具：$p（ThirdParty/Kaleidoscope 子模块是否已初始化？）" }
}
if (-not (Test-Path $integrityKeyFile)) {
    Fail ("找不到完整性清单签发私钥：$integrityKeyFile（用 ThirdParty\Kaleidoscope\Tools\IntegritySigner\bin\Release\IntegritySigner.exe keygen <路径> 生成，严禁入库）")
}
if (-not (Test-Path $integrityPubKeyFile)) {
    Fail ("找不到完整性验签公钥：$integrityPubKeyFile（应保存 IntegritySigner keygen 打印的公钥；与 native 内嵌公钥一致）")
}
$integrityPubKey = (Get-Content -Raw -Encoding ASCII $integrityPubKeyFile).Trim()
if (-not $integrityPubKey) { Fail "完整性验签公钥文件为空：$integrityPubKeyFile" }
# 清单 header 单一事实源：仓库根 Directory.Build.props 的 KxIntegrityHeader（构建期同样注入托管 IntegrityGuard）
[xml]$buildPropsXml = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'Directory.Build.props')
$integrityHeader = (@($buildPropsXml.Project.PropertyGroup | ForEach-Object { $_.KxIntegrityHeader } |
    Where-Object { $_ }) | Select-Object -First 1)
if (-not $integrityHeader) { Fail '无法从 Directory.Build.props 读取 KxIntegrityHeader（完整性清单 header）' }
$integrityHeader = $integrityHeader.Trim()

$stageDir = Join-Path $artifacts "RFIDPostPro-${Version}-win-x64"
$zipPath = Join-Path $artifacts "RFIDPostPro-${Version}-win-x64.zip"
$sumPath = Join-Path $artifacts "SHA256SUMS-${Version}.txt"
$smokeDir = Join-Path $artifacts "_smoke_${Version}"
Write-Host "版本：$Version    仓库：$root"

# ---- 1. 清理本次产物（不删旧版本 zip，保留回滚基线） ----
Step '清理上一次中间产物与同版本 zip'
foreach ($d in @($rawDir, $obfDir, $confDir, $stageDir, $smokeDir)) {
    if (Test-Path $d) { Remove-Item -Recurse -Force $d }
}
foreach ($f in @($zipPath, $sumPath)) {
    if (Test-Path $f) { Remove-Item -Force $f }
}
New-Item -ItemType Directory -Force -Path $rawDir | Out-Null

# ---- 2. Release 构建（库 Release 会自动混淆 Kaleidoscope.Security） ----
if (-not $SkipBuild) {
    Step 'Release 构建（RFIDPostPro.sln）'
    & dotnet build (Join-Path $root 'RFIDPostPro.sln') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail 'dotnet build 失败' }
} else {
    Step '跳过构建（-SkipBuild）'
}

# ---- 3. 收集未混淆输出到同一 InPath（只收 exe/dll/config，pdb 不收） ----
# 注意：Tests.exe 必须与待混淆程序集放在一起（release-raw），Obfuscar 才会重写
# 它对已混淆库的 TypeRef；分开目录实测报「无法加载类型 TagPipeline」。
Step '收集未混淆输出到 artifacts\release-raw'
$rawExt = @('.exe', '.dll', '.config')
Get-ChildItem $exeDir -File | Where-Object { $rawExt -contains $_.Extension.ToLowerInvariant() } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $rawDir $_.Name) -Force
}
if (-not (Test-Path (Join-Path $rawDir 'RFIDPostPro.exe'))) { Fail '00_ExeBuild 下未找到 RFIDPostPro.exe（构建是否成功？）' }

# 确认库 Release 自动混淆真的生效：宿主拿到的 Kaleidoscope.dll 里不应再有
# KxSecurityNative.dll 明文（库 Tools\obfuscate-release.ps1 的 HideStrings 结果）。
$libInRaw = Join-Path $rawDir 'Kaleidoscope.dll'
if (-not (Test-Path $libInRaw)) { Fail 'release-raw 缺少 Kaleidoscope.dll' }
if (Test-BytesContainText $libInRaw 'KxSecurityNative.dll') {
    Fail 'Kaleidoscope.dll 仍是未混淆版（库 Release 自动混淆未生效，检查子模块 Tools\obfuscar 缓存/构建日志）'
}

foreach ($n in @('RFIDPostPro.Tests.exe', 'RFIDPostPro.Tests.exe.config')) {
    $src = Join-Path $testsOut $n
    if (-not (Test-Path $src)) { Fail "测试输出目录缺少 $n：$testsOut" }
    Copy-Item $src (Join-Path $rawDir $n) -Force
}

# ---- 4. 运行库工具混淆（V2.11.3 约定模式 -ProjectDir + 显式 InPath/OutPath/LogFile） ----
Step '运行库工具 obfuscate-host.ps1（Obfuscar 2.2.50）'
& powershell -NoProfile -ExecutionPolicy Bypass -File $obfuscateHost `
    -ProjectDir $root -InPath $rawDir -OutPath $obfDir `
    -LogFile (Join-Path $artifacts 'obfuscar.log') `
    -VerifyPlaintextGone 'TagPipeline,MesMessageCodec,KxNative,KxSecurityNative.dll' `
    -RequireAscii 'PendingItemDto,ProjectArchive,AppSettings,MainOverviewViewModel,MainWindow' `
    -ForbidAscii 'KX_DEV_LICENSE'
if ($LASTEXITCODE -ne 0) { Fail "obfuscate-host 失败（退出码 $LASTEXITCODE），详见 artifacts\obfuscar.log" }
if (-not (Test-Path (Join-Path $obfDir 'RFIDPostPro.exe'))) { Fail 'Obfuscar 未产出 release-obf\RFIDPostPro.exe' }

# ---- 4.5 先把未参与的第三方依赖补进 release-obf（ConfuserEx 解析依赖需要它们在 baseDir） ----
Step '把未参与的第三方依赖补进 release-obf（供 ConfuserEx 解析 + 后续发布）'
Get-ChildItem $rawDir -File | Where-Object { -not (Test-Path (Join-Path $obfDir $_.Name)) } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $obfDir $_.Name) -Force
}
# SQLite 原生 interop 在 x64/x86 子目录里，Obfuscar 只处理顶层文件、上面的补依赖也只扫顶层：
# 必须显式复制，否则 5.3 的 Tests 与最终发布包都会缺 interop（运行期连不上库）。
foreach ($sub in @('x64', 'x86')) {
    $interopSrc = Join-Path $exeDir "$sub\SQLite.Interop.dll"
    if (-not (Test-Path $interopSrc)) { Fail "00_ExeBuild 缺少 $sub\SQLite.Interop.dll" }
    $interopDst = Join-Path $obfDir $sub
    New-Item -ItemType Directory -Force -Path $interopDst | Out-Null
    Copy-Item $interopSrc (Join-Path $interopDst 'SQLite.Interop.dll') -Force
}
Write-Host '  已复制 SQLite interop：x64\SQLite.Interop.dll、x86\SQLite.Interop.dll'

# ---- 4.6 第二层加固：ConfuserEx 1.6.0（anti tamper + constants + ctrl flow + anti ildasm） ----
# 不改名（Obfuscar 已全量改名）；只给方法体/常量/控制流再压一层，抬高静态反编译与内存
# 直接读 IL 的成本。之后所有步骤（guard native / 签名 / 清单 / 回归）都以 release-conf 为准。
Step '运行库工具 confuse-host.ps1（ConfuserEx 1.6.0 第二层加固）'
$confModules = @('RFIDPostPro.exe', 'RFIDPostPro.Domain.dll', 'RFIDPostPro.Infrastructure.dll',
    'RFIDPostPro.Business.dll', 'Kaleidoscope.dll')
& powershell -NoProfile -ExecutionPolicy Bypass -File $confuseHost `
    -InDir $obfDir -OutDir $confDir -Modules ($confModules -join ',') `
    -LogFile (Join-Path $artifacts 'confuser.log')
if ($LASTEXITCODE -ne 0) { Fail "confuse-host 失败（退出码 $LASTEXITCODE），详见 artifacts\confuser.log" }
$workDir = $confDir
if (-not (Test-Path (Join-Path $workDir 'RFIDPostPro.exe'))) { Fail 'ConfuserEx 未产出 release-conf\RFIDPostPro.exe' }

# ---- 5.0 库工具构建 ReleaseGuard native 授权核（自校验 + 反调试 + 项目专属完整性公钥/header/版本行要求） ----
Step '构建 ReleaseGuard 版 KxSecurityNative.dll（库 Tools\build-native.ps1）'
& powershell -NoProfile -ExecutionPolicy Bypass -File $buildNative -Configuration Release -ReleaseGuard -OutDir $workDir -Force `
    -IntegrityPubKeyB64 $integrityPubKey -IntegrityHeader $integrityHeader -RequireIntegrityVersion
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $workDir 'KxSecurityNative.dll'))) { Fail 'ReleaseGuard native 构建失败' }

# 跨组件契约断言（库 V2.11.7 踩坑教训）：native 实际编译用的 header/公钥必须与项目公钥文件/清单一致，
# 只验单侧会漏掉"清单写新 header、native 认旧 header"的错配（未篡改的包也会校验失败）。
$nativeBuildHeader = Join-Path $root 'ThirdParty\Kaleidoscope\native\KxSecurityNative\obj\obj-Release-guard\kx_integrity_build.h'
if (-not (Test-Path -LiteralPath $nativeBuildHeader)) { Fail "未找到 native 构建配置头：$nativeBuildHeader" }
$nativeBuildHeaderText = Get-Content -Raw -Encoding ASCII $nativeBuildHeader
if ($nativeBuildHeaderText -notmatch ('#define KX_INTEGRITY_HEADER "' + [regex]::Escape($integrityHeader) + '"')) {
    Fail "native 期望的清单 header 与 Directory.Build.props 不一致（$nativeBuildHeader）"
}
if ($nativeBuildHeaderText -notmatch ('#define KX_INTEGRITY_PUBKEY_B64 "' + [regex]::Escape($integrityPubKey) + '"')) {
    Fail "native 内嵌的完整性公钥与 tools\IntegrityKey\integrity-pubkey.txt 不一致（$nativeBuildHeader）"
}
Write-Host ("  native 注入断言 PASS：header={0} pubkey={1}..." -f $integrityHeader, $integrityPubKey.Substring(0, 12))

# ---- 5.1 代码签名（签名后哈希才进完整性清单） ----
if ($SkipSign) {
    Step '跳过代码签名（-SkipSign）'
} else {
    Step '代码签名'
    $signtool = Find-Signtool
    if (-not $signtool) { Fail '找不到 signtool.exe（需要 Windows 10/11 SDK）' }

    $pwdPlain = if ($CertPwd) { $CertPwd } elseif ($env:RFID_SIGN_PWD) { $env:RFID_SIGN_PWD } else { 'rfidpostpro-dev' }
    $pfxPath = if ($CertPfx) { $CertPfx } elseif ($env:RFID_SIGN_PFX) { $env:RFID_SIGN_PFX } else {
        Join-Path $env:USERPROFILE '.rfidpostpro\rfidpostpro-dev.pfx'
    }
    if (-not (Test-Path $pfxPath)) {
        if ($CertPfx -or $env:RFID_SIGN_PFX) { Fail "指定的签名证书不存在：$pfxPath" }
        Write-Host '  未找到开发自签证书，首跑自动生成自签代码签名证书（仅开发流程用）'
        New-Item -ItemType Directory -Force -Path (Split-Path $pfxPath) | Out-Null
        $sec = ConvertTo-SecureString -String $pwdPlain -AsPlainText -Force
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=RFIDPostPro Dev Self-Signed' `
            -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(3)
        Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $sec | Out-Null
    }
    foreach ($f in $ownFiles) {
        $p = Join-Path $workDir $f
        if (-not (Test-Path $p)) { Fail "待签名文件不存在：$p" }
        # 不要用 $args：它是 PowerShell 自动变量，脚本内赋值会被工具链当成参数列表误读
        $signArgs = @('sign', '/fd', 'sha256', '/f', $pfxPath, '/p', $pwdPlain)
        if ($TimestampUrl) { $signArgs += @('/tr', $TimestampUrl, '/td', 'sha256') }
        $signArgs += $p
        & $signtool @signArgs | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail "signtool 签名失败：$f（退出码 $LASTEXITCODE）" }
        $sig = Get-AuthenticodeSignature $p
        if ($null -eq $sig.SignerCertificate) { Fail "签名验证未通过：$f（$($sig.Status)）" }
    }
    Write-Host ("  已签名 {0} 个文件（证书：{1}）" -f $ownFiles.Count, (Split-Path $pfxPath -Leaf))
}

# ---- 5.2 库工具生成并签名完整性清单 integrity.dat ----
Step 'harden-release.ps1：native 明文扫描 + 清单签名 + 复核'
if (-not (Test-Path -LiteralPath $integrityKeyFile)) { Fail "找不到完整性签发私钥：$integrityKeyFile" }

& powershell -NoProfile -ExecutionPolicy Bypass -File $hardenScript `
    -TargetDir $workDir -Files ($protectedFiles -join ',') -KeyFile $integrityKeyFile `
    -SkipNative -AllowRenamedPublicApi -Header $integrityHeader -PubKeyB64 $integrityPubKey -Version $Version
if ($LASTEXITCODE -ne 0) { Fail "harden-release 失败（退出码 $LASTEXITCODE）" }
if (-not (Test-Path (Join-Path $workDir 'integrity.dat'))) { Fail '未产出 integrity.dat' }
# 清单首行必须是项目专属 header（与托管 IntegrityGuard / native 期望值同源）
$manifestHeaderLine = (Get-Content -LiteralPath (Join-Path $workDir 'integrity.dat') -TotalCount 1 -Encoding ASCII).Trim()
if ($manifestHeaderLine -ne $integrityHeader) {
    Fail ("integrity.dat 首行 header 与项目配置不一致：实际 '{0}'，期望 '{1}'" -f $manifestHeaderLine, $integrityHeader)
}

# ---- 5.3 混淆后 golden 用例回归（mock MES / 假服务器全在本机跑） ----
Step '运行混淆后的 golden 用例'
$testExe = Join-Path $workDir 'RFIDPostPro.Tests.exe'
if (-not (Test-Path $testExe)) { Fail '混淆输出中没有 RFIDPostPro.Tests.exe' }
$testOut = @(& $testExe)
$testExit = $LASTEXITCODE
$testOut | Select-Object -Last 3 | ForEach-Object { Write-Host "  $_" }
$testLog = Join-Path $artifacts 'tests-obf.log'
[IO.File]::WriteAllLines($testLog, [string[]]$testOut, [Text.Encoding]::UTF8)
if ($testExit -ne 0) { Fail "混淆后 golden 用例失败（退出码 $testExit），详见 artifacts\tests-obf.log" }

# ---- 6. 组装发布目录 ----
Step '组装发布目录（混淆输出 + integrity.dat + appsettings.json）'
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
Get-ChildItem $workDir -File | Where-Object {
    ($rawExt -contains $_.Extension.ToLowerInvariant()) -and ($_.Name -notlike 'RFIDPostPro.Tests*')
} | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $stageDir $_.Name) -Force
}
Copy-Item (Join-Path $workDir 'integrity.dat') (Join-Path $stageDir 'integrity.dat') -Force
Copy-Item (Join-Path $exeDir 'appsettings.json') (Join-Path $stageDir 'appsettings.json') -Force
# 原生 SQLite interop（x64/x86 子目录随包分发，运行期由 System.Data.SQLite 按位数加载）
foreach ($sub in @('x64', 'x86')) {
    $stageSub = Join-Path $stageDir $sub
    New-Item -ItemType Directory -Force -Path $stageSub | Out-Null
    Copy-Item (Join-Path $workDir "$sub\SQLite.Interop.dll") (Join-Path $stageSub 'SQLite.Interop.dll') -Force
}
if (-not (Test-Path (Join-Path $stageDir 'appsettings.json'))) { Fail '发布目录缺少 appsettings.json' }
if (-not (Test-Path (Join-Path $stageDir 'integrity.dat'))) { Fail '发布目录缺少 integrity.dat' }
if (-not (Test-Path (Join-Path $stageDir 'x64\SQLite.Interop.dll')) -or
    -not (Test-Path (Join-Path $stageDir 'x86\SQLite.Interop.dll'))) {
    Fail '发布目录缺少 SQLite interop（x64/x86）'
}

$forbidden = @(Get-ChildItem $stageDir -Recurse -File | Where-Object {
    ($_.Extension.ToLowerInvariant() -eq '.pdb') -or
    ($_.Name -like 'RFIDPostPro.Tests*') -or
    ($_.Name -like '*LicenseSignKey*') -or
    ($_.Name -like 'LicenseIssuer*') -or
    ($_.Name -like '*.cs')
})
if ($forbidden.Count -gt 0) {
    Fail ('发布目录含禁止分发的文件：' + (($forbidden | ForEach-Object { $_.Name }) -join ', '))
}
Write-Host ("发布目录文件数：{0}" -f (Get-ChildItem $stageDir -Recurse -File).Count)

# 完整性清单覆盖断言（v0.0.79）：发布目录内所有 .exe/.dll/.config 必须都在 integrity.dat 清单里，
# 清单每一项也必须在发布目录存在，条目数必须等于 $protectedFiles.Count。
# 目的：将来新增第三方依赖时忘了加清单会在这里直接失败，而不是悄悄留下"清单外可替换 DLL"缺口。
$manifestEntries = @{}
$manifestCount = 0
foreach ($line in (Get-Content -LiteralPath (Join-Path $stageDir 'integrity.dat') -Encoding ASCII)) {
    if ($line -match '^[0-9a-fA-F]{64}  (.+)$') {
        $rel = $Matches[1].Trim()
        $manifestEntries[$rel] = $true
        $manifestCount++
    }
}
$stageRootForCheck = (Resolve-Path $stageDir).Path.TrimEnd('\') + '\'
$unprotected = New-Object System.Collections.Generic.List[string]
Get-ChildItem $stageDir -Recurse -File | Where-Object {
    $rawExt -contains $_.Extension.ToLowerInvariant()
} | ForEach-Object {
    $rel = $_.FullName.Substring($stageRootForCheck.Length)
    if (-not $manifestEntries.ContainsKey($rel)) { $unprotected.Add($rel) }
}
if ($unprotected.Count -gt 0) {
    Fail ('发布目录存在未纳入完整性清单的运行文件：' + ($unprotected -join ', '))
}
$missingInStage = @($manifestEntries.Keys | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $stageDir $_) -PathType Leaf)
})
if ($missingInStage.Count -gt 0) {
    Fail ('完整性清单条目在发布目录不存在：' + ($missingInStage -join ', '))
}
if ($manifestCount -ne $protectedFiles.Count) {
    Fail ("完整性清单条目数（$manifestCount）与受保护文件清单（$($protectedFiles.Count)）不一致")
}
Write-Host ("完整性清单覆盖断言 PASS：{0} 个受保护文件，发布目录全部运行文件均已覆盖" -f $manifestCount)

# ---- 7. 打 zip（根目录直接放文件） ----
Step '打包 zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

# ---- 8. 冒烟：解压到临时目录启动 ----
if (-not $SkipSmoke) {
    Step '冒烟：解压 zip 到临时目录并启动（最多等 12 秒看主窗口）'
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $smokeDir)
    $smokeExe = Join-Path $smokeDir 'RFIDPostPro.exe'
    $proc = Start-Process -FilePath $smokeExe -WorkingDirectory $smokeDir -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(12)
        $title = ''
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 400
            $proc.Refresh()
            if ($proc.HasExited) { Fail "冒烟失败：进程提前退出（退出码 $($proc.ExitCode)）" }
            if ($proc.MainWindowTitle) { $title = $proc.MainWindowTitle; break }
        }
        if ($proc.HasExited) { Fail "冒烟失败：进程提前退出（退出码 $($proc.ExitCode)）" }
        if (-not $title) { Fail '冒烟失败：12 秒内未出现主窗口（可能启动报错或弹了阻塞对话框）' }
        Write-Host "  进程存活，主窗口标题：$title"
    } finally {
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 600
    }
    Remove-Item -Recurse -Force $smokeDir -ErrorAction SilentlyContinue
} else {
    Step '跳过冒烟（-SkipSmoke）'
}

# ---- 9. 生成 SHA256SUMS ----
Step '生成 SHA256SUMS'
$sumLines = New-Object System.Collections.Generic.List[string]
$zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sumLines.Add("$zipHash  $(Split-Path $zipPath -Leaf)")
$stageRoot = (Resolve-Path $stageDir).Path.TrimEnd('\') + '\'
Get-ChildItem $stageDir -Recurse -File | Sort-Object FullName | ForEach-Object {
    $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $rel = $_.FullName.Substring($stageRoot.Length).Replace('\', '/')
    $sumLines.Add("$h  $rel")
}
[IO.File]::WriteAllLines($sumPath, $sumLines, (New-Object Text.UTF8Encoding($false)))

# ---- 10. 摘要 ----
$zipSize = (Get-Item $zipPath).Length
Write-Host "`n==> 打包完成" -ForegroundColor Green
Write-Host ("  版本：{0}" -f $Version)
Write-Host ("  zip ：{0}（{1:N0} 字节）" -f $zipPath, $zipSize)
Write-Host ("  SHA256：{0}" -f $zipHash)
Write-Host ("  校验：{0}" -f $sumPath)
Write-Host ("  中间产物：{0} / {1}" -f $rawDir, $obfDir)
