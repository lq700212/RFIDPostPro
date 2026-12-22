# =============================================================================
# RFIDPostPro Release 打包脚本（Release 构建 -> Obfuscar 混淆 -> 回归 -> zip）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -SkipBuild
#
# 产物：
#   artifacts\RFIDPostPro-<版本>-win-x64.zip        发布包（zip 根目录直接放文件）
#   artifacts\SHA256SUMS-<版本>.txt                 zip 与包内全部文件的 SHA256
#   artifacts\release-raw / release-obf           中间产物（便于排查，不随包分发）
#
# 说明：
#   - 版本号默认读 src\RFIDPostPro.App\RFIDPostPro.App.csproj 的 <Version>。
#   - 混淆配置用 artifacts\obfuscar.xml；脚本会把其中写死的仓库根路径替换成当前仓库路径，
#     生成 artifacts\obfuscar.resolved.xml 再交给 Obfuscar。
#   - 发布包只含 Release 程序文件 + appsettings.json（取自 00_ExeBuild），
#     不含 .pdb / 测试程序 / LicenseSignKey.dat。
#   - 混淆后先跑 golden 用例回归，再把 zip 解压到临时目录启动冒烟。
# =============================================================================
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipBuild,
    [switch]$SkipSmoke
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$exeDir = Join-Path $root '00_ExeBuild'
$testsOut = Join-Path $root 'tests\RFIDPostPro.Tests\bin\Release\net472'
$obfuscarExe = Join-Path $artifacts 'tools\obfuscar-2.2.50\pkg\tools\Obfuscar.Console.exe'
$obfuscarXml = Join-Path $artifacts 'obfuscar.xml'
$rawDir = Join-Path $artifacts 'release-raw'
$obfDir = Join-Path $artifacts 'release-obf'

function Step([string]$msg) { Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Fail([string]$msg) { throw "[build-release] $msg" }

# ---- 0. 版本号与前置检查 ----
if (-not $Version) {
    [xml]$proj = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'src\RFIDPostPro.App\RFIDPostPro.App.csproj')
    $Version = @($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
}
if (-not $Version) { Fail '无法从 RFIDPostPro.App.csproj 读取 <Version>' }
if (-not (Test-Path $obfuscarExe)) { Fail "找不到 Obfuscar：$obfuscarExe" }
if (-not (Test-Path $obfuscarXml)) { Fail "找不到混淆配置：$obfuscarXml" }

$stageDir = Join-Path $artifacts "RFIDPostPro-${Version}-win-x64"
$zipPath = Join-Path $artifacts "RFIDPostPro-${Version}-win-x64.zip"
$sumPath = Join-Path $artifacts "SHA256SUMS-${Version}.txt"
$smokeDir = Join-Path $artifacts "_smoke_${Version}"
Write-Host "版本：$Version    仓库：$root"

# ---- 1. 清理本次产物（不删旧版本 zip，保留回滚基线） ----
Step '清理上一次中间产物与同版本 zip'
foreach ($d in @($rawDir, $obfDir, $stageDir, $smokeDir)) {
    if (Test-Path $d) { Remove-Item -Recurse -Force $d }
}
foreach ($f in @($zipPath, $sumPath)) {
    if (Test-Path $f) { Remove-Item -Force $f }
}
New-Item -ItemType Directory -Force -Path $rawDir | Out-Null

# ---- 2. Release 构建 ----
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

foreach ($n in @('RFIDPostPro.Tests.exe', 'RFIDPostPro.Tests.exe.config')) {
    $src = Join-Path $testsOut $n
    if (-not (Test-Path $src)) { Fail "测试输出目录缺少 $n：$testsOut" }
    Copy-Item $src (Join-Path $rawDir $n) -Force
}

# ---- 4. 运行 Obfuscar（配置路径替换为当前仓库） ----
Step '运行 Obfuscar 混淆'
$resolvedXml = Join-Path $artifacts 'obfuscar.resolved.xml'
$xmlText = [IO.File]::ReadAllText($obfuscarXml, [Text.Encoding]::UTF8)
$xmlText = $xmlText.Replace('E:\Project\RFIDPostPro', $root)
[IO.File]::WriteAllText($resolvedXml, $xmlText, (New-Object Text.UTF8Encoding($false)))
& $obfuscarExe $resolvedXml
if ($LASTEXITCODE -ne 0) { Fail "Obfuscar 失败（退出码 $LASTEXITCODE），详见 artifacts\obfuscar.log" }
if (-not (Test-Path (Join-Path $obfDir 'RFIDPostPro.exe'))) { Fail 'Obfuscar 未产出 release-obf\RFIDPostPro.exe' }

# ---- 5. 补齐依赖 ----
Step '把未参与的第三方依赖补进 release-obf'
Get-ChildItem $rawDir -File | Where-Object { -not (Test-Path (Join-Path $obfDir $_.Name)) } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $obfDir $_.Name) -Force
}

# ---- 5.1 混淆后 golden 用例回归 ----
Step '运行混淆后的 golden 用例'
$testExe = Join-Path $obfDir 'RFIDPostPro.Tests.exe'
if (-not (Test-Path $testExe)) { Fail '混淆输出中没有 RFIDPostPro.Tests.exe' }
$testOut = @(& $testExe)
$testExit = $LASTEXITCODE
$testOut | Select-Object -Last 3 | ForEach-Object { Write-Host "  $_" }
$testLog = Join-Path $artifacts 'tests-obf.log'
[IO.File]::WriteAllLines($testLog, [string[]]$testOut, [Text.Encoding]::UTF8)
if ($testExit -ne 0) { Fail "混淆后 golden 用例失败（退出码 $testExit），详见 artifacts\tests-obf.log" }

# ---- 6. 组装发布目录 ----
Step '组装发布目录（混淆输出 + appsettings.json）'
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
Get-ChildItem $obfDir -File | Where-Object {
    ($rawExt -contains $_.Extension.ToLowerInvariant()) -and ($_.Name -notlike 'RFIDPostPro.Tests*')
} | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $stageDir $_.Name) -Force
}
Copy-Item (Join-Path $exeDir 'appsettings.json') (Join-Path $stageDir 'appsettings.json') -Force
if (-not (Test-Path (Join-Path $stageDir 'appsettings.json'))) { Fail '发布目录缺少 appsettings.json' }

$forbidden = @(Get-ChildItem $stageDir -Recurse -File | Where-Object {
    ($_.Extension.ToLowerInvariant() -eq '.pdb') -or
    ($_.Name -like 'RFIDPostPro.Tests*') -or
    ($_.Name -eq 'LicenseSignKey.dat')
})
if ($forbidden.Count -gt 0) {
    Fail ('发布目录含禁止分发的文件：' + (($forbidden | ForEach-Object { $_.Name }) -join ', '))
}
Write-Host ("发布目录文件数：{0}" -f (Get-ChildItem $stageDir -File).Count)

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
Get-ChildItem $stageDir -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumLines.Add("$h  $($_.Name)")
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
