$ErrorActionPreference = 'Stop'
$homeDir = Split-Path -Parent $PSScriptRoot
$parent = Split-Path -Parent $homeDir
$serverExe = Join-Path $PSScriptRoot 's9a5.exe'
$data = Join-Path $homeDir 'data'
$ready = Join-Path $data 'run\ready.json'
$remembered = Join-Path $data 'client.txt'
Set-Location -LiteralPath $homeDir

function Find-Client {
    $dirs = @($homeDir, "$homeDir\V34.3.6.2_Full", $parent, "$parent\V34.3.6.2_Full")
    if ([IO.File]::Exists($remembered)) { $dirs += [IO.File]::ReadAllText($remembered).Trim() }
    foreach ($dir in $dirs) {
        if ($dir -and [IO.File]::Exists("$dir\DNF.exe") -and [IO.File]::Exists("$dir\Script.pvf")) { return $dir }
    }
    $dir = (Read-Host '请输入包含 DNF.exe 和 Script.pvf 的客户端文件夹路径').Trim().Trim('"')
    if (!$dir -or ![IO.File]::Exists("$dir\DNF.exe") -or ![IO.File]::Exists("$dir\Script.pvf")) {
        throw '未找到配套的 DNF.exe 和 Script.pvf，请检查解压位置。'
    }
    $dir = (Get-Item -LiteralPath $dir).FullName
    [IO.File]::WriteAllText($remembered, $dir)
    return $dir
}

$lock = [Threading.Mutex]::new($false, 'Local\S9A5Server.Player')
try { $owned = $lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
if (!$owned) { throw '服务端已经在启动或运行，请查看原终端窗口。' }
$server = $null
try {
    $p = Get-Content -LiteralPath "$PSScriptRoot\ports.json" -Raw | ConvertFrom-Json
    $ports = @($p.directory, $p.ordinary, $p.gm, $p.island)
    $listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    foreach ($ep in $listeners) {
        if ($ep.Port -in $ports -and ([Net.IPAddress]::IsLoopback($ep.Address) -or $ep.Address.Equals([Net.IPAddress]::Any))) {
            throw "端口 $($ep.Port) 已占用，请先关闭旧服务端。"
        }
    }
    [void][IO.Directory]::CreateDirectory($data)
    $client = Find-Client
    $config = @{
        directory = $p.directory; ordinary = $p.ordinary; gm = $p.gm; island = $p.island
        database = 's9a5-v1.sqlite3'; run_directory = 'run'
        pvf = @{path = "$client\Script.pvf"}
        logging = @{level = 'info'; unhandled_packet_max_bytes = 0; max_file_mb = 16; max_total_mb = 128; retention_days = 7}
    }
    [IO.File]::WriteAllText("$data\server.json", ($config | ConvertTo-Json -Depth 4))
    $env:DNF_RESOURCE_CACHE = "$data\cache"
    Write-Host "客户端目录  $client"
    Write-Host '正在启动服务端，加载完成后自动启动游戏。请保持此窗口开启。'
    $server = Start-Process -FilePath $serverExe -WorkingDirectory $homeDir -ArgumentList 'serve','data\server.json' -NoNewWindow -PassThru
    do {
        Start-Sleep -Milliseconds 200
        if ($server.HasExited) { throw '服务端启动失败，请查看上方日志。' }
        $r = $null
        if ([IO.File]::Exists($ready)) { $r = [IO.File]::ReadAllText($ready) | ConvertFrom-Json }
    } until ($r.pid -eq $server.Id -and $r.directory -eq $p.directory -and $r.instance)

    Write-Host "管理页面  http://127.0.0.1:$($r.gm)/"
    Write-Host '正在启动游戏。退出游戏后自动停服，也可按 Ctrl+C 停服。'
    $launch = "99?127.0.0.2?$($r.directory)?10001?00000000000000000000000000000000?1?1?0?18?0?0?0?0?0?0?0"
    $game = Start-Process -FilePath "$client\DNF.exe" -WorkingDirectory $client -ArgumentList $launch -PassThru
    while (!$game.HasExited -and !$server.HasExited) { Start-Sleep -Milliseconds 500 }
    if ($server.HasExited -and $server.ExitCode -ne 0) { throw '服务端异常退出，请查看上方日志。' }
    if ($game.HasExited -and $game.ExitCode -ne 0) { throw "游戏已退出，退出码 $($game.ExitCode)。" }
} finally {
    if ($server -and !$server.HasExited -and [IO.File]::Exists($ready)) {
        $current = [IO.File]::ReadAllText($ready) | ConvertFrom-Json
        if ($current.pid -eq $server.Id -and $current.instance -eq $r.instance) {
            Write-Host '正在停止服务端…'
            & $serverExe stop 'data\server.json'
            if (!$server.WaitForExit(25000)) { throw '尚未确认停服，请查看 data\run 中的日志。' }
        }
    }
    $lock.ReleaseMutex()
    $lock.Dispose()
}
