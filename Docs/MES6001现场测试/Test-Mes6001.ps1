#requires -Version 3.0
<#
Test-Mes6001.ps1 - bare TCP probe for MES port 6001.

What it does
  Group 0 : connect only, send nothing (control group, observes how long the
            idle connection stays open and whether the peer resets/closes it).
  Group 1-6: open a fresh TCP connection, send one frame, wait up to
            ReplyTimeoutMs for a reply, and report how the connection ended:
              REPLY / FIN / RST / TIMEOUT / SEND_FAIL / CONNECT_FAIL / SKIPPED

Important
  - Exit RFIDPostPro.exe (and any old client) before running this test.
  - The script does NOT modify any configuration file.
  - Every short-lived probe connection is closed at the end of its group.
  - All output is written to mes6001-test-<timestamp>.txt next to this script.

Usage
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-Mes6001.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File .\Test-Mes6001.ps1 -Server 10.254.0.12 -Port 6001 -Carrier 1871 -Station 0013
#>
param(
    [string]$Server = "10.254.0.12",
    [int]$Port = 6001,
    [string]$Carrier = "1871",
    [string]$Station = "0013",
    [int]$ConnectTimeoutMs = 3000,
    [int]$ReplyTimeoutMs = 2000,
    [int]$IdleSeconds = 10,
    [string]$OutFile = ""
)

$ErrorActionPreference = 'Continue'

function Write-Log {
    param([string]$Text)
    $line = '[{0}] {1}' -f (Get-Date -Format 'HH:mm:ss.fff'), $Text
    Write-Host $line
    try {
        [System.IO.File]::AppendAllText($script:LogPath, $line + "`r`n", [System.Text.Encoding]::UTF8)
    } catch { }
}

function Format-Bytes {
    param([byte[]]$Bytes)
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return '(none)' }
    $asciiParts = @()
    $hexParts = @()
    foreach ($b in $Bytes) {
        if ($b -ge 32 -and $b -le 126) { $asciiParts += [char]$b } else { $asciiParts += '.' }
        $hexParts += ('{0:X2}' -f $b)
    }
    return ('ASCII=' + (-join $asciiParts) + ' | HEX=' + ($hexParts -join ' '))
}

function Invoke-OneProbe {
    param(
        [string]$TargetServer,
        [int]$TargetPort,
        [byte[]]$Payload,
        [bool]$Send,
        [int]$WaitMs,
        [int]$ConnTimeoutMs,
        [int]$ReplyMs
    )

    $result = New-Object PSObject -Property @{
        Outcome   = 'ERROR'
        ConnectMs = 0
        ElapsedMs = 0
        Reply     = @()
        Detail    = ''
    }

    $tcp = $null
    try {
        $tcp = New-Object System.Net.Sockets.TcpClient
        $tcp.NoDelay = $true

        # ---------- connect with timeout ----------
        $swConnect = [System.Diagnostics.Stopwatch]::StartNew()
        $iar = $tcp.BeginConnect($TargetServer, $TargetPort, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne($ConnTimeoutMs)) {
            $result.Outcome = 'CONNECT_FAIL'
            $result.Detail = ('connect timeout after {0} ms' -f $ConnTimeoutMs)
            try { $tcp.Close() } catch { }
            return $result
        }
        try {
            $tcp.EndConnect($iar)
        } catch {
            $result.Outcome = 'CONNECT_FAIL'
            $result.Detail = 'connect failed: ' + $_.Exception.Message
            try { $tcp.Close() } catch { }
            return $result
        }
        $swConnect.Stop()
        $result.ConnectMs = $swConnect.ElapsedMilliseconds

        $stream = $tcp.GetStream()
        $stream.WriteTimeout = [Math]::Max(500, $ConnTimeoutMs)

        $swRun = [System.Diagnostics.Stopwatch]::StartNew()

        # ---------- optional send ----------
        if ($Send) {
            try {
                $stream.Write($Payload, 0, $Payload.Length)
                $stream.Flush()
            } catch {
                $result.Outcome = 'SEND_FAIL'
                $result.Detail = 'send failed: ' + $_.Exception.Message
                try { $tcp.Close() } catch { }
                return $result
            }
            Write-Log ('  TX ({0} bytes): {1}' -f $Payload.Length, (Format-Bytes $Payload))
        } else {
            Write-Log '  (connected, sending nothing - control group)'
        }

        # ---------- read until reply / close / timeout ----------
        $buf = New-Object byte[] 4096
        $received = New-Object System.Collections.ArrayList
        $lastDataMs = -1
        $disconnected = $false

        while ($true) {
            $elapsed = $swRun.ElapsedMilliseconds
            if ($Send) {
                if ($received.Count -gt 0 -and ($elapsed - $lastDataMs) -ge 350) { break }
                if ($elapsed -ge $ReplyMs) { break }
            } else {
                if ($elapsed -ge $WaitMs) { break }
            }

            $readable = $false
            try {
                $readable = $tcp.Client.Poll(50000, [System.Net.Sockets.SelectMode]::SelectRead)
            } catch {
                $result.Outcome = 'RST'
                $result.Detail = 'poll error: ' + $_.Exception.Message
                $disconnected = $true
                break
            }
            if (-not $readable) { continue }

            $n = 0
            try {
                $n = $stream.Read($buf, 0, $buf.Length)
            } catch {
                $inner = $_.Exception
                while ($null -ne $inner -and -not ($inner -is [System.Net.Sockets.SocketException])) {
                    $inner = $inner.InnerException
                }
                $result.Outcome = 'RST'
                if ($null -ne $inner) {
                    $result.Detail = 'connection reset/aborted: ' + $inner.SocketErrorCode.ToString()
                } else {
                    $result.Detail = 'read error: ' + $_.Exception.Message
                }
                if ($received.Count -gt 0) {
                    $result.Detail = $result.Detail + ('; received {0} bytes before reset' -f $received.Count)
                }
                $disconnected = $true
                break
            }

            if ($n -eq 0) {
                if ($Send -and $received.Count -gt 0) {
                    # Same rule as the built-in probe: bytes already received + FIN = reply received.
                    $result.Outcome = 'REPLY'
                    $result.Detail = ('received {0} bytes; peer closed connection after reply (FIN)' -f $received.Count)
                } else {
                    $result.Outcome = 'FIN'
                    $result.Detail = 'peer closed connection gracefully (FIN)'
                }
                $disconnected = $true
                break
            }

            $chunk = New-Object byte[] $n
            [Array]::Copy($buf, 0, $chunk, 0, $n)
            foreach ($b in $chunk) { [void]$received.Add($b) }
            $lastDataMs = $swRun.ElapsedMilliseconds
            Write-Log ('  RX ({0} bytes): {1}' -f $n, (Format-Bytes $chunk))
        }

        $swRun.Stop()
        $result.ElapsedMs = $swRun.ElapsedMilliseconds
        if ($received.Count -gt 0) {
            $result.Reply = $received.ToArray([byte])
        }

        if (-not $disconnected) {
            if ($Send) {
                if ($received.Count -gt 0) {
                    $result.Outcome = 'REPLY'
                    $result.Detail = ('received {0} bytes' -f $received.Count)
                } else {
                    $result.Outcome = 'TIMEOUT'
                    $result.Detail = 'no reply within timeout; connection stayed open'
                }
            } else {
                if ($received.Count -gt 0) {
                    $result.Outcome = 'UNEXPECTED_DATA'
                    $result.Detail = ('control connection received {0} bytes without sending anything' -f $received.Count)
                } else {
                    $result.Outcome = 'HELD'
                    $result.Detail = ('idle for {0} ms without being closed' -f $result.ElapsedMs)
                }
            }
        }

        try { $tcp.Close() } catch { }
        return $result
    } catch {
        $result.Outcome = 'ERROR'
        $result.Detail = $_.Exception.Message
        if ($null -ne $tcp) { try { $tcp.Close() } catch { } }
        return $result
    }
}

# ==================== main ====================

$scriptDir = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDir)) { $scriptDir = (Get-Location).Path }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

if ([string]::IsNullOrWhiteSpace($OutFile)) {
    $OutFile = Join-Path $scriptDir ('mes6001-test-' + $stamp + '.txt')
}
try {
    $parent = Split-Path -Parent $OutFile
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        [void](New-Item -ItemType Directory -Path $parent -Force)
    }
    [System.IO.File]::WriteAllText($OutFile, '', [System.Text.Encoding]::UTF8)
} catch {
    $OutFile = Join-Path $env:TEMP ('mes6001-test-' + $stamp + '.txt')
    try { [System.IO.File]::WriteAllText($OutFile, '', [System.Text.Encoding]::UTF8) } catch { }
}
$script:LogPath = $OutFile

Write-Log '============================================================'
Write-Log 'MES TCP bare probe (RFIDPostPro field test)'
Write-Log ('Start       : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
Write-Log ('Computer    : ' + $env:COMPUTERNAME + '  User: ' + $env:USERNAME)
Write-Log ('OS          : ' + [System.Environment]::OSVersion.VersionString)
Write-Log ('PowerShell  : ' + $PSVersionTable.PSVersion.ToString())
Write-Log ('Target      : ' + $Server + ':' + $Port)
Write-Log ('Carrier     : ' + $Carrier + '   Station: ' + $Station)
Write-Log ('Timeouts    : connect=' + $ConnectTimeoutMs + 'ms reply=' + $ReplyTimeoutMs + 'ms idle=' + ($IdleSeconds * 1000) + 'ms')
Write-Log ('Log file    : ' + $script:LogPath)
Write-Log '============================================================'

# ---- precondition: no RFIDPostPro / old client running ----
$running = @(Get-Process -Name 'RFIDPostPro', '1004RFID' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    $names = ($running | ForEach-Object { $_.ProcessName + '(' + $_.Id + ')' }) -join ', '
    Write-Log ('WARNING: process still running: ' + $names)
    Write-Log 'Please exit RFIDPostPro (and any old client) first, then run this test again.'
    Write-Log 'This test must run alone so the server sees only one client.'
    Write-Host ''
    Write-Host ('Log file: ' + $script:LogPath)
    exit 2
}

# ---- netstat snapshot before ----
$portPattern = ':' + $Port + '(\s|$)'
Write-Log ''
Write-Log ('--- netstat -ano (port ' + $Port + ') before test ---')
$nsBefore = @(& netstat -ano 2>$null | Where-Object { $_ -match $portPattern })
if ($nsBefore.Count -eq 0) {
    Write-Log ('  (no socket on port ' + $Port + ')')
} else {
    foreach ($line in $nsBefore) { Write-Log ('  ' + ([string]$line).Trim()) }
}

# ---- test cases (same 7 formats as the built-in MES probe) ----
$crlf = "`r`n"
$lf = "`n"
$cases = @(
    @{ Id = '0'; Title = 'control: connect only, send nothing'; Send = $false; Text = '' },
    @{ Id = '1'; Title = ('production actual: @X' + $Carrier + '&' + $Station + ':OK + CRLF'); Send = $true; Text = ('@X' + $Carrier + '&' + $Station + ':OK' + $crlf) },
    @{ Id = '2'; Title = ('station with _1: @X' + $Carrier + '&' + $Station + '_1:OK + CRLF'); Send = $true; Text = ('@X' + $Carrier + '&' + $Station + '_1:OK' + $crlf) },
    @{ Id = '3'; Title = 'customer example: @X0028&0006_1:OK + CRLF'; Send = $true; Text = ('@X0028&0006_1:OK' + $crlf) },
    @{ Id = '4'; Title = ('LF only: @X' + $Carrier + '&' + $Station + ':OK + LF'); Send = $true; Text = ('@X' + $Carrier + '&' + $Station + ':OK' + $lf) },
    @{ Id = '5'; Title = ('no line ending: @X' + $Carrier + '&' + $Station + ':OK'); Send = $true; Text = ('@X' + $Carrier + '&' + $Station + ':OK') },
    @{ Id = '6'; Title = ('4-digit carrier + _1: @X0028&' + $Station + '_1:OK + CRLF'); Send = $true; Text = ('@X0028&' + $Station + '_1:OK' + $crlf) }
)

$results = New-Object System.Collections.ArrayList
$shortCircuit = $false

foreach ($c in $cases) {
    $id = [string]$c.Id

    if ($shortCircuit) {
        Write-Log ''
        Write-Log ('[{0}] {1} -> SKIPPED (control group failed; no bytes sent)' -f $id, $c.Title)
        [void]$results.Add((New-Object PSObject -Property @{
            Id = $id; Title = [string]$c.Title; Outcome = 'SKIPPED'
            ConnectMs = 0; ElapsedMs = 0; Detail = 'skipped'
        }))
        continue
    }

    Write-Log ''
    Write-Log ('[{0}] {1}' -f $id, $c.Title)

    if ($c.Send) {
        $payload = [System.Text.Encoding]::ASCII.GetBytes([string]$c.Text)
        $shown = (([string]$c.Text).Replace("`r", '\r')).Replace("`n", '\n')
        Write-Log ('  frame text: ' + $shown)
        $r = Invoke-OneProbe -TargetServer $Server -TargetPort $Port -Payload $payload -Send $true -WaitMs 0 -ConnTimeoutMs $ConnectTimeoutMs -ReplyMs $ReplyTimeoutMs
    } else {
        $r = Invoke-OneProbe -TargetServer $Server -TargetPort $Port -Payload $null -Send $false -WaitMs ($IdleSeconds * 1000) -ConnTimeoutMs $ConnectTimeoutMs -ReplyMs $ReplyTimeoutMs
    }

    Write-Log ('  RESULT: {0}  connect_ms={1}  elapsed_ms={2}  {3}' -f $r.Outcome, $r.ConnectMs, $r.ElapsedMs, $r.Detail)

    [void]$results.Add((New-Object PSObject -Property @{
        Id = $id; Title = [string]$c.Title; Outcome = [string]$r.Outcome
        ConnectMs = $r.ConnectMs; ElapsedMs = $r.ElapsedMs; Detail = [string]$r.Detail
    }))

    # Same short-circuit rule as the built-in probe: control failed to connect or was reset.
    if ($id -eq '0' -and ($r.Outcome -eq 'CONNECT_FAIL' -or $r.Outcome -eq 'RST')) {
        $shortCircuit = $true
    }

    if ($c.Send) { Start-Sleep -Milliseconds 200 }
}

# ---- netstat snapshot after ----
Write-Log ''
Write-Log ('--- netstat -ano (port ' + $Port + ') after test ---')
$nsAfter = @(& netstat -ano 2>$null | Where-Object { $_ -match $portPattern })
if ($nsAfter.Count -eq 0) {
    Write-Log ('  (no socket on port ' + $Port + ')')
} else {
    foreach ($line in $nsAfter) { Write-Log ('  ' + ([string]$line).Trim()) }
}

# ---- summary ----
Write-Log ''
Write-Log '=== SUMMARY ==='
foreach ($row in $results) {
    Write-Log ('  [{0}] {1,-16} {2}' -f $row.Id, $row.Outcome, $row.Title)
}

$controlRow = $results | Where-Object { $_.Id -eq '0' } | Select-Object -First 1
$replyRows = @($results | Where-Object { $_.Outcome -eq 'REPLY' })
$sentRows = @($results | Where-Object { $_.Id -ne '0' })
$closedSent = @($sentRows | Where-Object { $_.Outcome -eq 'RST' -or $_.Outcome -eq 'FIN' })
$timeoutSent = @($sentRows | Where-Object { $_.Outcome -eq 'TIMEOUT' })
$skippedRows = @($results | Where-Object { $_.Outcome -eq 'SKIPPED' })

Write-Log ''
if ($replyRows.Count -gt 0) {
    $ids = ($replyRows | ForEach-Object { $_.Id }) -join ', '
    Write-Log ('CONCLUSION: reply received from group(s) ' + $ids + ' -> this message format is accepted.')
    Write-Log 'NEXT: use the replied format in RFIDPostPro (MES settings: message template, line ending, station suffix), then run the built-in MES probe again.'
} elseif ($null -ne $controlRow -and ($controlRow.Outcome -eq 'CONNECT_FAIL' -or $controlRow.Outcome -eq 'RST')) {
    Write-Log 'CONCLUSION: control group failed (connect failed or reset right after connect); message format was NOT verified.'
    Write-Log 'NEXT: make sure RFIDPostPro and any other client are closed (check PID from netstat above), then retest.'
    Write-Log '      Ask the MES engineer to check the port service log: single-connection limit, source-IP policy, firewall, or port mapping.'
} elseif ($null -ne $controlRow -and $controlRow.Outcome -eq 'HELD' -and $closedSent.Count -gt 0 -and $timeoutSent.Count -eq 0 -and $skippedRows.Count -eq 0) {
    Write-Log 'CONCLUSION: control connection stayed open, but every sent format was reset/closed right after data -> data-triggered reset.'
    Write-Log '  It can be the 6001 application rejecting this protocol/frame, OR a firewall/IPS/gateway on the path injecting RST.'
    Write-Log 'NEXT: capture tcp.port==6001 during the test (Wireshark, or pktmon/netsh trace); compare ACK-before-RST and RST TTL vs SYN-ACK TTL.'
    Write-Log '      Send this file + pcap + MES server log to MES (protocol/frame format) and IT (in-path security device / policy).'
} elseif ($null -ne $controlRow -and $controlRow.Outcome -eq 'HELD' -and $timeoutSent.Count -eq $sentRows.Count) {
    Write-Log 'CONCLUSION: connections stay open but no reply to any format (all TIMEOUT).'
    Write-Log 'NEXT: ask the MES engineer whether the port expects a handshake/registration frame, or whether the bytes reached the application.'
} else {
    Write-Log 'CONCLUSION: mixed results - read the per-group table above and send this file to the developer / MES engineer.'
}

Write-Log ''
Write-Log ('END ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
Write-Host ''
Write-Host '============================================================'
Write-Host ('Result file: ' + $script:LogPath)
Write-Host 'Please send this file together with the pcap and appsettings.json to the developer.'
Write-Host '============================================================'
exit 0
