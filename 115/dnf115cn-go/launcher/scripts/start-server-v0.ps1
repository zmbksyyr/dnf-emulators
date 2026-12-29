[CmdletBinding()]
param(
    [string]$OutDir,
    [int]$Seconds = 900,
    [string]$BindHost = '127.0.0.1',
    [int]$ChannelPort = 39400,
    [int]$GamePort = 39401,
    [int]$ChannelPortBase = 39501,
    [int[]]$CheckPorts = @(39400, 39401, 40629),
    [string]$ServerExe,
    [string]$ServerCwd,
    [int]$ReadyTimeoutSeconds = 30
)
$ErrorActionPreference = 'Stop'
if (-not $ServerExe) { throw 'ServerExe is required: pass -ServerExe <path to your built channelprobe exe>' }
if (-not $ServerCwd) { throw 'ServerCwd is required: pass -ServerCwd <server working directory>' }
$launcherRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
if (-not $OutDir) { $OutDir = Join-Path $launcherRoot ('run-v0-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutDir = [IO.Path]::GetFullPath($OutDir)
if (-not $OutDir.StartsWith($launcherRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "OutDir must stay inside the launcher directory ($launcherRoot): $OutDir"
}
if (-not (Test-Path -LiteralPath $ServerExe)) { throw "server exe not found: $ServerExe" }
if (-not (Test-Path -LiteralPath $ServerCwd)) { throw "server cwd not found: $ServerCwd" }
$templatePath = Join-Path $PSScriptRoot 'server-launch-args-template.txt'
if (-not (Test-Path -LiteralPath $templatePath)) { throw "launch args template not found: $templatePath" }
$fixtures = Join-Path $launcherRoot 'fixtures'
foreach ($need in @('channel-default-2-33.json', 'script-v5-17gid-cn.bin', 'characters.sqlite')) {
    if (-not (Test-Path -LiteralPath (Join-Path $fixtures $need))) { throw "fixture missing: $(Join-Path $fixtures $need)" }
}
$listeners = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in $CheckPorts }
if ($listeners) {
    $detail = ($listeners | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort) pid=$($_.OwningProcess)" } | Sort-Object -Unique) -join '; '
    throw "ports already listening (refusing to start a second server): $detail"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
foreach ($name in @('channel-default-2-33.json', 'script-v5-17gid-cn.bin', 'characters.sqlite', 'characters.sqlite-wal', 'characters.sqlite-shm')) {
    $src = Join-Path $fixtures $name
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $OutDir $name) -Force }
}
$lines = Get-Content -LiteralPath $templatePath -Encoding UTF8
if ($lines.Count -lt 2 -or ($lines.Count % 2) -ne 0) { throw "invalid argv template (expected flag/value pairs): $templatePath" }
$serverArgs = [System.Collections.Generic.List[string]]::new()
for ($i = 0; $i -lt $lines.Count; $i += 2) {
    $flag = $lines[$i].Trim()
    $value = $lines[$i + 1]
    switch ($flag) {
        '-config' { $value = Join-Path $OutDir 'channel-default-2-33.json' }
        '-out' { $value = $OutDir }
        '-seconds' { $value = [string]$Seconds }
        '-database' { $value = Join-Path $OutDir 'characters.sqlite' }
        '-script-fixture' { $value = Join-Path $OutDir 'script-v5-17gid-cn.bin' }
        '-channel-addr' { $value = "${BindHost}:${ChannelPort}" }
        '-game-addr' { $value = "${BindHost}:${GamePort}" }
        '-channel-port-base' { $value = [string]$ChannelPortBase }
    }
    $serverArgs.Add($flag)
    $serverArgs.Add($value)
}
$argsFile = Join-Path $OutDir 'server_launch_args.txt'
Set-Content -LiteralPath $argsFile -Value $serverArgs -Encoding UTF8
$stdout = Join-Path $OutDir 'server.stdout.log'
$stderr = Join-Path $OutDir 'server.stderr.log'
$proc = Start-Process -FilePath $ServerExe -ArgumentList $serverArgs -WorkingDirectory $ServerCwd -RedirectStandardOutput $stdout -RedirectStandardError $stderr -WindowStyle Hidden -PassThru
Set-Content -LiteralPath (Join-Path $OutDir 'server.pid') -Value $proc.Id -Encoding ASCII
$deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
$ready = $false
while ((Get-Date) -lt $deadline) {
    if ($proc.HasExited) { break }
    if (Test-Path -LiteralPath $stdout) {
        try {
            $fs = [IO.File]::Open($stdout, 'Open', 'Read', 'ReadWrite')
            try {
                $sr = New-Object IO.StreamReader($fs)
                $text = $sr.ReadToEnd()
            } finally { $fs.Dispose() }
            if ($text.Contains('"kind":"ready"')) { $ready = $true; break }
        } catch { }
    }
    Start-Sleep -Milliseconds 200
}
if (-not $ready) {
    $tail = ''
    if (Test-Path -LiteralPath $stderr) { $tail = (Get-Content -LiteralPath $stderr -Tail 20 -ErrorAction SilentlyContinue) -join "`n" }
    try { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } } catch { }
    throw "server did not become ready within ${ReadyTimeoutSeconds}s. stderr tail:`n$tail"
}
$listenDeadline = (Get-Date).AddSeconds(10)
$lastListen = @()
while ((Get-Date) -lt $listenDeadline) {
    $lastListen = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in $CheckPorts }
    if (($lastListen | Select-Object -ExpandProperty LocalPort -Unique).Count -ge $CheckPorts.Count) { break }
    Start-Sleep -Milliseconds 200
}
$missing = @($CheckPorts | Where-Object { $p = $_; -not ($lastListen | Where-Object LocalPort -eq $p) })
if ($missing.Count -gt 0) {
    try { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } } catch { }
    throw "server ready but expected ports not listening: $($missing -join ', ')"
}
$runInfo = [ordered]@{
    pid = $proc.Id
    channel = "${BindHost}:${ChannelPort}"
    game = "${BindHost}:${GamePort}"
    channel_port_base = $ChannelPortBase
    ready = $true
    exe = $ServerExe
    started_utc = (Get-Date).ToUniversalTime().ToString('o')
    seconds = $Seconds
    out = $OutDir
}
$runInfo | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutDir 'run.json') -Encoding UTF8
[pscustomobject]@{ OutDir = $OutDir; Pid = $proc.Id; Ready = $true; Listening = ($lastListen | Sort-Object LocalPort -Unique | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" }) -join ', '; Stdout = $stdout; Stderr = $stderr } | Format-List