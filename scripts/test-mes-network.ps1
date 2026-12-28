# =============================================================================
# RFIDPostPro 现场 MES 网络排查脚本（v1.0.0，只读诊断，不修改任何网络配置）
#
# 用途：当现场出现「MES 服务器重连失败」「连接超时」「拒绝连接」时，在工控机上
#       一键采集本机 IP/DHCP/路由、网关与 MES 的连通性、TCP 端口、ARP，并给出结论。
#
# 用法（在工控机 PowerShell 里执行，无需管理员权限）：
#   powershell -ExecutionPolicy Bypass -File scripts\test-mes-network.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\test-mes-network.ps1 -MesIp 10.254.0.12 -MesPort 6001
#   powershell -ExecutionPolicy Bypass -File scripts\test-mes-network.ps1 -SkipTracert
#
# 默认从 appsettings.json 读取 MES 地址/端口（查找顺序：脚本同目录 → ..\00_ExeBuild →
# ..\appsettings.json），读不到时回退 10.254.0.12:6001。
#
# 退出码：0 = MES TCP 端口可连；2 = MES TCP 端口不可连；1 = 脚本参数/环境异常
# =============================================================================
[CmdletBinding()]
param(
    [string]$MesIp = '',
    [int]$MesPort = 0,
    [string]$Gateway = '',
    [string]$ConfigPath = '',
    [int]$PingCount = 4,
    [int]$TcpTimeoutMs = 5000,
    [switch]$SkipTracert
)

$ErrorActionPreference = 'Continue'

function Section([string]$title) {
    Write-Host ''
    Write-Host ('=== ' + $title + ' ===') -ForegroundColor Cyan
}

function Write-Item([string]$label, [string]$value) {
    Write-Host ('  {0,-22} {1}' -f ($label + '：'), $value)
}

function Find-AppSettings {
    if ($ConfigPath) {
        if (Test-Path -LiteralPath $ConfigPath) { return (Resolve-Path -LiteralPath $ConfigPath).Path }
        return $null
    }
    $candidates = @(
        (Join-Path $PSScriptRoot 'appsettings.json'),
        (Join-Path $PSScriptRoot '..\00_ExeBuild\appsettings.json'),
        (Join-Path $PSScriptRoot '..\appsettings.json')
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { return (Resolve-Path -LiteralPath $c).Path }
    }
    return $null
}

function Test-Ping([string]$target, [int]$count, [int]$timeoutMs) {
    $result = [pscustomobject]@{
        Target   = $target
        Sent     = $count
        Received = 0
        AvgMs    = $null
        Ok       = $false
        Raw      = @()
    }
    if (-not $target) { return $result }
    $lines = @(& ping.exe -n $count -w $timeoutMs $target 2>&1 | ForEach-Object { [string]$_ })
    $result.Raw = $lines
    $times = New-Object System.Collections.Generic.List[int]
    foreach ($line in $lines) {
        # 不按中文「来自…的回复」匹配，直接找 TTL= 与 time=/时间= 字段，兼容任意系统语言
        if ($line -match 'TTL=(\d+)') {
            $result.Received++
            if ($line -match '(?:time|时间)[=<]\s*(\d+)\s*ms') {
                $times.Add([int]$Matches[1])
            }
        }
    }
    if ($times.Count -gt 0) {
        $sum = 0
        foreach ($t in $times) { $sum += $t }
        $result.AvgMs = [Math]::Round($sum / $times.Count, 1)
    }
    $result.Ok = ($result.Received -gt 0)
    return $result
}

function Test-TcpPort([string]$target, [int]$port, [int]$timeoutMs) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $client.BeginConnect($target, $port, $null, $null)
        $connected = $ar.AsyncWaitHandle.WaitOne($timeoutMs, $false)
        if (-not $connected) {
            return [pscustomobject]@{ Ok = $false; ElapsedMs = $sw.ElapsedMilliseconds; Error = ('连接超时（' + $timeoutMs + ' ms 未建立 TCP 连接）') }
        }
        try {
            $client.EndConnect($ar)
        } catch {
            $inner = $_.Exception
            while ($inner.InnerException) { $inner = $inner.InnerException }
            return [pscustomobject]@{ Ok = $false; ElapsedMs = $sw.ElapsedMilliseconds; Error = $inner.Message }
        }
        return [pscustomobject]@{ Ok = $true; ElapsedMs = $sw.ElapsedMilliseconds; Error = '' }
    } catch {
        return [pscustomobject]@{ Ok = $false; ElapsedMs = $sw.ElapsedMilliseconds; Error = $_.Exception.Message }
    } finally {
        try { $client.Close() } catch { }
        $sw.Stop()
    }
}

# ---- 1. 读取 MES 配置 ----
Section '1. MES 配置（来自 appsettings.json）'
$settingsFile = Find-AppSettings
$cfgMesIp = ''
$cfgMesPort = 0
$cfgTransport = ''
if ($settingsFile) {
    try {
        $json = Get-Content -Raw -Encoding UTF8 -LiteralPath $settingsFile | ConvertFrom-Json
        if ($json -and $json.Mes) {
            if ($json.Mes.Ip) { $cfgMesIp = [string]$json.Mes.Ip }
            if ($json.Mes.Port) { $cfgMesPort = [int]$json.Mes.Port }
            if ($json.Mes.Transport) { $cfgTransport = [string]$json.Mes.Transport }
        }
        Write-Item '配置文件' $settingsFile
    } catch {
        Write-Item '配置文件' ($settingsFile + '（解析失败：' + $_.Exception.Message + '）')
    }
} else {
    Write-Item '配置文件' '未找到（使用命令行参数或默认值；如程序目录不同可用 -ConfigPath 指定）'
}
if (-not $MesIp) { $MesIp = if ($cfgMesIp) { $cfgMesIp } else { '10.254.0.12' } }
if ($MesPort -le 0) { $MesPort = if ($cfgMesPort -gt 0) { $cfgMesPort } else { 6001 } }
Write-Item 'MES 目标' ($MesIp + ':' + $MesPort)
if (-not $settingsFile -and -not $PSBoundParameters.ContainsKey('MesIp')) {
    Write-Host '  提示：未找到 appsettings.json，当前按默认 MES 目标探测；请确认与现场程序配置一致（可用 -ConfigPath 指定运行目录的 appsettings.json）。' -ForegroundColor Yellow
}
if ($cfgTransport) { Write-Item '传输方式' $cfgTransport }
if ($cfgTransport -and $cfgTransport -ne 'TcpClient') {
    Write-Host '  注意：当前配置不是 TcpClient，本脚本只探测 TCP 端口连通性。' -ForegroundColor Yellow
}

# ---- 2. 本机网卡 / DHCP / 网关 ----
Section '2. 本机网卡与 DHCP'
$adapters = @()
try {
    $adapters = @(Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=TRUE' -ErrorAction Stop)
} catch {
    Write-Item '网卡信息' ('读取失败：' + $_.Exception.Message)
}

$primaryAdapter = $null
$detectedGateway = ''
$localIpv4s = New-Object System.Collections.Generic.List[string]
foreach ($a in $adapters) {
    $ipv4 = @($a.IPAddress | Where-Object { $_ -match '^\d{1,3}(\.\d{1,3}){3}$' })
    $gw = @($a.DefaultIPGateway | Where-Object { $_ -match '^\d{1,3}(\.\d{1,3}){3}$' })
    if ($ipv4.Count -eq 0 -and $gw.Count -eq 0) { continue }
    Write-Host ('  [' + $a.Description + ']') -ForegroundColor White
    Write-Item '   MAC' ([string]$a.MACAddress)
    Write-Item '   IPv4' ($ipv4 -join ', ')
    # WMI 的 IPSubnet 会混入 IPv6 前缀长度（如 "64"），只取 IPv4 点分十进制掩码
    $subnets = @($a.IPSubnet | Where-Object { $_ -match '^\d{1,3}(\.\d{1,3}){3}$' })
    Write-Item '   子网掩码' ($subnets -join ', ')
    Write-Item '   默认网关' $(if ($gw.Count -gt 0) { $gw -join ', ' } else { '（无）' })
    Write-Item '   DHCP 启用' ([string]$a.DHCPEnabled)
    if ($a.DHCPEnabled) {
        Write-Item '   DHCP 服务器' ([string]$a.DHCPServer)
        # 个别网卡驱动会返回 1947 年之类的垃圾时间，按 2000 年以前视为无效，避免误报「已过期」
        $obtained = $null
        $expires = $null
        try { if ($a.DHCPLeaseObtained) { $obtained = [datetime]$a.DHCPLeaseObtained } } catch { }
        try { if ($a.DHCPLeaseExpires) { $expires = [datetime]$a.DHCPLeaseExpires } } catch { }
        if ($obtained -and $obtained.Year -ge 2000) {
            Write-Item '   租约获取时间' $obtained.ToString('yyyy-MM-dd HH:mm:ss')
        }
        if ($expires -and $expires.Year -ge 2000) {
            $left = $expires - (Get-Date)
            $state = if ($left.TotalSeconds -gt 0) { '有效，剩余 ' + [Math]::Floor($left.TotalHours) + ' 小时' } else { '已过期' }
            Write-Item '   租约到期时间' ($expires.ToString('yyyy-MM-dd HH:mm:ss') + '（' + $state + '）')
        } elseif ($obtained -or $expires) {
            Write-Item '   租约时间' '网卡驱动返回的时间无效，已忽略（是否经 DHCP 以 ipconfig /all 为准）'
        }
    }
    foreach ($ip in $ipv4) { $localIpv4s.Add($ip) }
    if ($gw.Count -gt 0 -and -not $detectedGateway) {
        $detectedGateway = $gw[0]
        $primaryAdapter = $a
    }
}
if (-not $Gateway) { $Gateway = $detectedGateway }
if ($Gateway) { Write-Item '本次使用网关' $Gateway } else { Write-Item '本次使用网关' '未探测到（可用 -Gateway 指定）' }

# ---- 3. 路由（到 MES IP 的下一跳） ----
Section ('3. 到 MES (' + $MesIp + ') 的路由')
try {
    $routes = @(Find-NetRoute -RemoteIPAddress $MesIp -ErrorAction Stop)
    if ($routes.Count -gt 0) {
        # Find-NetRoute 会返回两个对象：「源地址选择」带 IPAddress +「匹配路由」带 NextHop，合并为一行展示
        $srcObj = $null
        $routeObj = $null
        foreach ($r in $routes) {
            $names = @($r.PSObject.Properties | ForEach-Object { $_.Name })
            if (-not $srcObj -and ($names -contains 'IPAddress') -and $r.IPAddress) { $srcObj = $r }
            if (-not $routeObj -and ($names -contains 'NextHop')) { $routeObj = $r }
        }
        $srcIp = if ($srcObj) { [string]$srcObj.IPAddress } else { '' }
        $hopRaw = if ($routeObj) { [string]$routeObj.NextHop } else { '' }
        $hop = if ([string]::IsNullOrEmpty($hopRaw) -or $hopRaw -eq '0.0.0.0') { '直连（本机路由）' } else { $hopRaw }
        $ifAlias = if ($routeObj) { [string]$routeObj.InterfaceAlias } elseif ($srcObj) { [string]$srcObj.InterfaceAlias } else { '' }
        $dest = if ($routeObj -and $routeObj.DestinationPrefix) { [string]$routeObj.DestinationPrefix } else { '' }
        $line = '  来源 IP：' + $srcIp + '    下一跳：' + $hop + '    接口：' + $ifAlias
        if ($dest) { $line += '    匹配路由：' + $dest }
        Write-Host $line
    }
} catch {
    Write-Item '路由查询' ('Find-NetRoute 不可用或失败：' + $_.Exception.Message)
    $rawRoute = @(& route.exe print -4 $MesIp 2>&1 | ForEach-Object { [string]$_ })
    foreach ($line in $rawRoute) { Write-Host ('  ' + $line) }
}

# ---- 4. ping 本机 / 网关 / MES ----
Section '4. 连通性测试（ping）'
$pingLocal = Test-Ping '127.0.0.1' 2 1000
Write-Item 'ping 127.0.0.1' ($pingLocal.Received.ToString() + '/' + $pingLocal.Sent.ToString() + ' 通')

$pingGw = $null
if ($Gateway) {
    $pingGw = Test-Ping $Gateway $PingCount 1000
    $gwText = $pingGw.Received.ToString() + '/' + $pingGw.Sent.ToString() + ' 通'
    if ($pingGw.Ok -and $pingGw.AvgMs -ne $null) { $gwText += '，平均 ' + $pingGw.AvgMs + ' ms' }
    Write-Item ('ping 网关 ' + $Gateway) $gwText
    if (-not $pingGw.Ok) {
        foreach ($line in $pingGw.Raw) { if ($line.Trim()) { Write-Host ('    ' + $line) -ForegroundColor DarkGray } }
    }
} else {
    Write-Item 'ping 网关' '跳过（未探测到网关）'
}

$pingMes = Test-Ping $MesIp $PingCount 1000
$mesText = $pingMes.Received.ToString() + '/' + $pingMes.Sent.ToString() + ' 通'
if ($pingMes.Ok -and $pingMes.AvgMs -ne $null) { $mesText += '，平均 ' + $pingMes.AvgMs + ' ms' }
Write-Item ('ping MES ' + $MesIp) $mesText
if (-not $pingMes.Ok) {
    foreach ($line in $pingMes.Raw) { if ($line.Trim()) { Write-Host ('    ' + $line) -ForegroundColor DarkGray } }
}

# ---- 5. TCP 端口探测 ----
Section ('5. MES TCP 端口探测（' + $MesIp + ':' + $MesPort + '）')
$tcp = Test-TcpPort $MesIp $MesPort $TcpTimeoutMs
if ($tcp.Ok) {
    Write-Item 'TCP 连接' ('成功，耗时 ' + $tcp.ElapsedMs + ' ms（端口可达）')
} else {
    Write-Item 'TCP 连接' ('失败，耗时 ' + $tcp.ElapsedMs + ' ms')
    Write-Item '失败原因' $tcp.Error
}

# ---- 6. tracert ----
if ($SkipTracert) {
    Section '6. tracert（已按参数跳过）'
} else {
    Section ('6. tracert -d -h 10 -w 1000 ' + $MesIp)
    $traceLines = @(& tracert.exe -d -h 10 -w 1000 $MesIp 2>&1 | ForEach-Object { [string]$_ })
    foreach ($line in $traceLines) {
        if ($line.Trim()) { Write-Host ('  ' + $line) }
    }
}

# ---- 7. ARP ----
Section '7. ARP 表（arp -a，看网关 MAC 是否学到）'
$arpLines = @(& arp.exe -a 2>&1 | ForEach-Object { [string]$_ })
foreach ($line in $arpLines) {
    if ($line.Trim()) { Write-Host ('  ' + $line) }
}

# ---- 8. 结论与交给 IT 的信息 ----
Section '8. 结论'
$exitCode = 0
if (-not $pingLocal.Ok) {
    Write-Host '  本机 127.0.0.1 都不通：TCP/IP 协议栈异常，先重启网卡/系统。' -ForegroundColor Red
} elseif ($Gateway -and $pingGw -and -not $pingGw.Ok) {
    Write-Host '  网关 ping 不通：本机到网关这一跳就有问题（网线/交换机端口/VLAN/网卡绑定）。' -ForegroundColor Red
    Write-Host '  把本脚本完整输出交 IT，重点核对：MAC 白名单绑定、交换机端口 VLAN、DHCP 绑定。' -ForegroundColor Yellow
} elseif (-not $pingMes.Ok -and -not $tcp.Ok) {
    Write-Host '  网关通，但到 MES 不通（ping 与 TCP 都失败）：断点在网关之后（网关路由/防火墙 ACL/MES 服务器）。' -ForegroundColor Yellow
    Write-Host ('  请 IT 在网关 ' + $Gateway + ' 上核对：') -ForegroundColor Yellow
    Write-Host ('    · 到 ' + $MesIp + ' 的路由与下一跳（display ip routing-table ' + $MesIp + ' 或 show ip route ' + $MesIp + '）')
    Write-Host ('    · 是否放行本机 IP/MAC 到 ' + $MesIp + ':' + $MesPort + '（ACL/白名单策略）')
    Write-Host ('    · MES 服务器 ' + $MesIp + ':' + $MesPort + ' 是否在线、监听是否正常')
    $exitCode = 2
} elseif ($pingMes.Ok -and -not $tcp.Ok) {
    Write-Host ('  MES IP 能 ping 通，但 TCP ' + $MesPort + ' 端口连不上：MES 服务未启动/监听端口不对/中间有端口策略。') -ForegroundColor Yellow
    Write-Host ('  请核对 MES 服务器 ' + $MesIp + ':' + $MesPort + ' 的监听状态，以及是否有防火墙只拦 TCP 不拦 ICMP。') -ForegroundColor Yellow
    $exitCode = 2
} elseif ($tcp.Ok) {
    Write-Host ('  MES TCP ' + $MesIp + ':' + $MesPort + ' 端口可达，网络链路正常。') -ForegroundColor Green
    Write-Host '  若上位机仍报「重连失败」，问题在应用层（报文格式/服务端拒绝/单连接限制），可看程序日志并联系 MES 侧。'
    $exitCode = 0
} else {
    Write-Host '  到 MES 的 ping 不通，但 TCP 端口可连（可能禁 ICMP）；网络可达。' -ForegroundColor Green
    $exitCode = 0
}

Write-Host ''
Write-Host ('本机信息（交给 IT 时一并附上）：MAC=' + $(if ($primaryAdapter) { $primaryAdapter.MACAddress } else { '未知' }) + '  IP=' + ($localIpv4s -join ',') + '  网关=' + $Gateway + '  MES=' + $MesIp + ':' + $MesPort)
exit $exitCode
