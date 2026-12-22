# =============================================================================
# 构建 KxSecurityNative.dll（纯 native x64 授权核）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File scripts\build-native.ps1                # Debug（无 guard）
#   powershell -ExecutionPolicy Bypass -File scripts\build-native.ps1 -Configuration Release
#   powershell -ExecutionPolicy Bypass -File scripts\build-native.ps1 -Configuration Release -ReleaseGuard -OutDir artifacts\release-obf
#
# 说明：
#   - 默认输出 00_ExeBuild\KxSecurityNative.dll（App / UiShot / LocSwitchTest / Tests 共用）
#   - -ReleaseGuard 才定义 KX_RELEASE_GUARD（开启 integrity.dat 自校验 + 反调试）——只给发布链用
#   - 源文件未变且 stamp 命中时跳过编译（每次 dotnet build 调用几乎零开销）
#   - /MT 静态 CRT、无 PDB、.def 序号导出（NONAME）
# =============================================================================
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$ReleaseGuard,
    [string]$OutDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# dotnet build 并行可能对同一项目触发两次本脚本：用命名互斥量串行化，
# 后进入者等前者完成后命中 stamp 直接跳过（避免两个 cl 抢写同一个 .obj）。
$mutex = New-Object System.Threading.Mutex($false, 'RFIDPostProBuildNative')
$mutexHeld = $false
try {
    try { $mutexHeld = $mutex.WaitOne(180000) } catch [System.Threading.AbandonedMutexException] { $mutexHeld = $true }
    if (-not $mutexHeld) { throw '[build-native] 等待构建互斥锁超时' }
$nativeDir = Join-Path $root 'native\KxSecurityNative'
$src = Join-Path $nativeDir 'src\kx_security.cpp'
$hdr = Join-Path $nativeDir 'include\kx_license_api.h'
$def = Join-Path $nativeDir 'KxSecurityNative.def'
if (-not $OutDir) { $OutDir = Join-Path $root '00_ExeBuild' }
$outDll = Join-Path $OutDir 'KxSecurityNative.dll'
$objRoot = Join-Path $nativeDir 'obj'
$variant = $Configuration + $(if ($ReleaseGuard) { '-guard' } else { '-plain' })
$stampFile = Join-Path $objRoot ("stamp-$variant.txt")

if (-not (Test-Path $src) -or -not (Test-Path $hdr) -or -not (Test-Path $def)) {
    throw "[build-native] 缺少源码：$nativeDir"
}

# 源文件内容指纹（源码 + 头 + def + 变体）
$h1 = (Get-FileHash $src -Algorithm SHA256).Hash
$h2 = (Get-FileHash $hdr -Algorithm SHA256).Hash
$h3 = (Get-FileHash $def -Algorithm SHA256).Hash
$digest = "$variant|$h1|$h2|$h3"

if (-not $Force -and (Test-Path $outDll) -and (Test-Path $stampFile)) {
    $old = (Get-Content $stampFile -Raw -Encoding ASCII).Trim()
    if ($old -eq $digest) {
        Write-Host "[build-native] 跳过（已是最新）：$outDll"
        exit 0
    }
}

# 定位 VS C++ 工具链（vcvars64.bat）
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw '[build-native] 找不到 vswhere.exe（Visual Studio Installer）' }
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw '[build-native] 未安装 C++ 工具链（VS 需勾选「使用 C++ 的桌面开发」）' }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vcvars)) { throw "[build-native] 找不到 $vcvars" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$objDir = Join-Path $objRoot ("obj-$variant")
New-Item -ItemType Directory -Force -Path $objDir | Out-Null
if (Test-Path $outDll) { Remove-Item -Force $outDll -ErrorAction SilentlyContinue }

$define = if ($ReleaseGuard) { '/DKX_RELEASE_GUARD' } else { '' }
$clArgs = @(
    '/nologo', '/utf-8', '/std:c++17', '/O2', '/MT', '/GS', '/guard:cf', '/GL', '/Gy',
    '/LD', '/EHsc', '/GR-', '/DUNICODE', '/D_UNICODE', '/DNDEBUG', $define,
    "/I`"$nativeDir`"", "/Fo`"$objDir\\`"", "/Fe`"$outDll`"", "`"$src`"",
    '/link', '/LTCG', '/OPT:REF', '/OPT:ICF', '/DYNAMICBASE', '/HIGHENTROPYVA', '/NXCOMPAT', '/GUARD:CF',
    "/DEF:`"$def`"", "/OUT:`"$outDll`"", "/IMPLIB:`"$objDir\KxSecurityNative.lib`""
) | Where-Object { $_ -ne '' }
$clLine = ($clArgs | ForEach-Object { $_ }) -join ' '
$cmd = "call `"$vcvars`" >nul 2>&1 && cl $clLine"

$logFile = Join-Path $objDir 'build.log'
$output = & cmd.exe /c $cmd 2>&1
$exit = $LASTEXITCODE
$output | Out-File -FilePath $logFile -Encoding UTF8
if ($exit -ne 0 -or -not (Test-Path $outDll)) {
    $output | Select-Object -Last 30 | ForEach-Object { Write-Host $_ }
    throw "[build-native] 编译失败（退出码 $exit），日志：$logFile"
}

$digest | Out-File -FilePath $stampFile -Encoding ASCII
Write-Host ("[build-native] 已生成 {0}（{1}）" -f $outDll, $variant)
}
finally {
    if ($mutexHeld) { try { $mutex.ReleaseMutex() } catch { } }
    try { $mutex.Dispose() } catch { }
}
