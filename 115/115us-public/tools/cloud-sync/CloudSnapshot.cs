using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

internal sealed class CloudSnapshot : Form
{
    private const string PullScript = @"
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$hostName = $env:DFO_SYNC_HOST
$userName = $env:DFO_SYNC_USER
$plain = $env:DFO_SYNC_PASSWORD
$rootHint = $env:DFO_SYNC_REMOTE_ROOT
$localRoot = $env:DFO_SYNC_LOCAL_ROOT
$mode = $env:DFO_SYNC_MODE
$includePvf = $env:DFO_SYNC_PVF -eq '1'
$incremental = $env:DFO_SYNC_INCREMENTAL -eq '1'
$helper = $env:DFO_SYNC_HELPER
try {
if (-not $hostName -or -not $userName -or -not $plain -or -not $localRoot) { throw 'Missing connection settings.' }
$winrm = Get-Service -Name WinRM -ErrorAction Stop
if ($winrm.Status -ne 'Running') { throw '本机 WinRM 未启动。请点击“配置本机连接”，完成管理员授权后重试。' }
$secure = ConvertTo-SecureString $plain -AsPlainText -Force
$credential = New-Object System.Management.Automation.PSCredential($userName, $secure)
Remove-Item Env:DFO_SYNC_PASSWORD -ErrorAction SilentlyContinue
$plain = $null
$session = New-PSSession -ComputerName $hostName -Credential $credential -Authentication Negotiate -ErrorAction Stop
try {
    Write-Output 'STAGE|正在读取云服状态'
    $info = Invoke-Command -Session $session -ScriptBlock {
        param($hint)
        $root = $hint
        if (-not $root) {
            $names = @('wireprobe-pvf.exe', 'gmtool.exe', 'dfolauncher.exe', 'ServerLauncher.exe')
            foreach ($name in $names) {
                $proc = Get-CimInstance Win32_Process -Filter (""Name='"" + $name + ""'"") -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($proc -and $proc.ExecutablePath) {
                    $folder = Split-Path -Parent $proc.ExecutablePath
                    $root = if ($name -eq 'ServerLauncher.exe') { $folder } else { Split-Path -Parent $folder }
                    break
                }
            }
        }
        if (-not $root -or -not (Test-Path -LiteralPath $root -PathType Container)) { throw 'Cannot find deployment root. Enter its full path in the window.' }
        $root = (Resolve-Path -LiteralPath $root).ProviderPath
        if (-not (Test-Path -LiteralPath (Join-Path $root 'bin/wireprobe-pvf.exe'))) { throw 'Deployment root does not contain bin/wireprobe-pvf.exe.' }
        $config = Join-Path $root 'runtime/storage/local.json'
        $database = Join-Path $root 'runtime/storage/dfolan.sqlite3'
        if (Test-Path -LiteralPath $config) {
            $settings = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json
            if ($settings.sqlite_path) { $database = [string]$settings.sqlite_path }
        }
        $writers = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -in @('wireprobe-pvf.exe','gmtool.exe','gmbridge.exe','dfolauncher.exe','ServerLauncher.exe') } | ForEach-Object { $_.Name + ':' + $_.ProcessId })
        $sessions = Join-Path $root 'runtime/sessions'
        $sessionCount = if (Test-Path -LiteralPath $sessions) { @(Get-ChildItem -LiteralPath $sessions -Directory -ErrorAction SilentlyContinue).Count } else { 0 }
        $dbFile = Get-Item -LiteralPath $database -ErrorAction SilentlyContinue
        [pscustomobject]@{ Root=$root; Database=$database; DatabaseBytes=if($dbFile){$dbFile.Length}else{0}; Sessions=$sessionCount; Writers=$writers }
    } -ArgumentList $rootHint
    Write-Output ('ROOT|' + $info.Root)
    Write-Output ('DB|' + $info.Database + ' | ' + $info.DatabaseBytes + ' bytes')
    Write-Output ('SESSIONS|' + $info.Sessions)
    Write-Output ('WRITERS|' + ($info.Writers -join ', '))
    if ($mode -eq 'status') { return }
    if (-not (Test-Path -LiteralPath $helper)) { throw '找不到在线备份程序 cloudbackup-v2.exe，请重新放置完整工具。' }
    $base = Join-Path $localRoot '云服原始资料/同步批次'
    New-Item -ItemType Directory -Path $base -Force | Out-Null
    $batch = Join-Path $base ((Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.partial')
    New-Item -ItemType Directory -Path $batch | Out-Null
    Write-Output ('BATCH|' + $batch)
    $remoteTemp = $null
    $remoteHash = $null
    $root = $info.Root
    $entries = New-Object System.Collections.ArrayList
    $entryKeys = @{}
    function Format-Bytes([long]$bytes) {
        if ($bytes -ge 1GB) { return ('{0:N2} GB' -f ($bytes / 1GB)) }
        if ($bytes -ge 1MB) { return ('{0:N1} MB' -f ($bytes / 1MB)) }
        return ('{0:N1} KB' -f ($bytes / 1KB))
    }
    function Add-Entry([string]$relative, [long]$bytes, [string]$hash, [string]$from) {
        $key = $relative.Replace('\','/').TrimStart('/').ToLowerInvariant()
        if ($entryKeys.ContainsKey($key)) { return }
        $entryKeys[$key] = $true
        $entry = [pscustomobject]@{ Path=$relative.Replace('/','\'); Bytes=$bytes; SHA256=$hash }
        if ($from) { $entry | Add-Member -NotePropertyName ReusedFrom -NotePropertyValue $from }
        [void]$entries.Add($entry)
    }
    try {
    Write-Output 'STAGE|正在上传云端快照工具'
    $remoteTemp = Invoke-Command -Session $session -ScriptBlock { Join-Path $env:TEMP ('DFO-cloudsnapshot-' + [guid]::NewGuid().ToString('N')) }
    Invoke-Command -Session $session -ScriptBlock { param($path) New-Item -ItemType Directory -Path $path -Force | Out-Null } -ArgumentList $remoteTemp
    Copy-Item -LiteralPath $helper -Destination (Join-Path $remoteTemp 'cloudbackup-v2.exe') -ToSession $session -ErrorAction Stop
    if ($mode -eq 'full') {
        Write-Output 'STAGE|正在云服生成数据库快照'
        if ($info.DatabaseBytes -le 0) { throw '云服 SQLite 存档不存在。请检查云服 local.json 中的 sqlite_path。' }
        $result = Invoke-Command -Session $session -ScriptBlock {
            param($temp, $database)
            $output = & (Join-Path $temp 'cloudbackup-v2.exe') $database (Join-Path $temp 'backup') 2>&1
            if ($LASTEXITCODE -ne 0) { throw ('云端在线备份失败：' + ($output -join ' ')) }
            $output | Where-Object { $_ -is [string] -and $_.StartsWith('{') } | Select-Object -Last 1
        } -ArgumentList $remoteTemp,$info.Database
        if (-not $result) { throw '云端在线备份未返回结果。' }
        $snapshot = $result | ConvertFrom-Json
        $remoteHash = [string]$snapshot.hash
        $target = Join-Path $batch 'runtime/storage/dfolan.sqlite3'
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Write-Output 'STAGE|正在下载数据库快照'
        Copy-Item -LiteralPath ([string]$snapshot.path) -Destination $target -FromSession $session -ErrorAction Stop
        Write-Output 'STAGE|正在校验数据库快照'
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $remoteHash) { throw '在线备份传输校验失败；云端临时备份已保留。' }
        Write-Output 'COPIED|runtime/storage/dfolan.sqlite3 (在线一致性快照)'
        Add-Entry 'runtime/storage/dfolan.sqlite3' (Get-Item -LiteralPath $target).Length $remoteHash
    }
    Write-Output 'STAGE|正在建立本地已有资料索引'
    $localIndex = @{}
    $knownText = ''
    if ($incremental) {
        foreach ($dir in @(Get-ChildItem -LiteralPath $base -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*.partial' } | Sort-Object Name)) {
            $listFile = Join-Path $dir.FullName 'manifest.json'
            if (-not (Test-Path -LiteralPath $listFile -PathType Leaf)) { continue }
            $doc = $null
            try { $doc = Get-Content -LiteralPath $listFile -Raw | ConvertFrom-Json } catch { continue }
            if (-not $doc -or -not $doc.Files) { continue }
            foreach ($storedEntry in @($doc.Files)) {
                if (-not $storedEntry -or -not $storedEntry.Path) { continue }
                $stored = Join-Path $dir.FullName ([string]$storedEntry.Path)
                if (-not (Test-Path -LiteralPath $stored -PathType Leaf)) { continue }
                $localIndex[([string]$storedEntry.Path).Replace('\','/').TrimStart('/').ToLowerInvariant()] = [pscustomobject]@{ Bytes=[long]$storedEntry.Bytes; SHA256=([string]$storedEntry.SHA256).ToUpperInvariant(); Source=$stored; Batch=$dir.Name }
            }
        }
        $knownLines = foreach ($knownKey in $localIndex.Keys) { $knownKey + '|' + $localIndex[$knownKey].Bytes }
        $knownText = $knownLines -join [string][char]10
        Write-Output ('本地已有 ' + $localIndex.Count + ' 个文件可作为复用来源。')
    }
    Write-Output 'STAGE|正在统计云端文件并与本地比对'
    $plan = @(Invoke-Command -Session $session -ScriptBlock {
        param($deploymentRoot, $syncMode, $withPvf, $knownText)
        $known = @{}
        foreach ($line in $knownText.Split([char]10)) {
            if (-not $line) { continue }
            $cut = $line.LastIndexOf('|')
            if ($cut -le 0) { continue }
            $known[$line.Substring(0, $cut)] = [long]$line.Substring($cut + 1)
        }
        $items = New-Object System.Collections.ArrayList
        function Add-PlanItem([string]$absolute, [string]$relative, [bool]$snapshot) {
            $relative = $relative.Replace('\','/').TrimStart('/')
            $found = Get-Item -LiteralPath $absolute
            $length = [long]$found.Length
            $hash = ''
            if ($known.ContainsKey($relative.ToLowerInvariant()) -and $known[$relative.ToLowerInvariant()] -eq $length) { $hash = (Get-FileHash -LiteralPath $absolute -Algorithm SHA256).Hash }
            [void]$items.Add([pscustomobject]@{ Relative=$relative; Length=$length; SHA256=$hash; Snapshot=$snapshot })
        }
        $groups = New-Object System.Collections.ArrayList
        [void]$groups.Add([pscustomobject]@{ Relative='runtime/sessions'; Snapshot=$true; Tree=$true })
        foreach ($role in @(Get-ChildItem -LiteralPath (Join-Path $deploymentRoot 'runtime') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'roles_*' })) {
            [void]$groups.Add([pscustomobject]@{ Relative=('runtime/' + $role.Name); Snapshot=$true; Tree=$true })
        }
        foreach ($name in @('wireprobe-console.log','gmtool.log','gmbridge.log')) { [void]$groups.Add([pscustomobject]@{ Relative=('runtime/' + $name); Snapshot=$true; Tree=$false }) }
        [void]$groups.Add([pscustomobject]@{ Relative='runtime/storage/local.json'; Snapshot=$false; Tree=$false })
        if ($syncMode -eq 'full') {
            [void]$groups.Add([pscustomobject]@{ Relative='bin/wireprobe-pvf.exe'; Snapshot=$false; Tree=$false })
            [void]$groups.Add([pscustomobject]@{ Relative='bin/gmtool.exe'; Snapshot=$false; Tree=$false })
            [void]$groups.Add([pscustomobject]@{ Relative='configs'; Snapshot=$false; Tree=$true })
            [void]$groups.Add([pscustomobject]@{ Relative='data/sk.dat'; Snapshot=$false; Tree=$false })
            [void]$groups.Add([pscustomobject]@{ Relative='server/work/client-build/Script.inner.manifest.json'; Snapshot=$false; Tree=$false })
            if ($withPvf) {
                [void]$groups.Add([pscustomobject]@{ Relative='data/Script.pvf'; Snapshot=$false; Tree=$false })
                [void]$groups.Add([pscustomobject]@{ Relative='server/work/client-build/Script.inner.pvf'; Snapshot=$false; Tree=$false })
            }
        }
        foreach ($group in $groups) {
            $absolute = Join-Path $deploymentRoot $group.Relative
            if ($group.Tree -and (Test-Path -LiteralPath $absolute -PathType Container)) {
                foreach ($file in @(Get-ChildItem -LiteralPath $absolute -Recurse -File -ErrorAction Stop)) {
                    Add-PlanItem $file.FullName ($group.Relative + '/' + $file.FullName.Substring($absolute.Length).TrimStart('\','/')) $group.Snapshot
                }
            } elseif (Test-Path -LiteralPath $absolute -PathType Leaf) {
                Add-PlanItem $absolute $group.Relative $group.Snapshot
            }
        }
        $items
    } -ArgumentList $root,$mode,$includePvf,$knownText)
    $pull = New-Object System.Collections.ArrayList
    $reuse = New-Object System.Collections.ArrayList
    [long]$pullBytes = 0
    [long]$skipBytes = 0
    foreach ($item in $plan) {
        if (-not $item) { continue }
        $relative = ([string]$item.Relative).Replace('\','/').TrimStart('/')
        $stored = $localIndex[$relative.ToLowerInvariant()]
        if ($incremental -and $item.SHA256 -and $stored -and $stored.Bytes -eq [long]$item.Length -and $stored.SHA256 -eq ([string]$item.SHA256).ToUpperInvariant()) {
            [void]$reuse.Add([pscustomobject]@{ Relative=$relative; Length=[long]$item.Length; SHA256=$stored.SHA256; Source=$stored.Source; Batch=$stored.Batch })
            $skipBytes += [long]$item.Length
        } else {
            [void]$pull.Add($item)
            $pullBytes += [long]$item.Length
        }
    }
    $snapshotBytes = if ($mode -eq 'full') { (Get-Item -LiteralPath (Join-Path $batch 'runtime/storage/dfolan.sqlite3')).Length } else { 0 }
    $transferTotal = [long]$pullBytes + [long]$snapshotBytes
    Write-Output ('TOTAL|' + $transferTotal)
    Write-Output ('本次需传输 ' + $pull.Count + ' 个文件共 ' + (Format-Bytes $transferTotal) + '；本地已有未变化的历史文件 ' + $reuse.Count + ' 个共 ' + (Format-Bytes $skipBytes) + ' 不再重复拉取。')
    function CopyRemoteFile([string]$remote, [string]$relative, [string]$label) {
        $exists = Invoke-Command -Session $session -ScriptBlock { param($path) Test-Path -LiteralPath $path -PathType Leaf } -ArgumentList $remote
        if (-not $exists) { return }
        $target = Join-Path $batch $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Write-Output ('STAGE|正在传输 ' + $label)
        Copy-Item -LiteralPath $remote -Destination $target -FromSession $session -ErrorAction Stop
        Add-Entry $relative (Get-Item -LiteralPath $target).Length ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash)
        Write-Output ('COPIED|' + $relative)
    }
    function CopyRemoteSnapshotFile([string]$remote, [string]$relative, [string]$label) {
        $exists = Invoke-Command -Session $session -ScriptBlock { param($path) Test-Path -LiteralPath $path -PathType Leaf } -ArgumentList $remote
        if (-not $exists) { return }
        $temporary = Join-Path $remoteTemp ([guid]::NewGuid().ToString('N') + '.snapshot')
        Write-Output ('STAGE|正在云服截取 ' + $label)
        $result = Invoke-Command -Session $session -ScriptBlock {
            param($helperPath, $source, $destination)
            $output = & $helperPath snapshot-file $source $destination 2>&1
            if ($LASTEXITCODE -ne 0) { throw ('截取日志失败：' + ($output -join ' ')) }
            $output | Where-Object { $_ -is [string] -and $_.StartsWith('{') } | Select-Object -Last 1
        } -ArgumentList (Join-Path $remoteTemp 'cloudbackup-v2.exe'),$remote,$temporary
        if (-not $result) { throw ('日志快照未返回结果：' + $relative) }
        $snapshot = $result | ConvertFrom-Json
        $target = Join-Path $batch $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Write-Output ('STAGE|正在传输 ' + $label)
        Copy-Item -LiteralPath $temporary -Destination $target -FromSession $session -ErrorAction Stop
        Write-Output ('STAGE|正在校验 ' + $relative)
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne [string]$snapshot.hash) { throw ('日志传输校验失败：' + $relative) }
        Invoke-Command -Session $session -ScriptBlock { param($path) Remove-Item -LiteralPath $path -Force -ErrorAction Stop } -ArgumentList $temporary
        Add-Entry $relative (Get-Item -LiteralPath $target).Length ([string]$snapshot.hash)
        Write-Output ('COPIED|' + $relative)
    }
    [int]$copied = 0
    foreach ($item in $pull) {
        $copied++
        $relative = [string]$item.Relative
        $label = $relative + ' (' + $copied + '/' + $pull.Count + ')'
        if ($item.Snapshot) { CopyRemoteSnapshotFile (Join-Path $root $relative) $relative $label }
        else { CopyRemoteFile (Join-Path $root $relative) $relative $label }
    }
    if ($reuse.Count -gt 0) {
        [int]$linked = 0
        foreach ($item in $reuse) {
            $linked++
            $relative = [string]$item.Relative
            $target = Join-Path $batch $relative.Replace('/','\')
            if (-not (Test-Path -LiteralPath (Split-Path -Parent $target) -PathType Container)) { New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null }
            try { New-Item -ItemType HardLink -Path $target -Target $item.Source -ErrorAction Stop | Out-Null }
            catch { Copy-Item -LiteralPath $item.Source -Destination $target -Force }
            Add-Entry $relative $item.Length $item.SHA256 ('批次 ' + $item.Batch)
            if ($linked % 20 -eq 0 -or $linked -eq $reuse.Count) { Write-Output ('STAGE|正在复用本地已有文件 ' + $linked + '/' + $reuse.Count) }
        }
    }
    Write-Output 'STAGE|正在核对批次文件清单'
    foreach ($file in @(Get-ChildItem -LiteralPath $batch -Recurse -File | Where-Object { $_.Name -ne 'manifest.json' })) {
        $relative = $file.FullName.Substring($batch.Length).TrimStart('\')
        if (-not $entryKeys.ContainsKey($relative.Replace('\','/').TrimStart('/').ToLowerInvariant())) { Add-Entry $relative $file.Length ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) }
    }
    [pscustomobject]@{ Source=$hostName; RemoteRoot=$root; Mode=$mode; CopiedAt=(Get-Date).ToString('o'); ReusedFiles=$reuse.Count; Files=@($entries | Sort-Object Path) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $batch 'manifest.json') -Encoding UTF8
    $completed = $batch.Substring(0, $batch.Length - '.partial'.Length)
    Move-Item -LiteralPath $batch -Destination $completed -ErrorAction Stop
    Write-Output ('COMPLETE|' + $completed)
    if ($reuse.Count -gt 0) { Write-Output ('本批次直接复用历史文件 ' + $reuse.Count + ' 个（' + (Format-Bytes $skipBytes) + '），未再从云端传输。') }
    if ($remoteTemp) {
        Write-Output 'STAGE|正在清理云端临时备份'
        Invoke-Command -Session $session -ScriptBlock {
            param($path)
            if ([IO.Path]::GetFileName($path) -notmatch '^DFO-cloudsnapshot-[0-9a-f]{32}$') { throw '临时目录名称不符合预期，拒绝清理。' }
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
        } -ArgumentList $remoteTemp
        Write-Output '云端本次临时备份已清理。'
    }
    Write-Output 'STAGE|完成'
    } catch {
        if ($remoteTemp) { Write-Output ('云端临时目录保留供核查：' + $remoteTemp) }
        throw
    }
} finally { if ($session) { Remove-PSSession $session } }
} catch {
    $message = $_.Exception.Message
    if ($message -match '0x8009030e|TrustedHosts|1312') {
        $message = 'WinRM 身份验证失败。请先点击“配置本机连接”；若仍失败，请核对密码，或将用户名改为 云服计算机名\Administrator。'
    }
    [Console]::Out.WriteLine('ERROR|' + $message)
    exit 1
}
";

    // 换档覆盖：把某个已完成批次的 runtime\storage\dfolan.sqlite3 接到本地运行档。
    // 纯本地操作，不连云服、不写云端；覆盖前自动把本地现有存档整体备份。
    private const string SwitchScript = @"
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$localRoot = $env:DFO_SYNC_LOCAL_ROOT
$sourceBatch = $env:DFO_SYNC_SWITCH_BATCH
try {
    if (-not $localRoot -or -not $sourceBatch) { throw '缺少本地目录或批次路径。' }
    $source = Join-Path $sourceBatch 'runtime\storage\dfolan.sqlite3'
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw ('批次内没有存档：' + $source + '。该批次可能只拉了日志，请先完整拉取一次存档和日志。') }
    $config = Join-Path $localRoot 'runtime\storage\local.json'
    $target = Join-Path $localRoot 'runtime\storage\dfolan.sqlite3'
    if (Test-Path -LiteralPath $config -PathType Leaf) {
        $settings = $null
        try { $settings = Get-Content -LiteralPath $config -Raw | ConvertFrom-Json } catch { throw ('无法解析 ' + $config + '：' + $_.Exception.Message) }
        if ($settings.sqlite_path) {
            $target = [string]$settings.sqlite_path
            if (-not [IO.Path]::IsPathRooted($target)) { $target = Join-Path $localRoot $target }
            $target = [IO.Path]::GetFullPath($target)
        }
    }
    Write-Output ('目标存档|' + $target)
    $writers = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -in @('wireprobe-pvf.exe','gmtool.exe','gmbridge.exe','dfolauncher.exe','ServerLauncher.exe','DFO.exe') } | ForEach-Object { $_.Name + ' (PID ' + $_.ProcessId + ')' })
    if ($writers.Count -gt 0) { throw ('本地还在运行：' + ($writers -join ', ') + '。换档会覆盖正在写入的存档，请先停止本地服务端和管理工具。') }

    Write-Output 'STAGE|正在校验批次存档'
    $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    $head = New-Object byte[] 16
    $stream = [IO.File]::OpenRead($source)
    try { [void]$stream.Read($head, 0, 16) } finally { $stream.Close() }
    if ([Text.Encoding]::ASCII.GetString($head, 0, 15) -ne 'SQLite format 3') { throw '批次存档不是有效的 SQLite 文件，拒绝换档。' }
    $page = ([int]$head[8] -shl 8) + [int]$head[9]
    if ($page -lt 512 -or $page -gt 65536) { throw ('批次存档页大小异常（' + $page + '），拒绝换档。') }
    $manifestPath = Join-Path $sourceBatch 'manifest.json'
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        $doc = $null
        try { $doc = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json } catch { $doc = $null }
        $entry = @($doc.Files | Where-Object { $_.Path -and ([string]$_.Path).Replace('\','/').ToLowerInvariant() -eq 'runtime/storage/dfolan.sqlite3' }) | Select-Object -First 1
        if ($entry -and $entry.SHA256) {
            $want = ([string]$entry.SHA256).Trim().ToUpperInvariant()
            if ($want -ne $hash) { throw ('批次存档与批次清单 SHA256 不一致（清单 ' + $want + '，实际 ' + $hash + '）：批次可能已被改动或损坏，拒绝换档。') }
            Write-Output ('批次清单校验一致：' + $hash.Substring(0,16) + '…')
        }
    }

    Write-Output 'STAGE|正在比对表结构'
    function Get-DbSignature([string]$path) {
        # 未合并的 -wal 里也带着表结构与迁移台账，只读主文件会漏判，所以主文件和 -wal 一起扫。
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
        $tables = New-Object System.Collections.Generic.HashSet[string]
        $migrations = New-Object System.Collections.Generic.HashSet[string]
        foreach ($part in @($path, ($path + '-wal'))) {
            if ($part -ne $path -and -not (Test-Path -LiteralPath $part -PathType Leaf)) { continue }
            $stream = [IO.File]::OpenRead($part)
            try {
                $buffer = New-Object byte[] 4194304
                $carry = ''
                while (($read = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $text = $carry + [Text.Encoding]::ASCII.GetString($buffer, 0, $read)
                    foreach ($m in [Text.RegularExpressions.Regex]::Matches($text, 'CREATE TABLE(?: IF NOT EXISTS)?\s+\x22?([A-Za-z0-9_]+)')) { [void]$tables.Add($m.Groups[1].Value.ToLowerInvariant()) }
                    foreach ($m in [Text.RegularExpressions.Regex]::Matches($text, '\b(0\d{3}_[A-Za-z0-9_]{2,64}\.sql)')) { [void]$migrations.Add($m.Groups[1].Value) }
                    $carry = if ($text.Length -gt 4096) { $text.Substring($text.Length - 4096) } else { $text }
                }
            } finally { $stream.Close() }
        }
        [pscustomobject]@{ Tables = @($tables | Sort-Object); Migrations = @($migrations | Sort-Object) }
    }
    $new = Get-DbSignature $source
    $old = Get-DbSignature $target
    if ($new -and $old) {
        # 判据只看「新档的表本地认不认得」：本地未合并 -wal 里按字节扫会截出残名（只会多判、不会漏判新档的表），
        # 因此新档表在本地出现的比例才是可靠门禁；残名带来的差异只作提示，不拦。
        $shared = @($new.Tables | Where-Object { $old.Tables -contains $_ })
        if ($new.Tables.Count -eq 0 -or $old.Tables.Count -eq 0 -or $shared.Count -eq 0) {
            Write-Output ('本地存档未读出可对比的表结构（本地 ' + $old.Tables.Count + ' 张 / 新档 ' + $new.Tables.Count + ' 张），按空库或新建库直接接档。')
        } else {
            $ratio = $shared.Count / $new.Tables.Count
            $missing = @($new.Tables | Where-Object { $old.Tables -notcontains $_ })
            $extra = @($old.Tables | Where-Object { $new.Tables -notcontains $_ })
            if ($ratio -lt 0.9) {
                $detail = @('新档 ' + $new.Tables.Count + ' 张表中本地只认得 ' + $shared.Count + ' 张')
                if ($missing.Count) { $detail += ('本地版本没有的表：' + ($missing -join ',')) }
                throw ('新档表结构比本地服务端版本新，接上后本地版本可能读不兼容：' + ($detail -join '；') + '。请先部署与云服同版本的服务端，或由业主确认后手工接档。')
            }
            Write-Output ('表结构核对通过：新档 ' + $new.Tables.Count + ' 张表中本地认得 ' + $shared.Count + ' 张（' + ('{0:P0}' -f $ratio) + '）。')
            if ($extra.Count) { Write-Output ('提示：本地另有 ' + $extra.Count + ' 张新档没有的表（可能含扫描残名），换档后以新档为准。') }
        }
    }

    $backupRoot = Join-Path $localRoot ('runtime\storage\换档备份\' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
    Write-Output 'STAGE|正在备份本地现有存档'
    New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
    $name = [IO.Path]::GetFileName($target)
    $saved = 0
    foreach ($suffix in @('', '-wal', '-shm', '.admin-guard', '.online-gm.json')) {
        $item = $target + $suffix
        if (Test-Path -LiteralPath $item -PathType Leaf) {
            Copy-Item -LiteralPath $item -Destination (Join-Path $backupRoot ($name + $suffix)) -ErrorAction Stop
            $saved++
        }
    }
    if (Test-Path -LiteralPath $config -PathType Leaf) { Copy-Item -LiteralPath $config -Destination (Join-Path $backupRoot 'local.json') -Force }
    Write-Output ('本地存档已备份 ' + $saved + ' 个文件 → ' + $backupRoot)

    Write-Output 'STAGE|正在写入新存档'
    $temp = $target + '.switch-tmp'
    [IO.File]::Copy($source, $temp, $true)
    if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $hash) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue; throw '写入过程校验失败，已放弃；本地原存档未改动。' }
    if (Test-Path -LiteralPath $target -PathType Leaf) {
        $previous = $target + '.switch-previous'
        if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Force }
        [IO.File]::Move($target, $previous)
        try { [IO.File]::Move($temp, $target) }
        catch { [IO.File]::Move($previous, $target); throw ('新存档替换失败，已恢复本地原存档：' + $_.Exception.Message) }
        Remove-Item -LiteralPath $previous -Force -ErrorAction SilentlyContinue
    } else {
        [IO.File]::Move($temp, $target)
    }
    foreach ($suffix in @('-wal', '-shm', '.admin-guard', '.online-gm.json')) {
        $item = $target + $suffix
        if (Test-Path -LiteralPath $item -PathType Leaf) { Remove-Item -LiteralPath $item -Force; Write-Output ('已清理旧残留：' + ($name + $suffix)) }
    }
    Write-Output ('COPIED|runtime\storage\' + $name)
    Write-Output ('换档完成：' + $target + '（' + (Get-Item -LiteralPath $target).Length + ' 字节，SHA256 ' + $hash.Substring(0,16) + '…）')
    Write-Output '本操作只改本地运行存档；云端与批次文件均未改动。启动本地服务端即可读取云端账号与角色。'
    Write-Output 'STAGE|完成'
} catch {
    [Console]::Out.WriteLine('ERROR|' + $_.Exception.Message)
    exit 1
}
";

    private readonly TextBox hostBox = new TextBox();
    private readonly TextBox userBox = new TextBox();
    private readonly TextBox passwordBox = new TextBox();
    private readonly TextBox remoteBox = new TextBox();
    private readonly TextBox statusBox = new TextBox();
    private readonly Button statusButton = new Button();
    private readonly Button pullButton = new Button();
    private readonly Button logsButton = new Button();
    private readonly Button setupButton = new Button();
    private readonly Button switchButton = new Button();
    private readonly ComboBox batchBox = new ComboBox();
    private readonly string batchRoot;
    private readonly CheckBox pvfCheck = new CheckBox();
    private readonly CheckBox incrementalCheck = new CheckBox();
    private readonly CheckBox rememberCheck = new CheckBox();
    private readonly Label stageLabel = new Label();
    private readonly Label progressLabel = new Label();
    private readonly ProgressBar progressBar = new ProgressBar();
    private readonly System.Windows.Forms.Timer progressTimer = new System.Windows.Forms.Timer();
    private readonly string secretPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "云服资料同步器凭据.dat");
    private Process active;
    private string batchPath;
    private long plannedBytes;
    private long startingBytes;
    private DateTime operationStarted;
    private DateTime transferStarted;
    private bool transferMeasured;
    private string currentStage = "就绪";

    public CloudSnapshot()
    {
        Text = "云服存档与日志同步";
        Size = new Size(760, 665);
        MinimumSize = new Size(650, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        AddField(layout, 0, "服务器", hostBox, "192.0.2.124");
        AddField(layout, 1, "用户名", userBox, "Administrator");
        AddField(layout, 2, "密码", passwordBox, "");
        passwordBox.UseSystemPasswordChar = true;
        rememberCheck.Text = "记住密码（仅此 Windows 用户）";
        rememberCheck.AutoSize = true;
        var passwordPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        passwordBox.Width = 320;
        passwordPanel.Controls.Add(passwordBox);
        passwordPanel.Controls.Add(rememberCheck);
        layout.Controls.Remove(passwordBox);
        layout.Controls.Add(passwordPanel, 1, 2);
        AddField(layout, 3, "远端目录（可留空）", remoteBox, "");

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        statusButton.Text = "查看状态";
        pullButton.Text = "拉取存档和日志";
        logsButton.Text = "仅拉日志";
        setupButton.Text = "配置本机连接";
        foreach (var button in new[] { statusButton, pullButton, logsButton, setupButton }) { button.Width = 130; button.Height = 34; buttons.Controls.Add(button); }
        pvfCheck.Text = "同时拉取 PVF（约 1.7 GB）；存档使用在线快照";
        pvfCheck.AutoSize = false;
        pvfCheck.Dock = DockStyle.Fill;
        pvfCheck.Checked = true;
        incrementalCheck.Text = "增量拉取：历史批次已存在且云端未变化的文件不再重复下载";
        incrementalCheck.AutoSize = false;
        incrementalCheck.Dock = DockStyle.Fill;
        incrementalCheck.Checked = true;
        var optionPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        optionPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        optionPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        optionPanel.Controls.Add(pvfCheck, 0, 0);
        optionPanel.Controls.Add(incrementalCheck, 0, 1);
        layout.Controls.Add(buttons, 1, 4);
        layout.Controls.Add(optionPanel, 1, 5);

        batchRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "云服原始资料", "同步批次");
        switchButton.Text = "换档覆盖到本地";
        switchButton.Width = 160;
        switchButton.Height = 30;
        batchBox.DropDownStyle = ComboBoxStyle.DropDownList;
        batchBox.Dock = DockStyle.Fill;
        batchBox.Font = new Font("Microsoft YaHei UI", 9F);
        var switchPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        switchPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        switchPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        switchPanel.Controls.Add(batchBox, 0, 0);
        switchPanel.Controls.Add(switchButton, 1, 0);
        layout.Controls.Add(switchPanel, 1, 6);
        var switchLabel = new Label { Text = "换档覆盖批次", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(switchLabel, 0, 6);

        var progressPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 2, 0, 4) };
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        stageLabel.Text = "就绪";
        stageLabel.Dock = DockStyle.Fill;
        stageLabel.AutoEllipsis = true;
        progressBar.Dock = DockStyle.Fill;
        progressBar.Maximum = 1000;
        progressLabel.Text = "";
        progressLabel.Dock = DockStyle.Fill;
        progressLabel.AutoEllipsis = true;
        progressPanel.Controls.Add(stageLabel, 0, 0);
        progressPanel.Controls.Add(progressBar, 0, 1);
        progressPanel.Controls.Add(progressLabel, 0, 2);
        layout.Controls.Add(progressPanel, 0, 7);
        layout.SetColumnSpan(progressPanel, 2);
        statusBox.Multiline = true;
        statusBox.ReadOnly = true;
        statusBox.ScrollBars = ScrollBars.Vertical;
        statusBox.Dock = DockStyle.Fill;
        statusBox.Font = new Font("Consolas", 9F);
        layout.Controls.Add(statusBox, 0, 8);
        layout.SetColumnSpan(statusBox, 2);
        progressTimer.Interval = 1000;
        progressTimer.Tick += (s, e) => UpdateProgress();
        statusButton.Click += (s, e) => Run("status");
        pullButton.Click += (s, e) => Run("full");
        logsButton.Click += (s, e) => Run("logs");
        setupButton.Click += (s, e) => ConfigureLocalWinRm();
        switchButton.Click += (s, e) => RunSwitch();
        FormClosing += (s, e) =>
        {
            if (active != null && !active.HasExited) { e.Cancel = true; MessageBox.Show("请等待当前拉取结束。", Text); return; }
            try { SavePassword(); }
            catch (Exception error) { e.Cancel = true; MessageBox.Show("保存密码失败：" + error.Message, Text); }
        };
        RefreshLocal();
        LoadPassword();
        rememberCheck.CheckedChanged += (s, e) =>
        {
            if (!rememberCheck.Checked)
                try { SavePassword(); }
                catch (Exception error) { MessageBox.Show("删除已保存密码失败：" + error.Message, Text); }
        };
    }

    private static void AddField(TableLayoutPanel layout, int row, string label, TextBox box, string value)
    {
        layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
        box.Text = value;
        box.Dock = DockStyle.Fill;
        layout.Controls.Add(box, 1, row);
    }

    private void RefreshLocal()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string db = Path.Combine(root, @"runtime\storage\dfolan.sqlite3");
        statusBox.AppendText("本地目录: " + root + Environment.NewLine);
        statusBox.AppendText("本地存档: " + (File.Exists(db) ? new FileInfo(db).Length + " 字节" : "尚未导入") + Environment.NewLine);
        string previous = batchBox.SelectedItem as string;
        batchBox.Items.Clear();
        if (Directory.Exists(batchRoot))
            foreach (string path in Directory.GetDirectories(batchRoot))
            {
                string snapshotDb = Path.Combine(path, @"runtime\storage\dfolan.sqlite3");
                string sessions = Path.Combine(path, @"runtime\sessions");
                int logs = Directory.Exists(sessions) ? Directory.GetFiles(sessions, "*.jsonl", SearchOption.AllDirectories).Length : 0;
                bool hasArchive = File.Exists(snapshotDb);
                string name = Path.GetFileName(path);
                statusBox.AppendText("已有快照: " + name + " | 存档 " + (hasArchive ? new FileInfo(snapshotDb).Length.ToString() + " 字节" : "无") + " | 会话日志 " + logs + Environment.NewLine);
                if (hasArchive && !name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                    batchBox.Items.Add(name + "  |  存档 " + SizeText(new FileInfo(snapshotDb).Length) + "  |  日志 " + logs + " 份");
            }
        if (batchBox.Items.Count > 0)
        {
            int restore = previous == null ? -1 : batchBox.Items.IndexOf(previous);
            batchBox.SelectedIndex = restore >= 0 ? restore : batchBox.Items.Count - 1;
            statusBox.AppendText("可换档批次: " + batchBox.Items.Count + " 个（下拉框已列出；换档只改本地运行存档，覆盖前自动备份）" + Environment.NewLine);
        }
        else statusBox.AppendText("可换档批次: 无（需要先拉取一次含存档的完整批次）" + Environment.NewLine);
        statusBox.AppendText(Environment.NewLine);
    }

    private void RunSwitch()
    {
        string selection = batchBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selection))
        { MessageBox.Show("下拉框里没有可选批次。请先点“拉取存档和日志”取得含存档的完整批次。", Text); return; }
        string from = selection.Split('|')[0].Trim();
        string batch = Path.Combine(batchRoot, from);
        string source = Path.Combine(batch, @"runtime\storage\dfolan.sqlite3");
        string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"runtime\storage\dfolan.sqlite3");
        long sourceBytes = 0, targetBytes = -1;
        try { sourceBytes = new FileInfo(source).Length; } catch (Exception error) { MessageBox.Show("批次存档读不出来：" + error.Message, Text); return; }
        try { if (File.Exists(target)) targetBytes = new FileInfo(target).Length; } catch { }
        string confirm = "将用云端批次存档替换本地运行存档：" + Environment.NewLine + Environment.NewLine +
            "　来源批次: " + from + "（" + SizeText(sourceBytes) + "）" + Environment.NewLine +
            "　目标本地: " + target + (targetBytes < 0 ? "（尚不存在）" : "（现有 " + SizeText(targetBytes) + "）") + Environment.NewLine +
            "　本地原存档: 覆盖前整体备份到 runtime\\storage\\换档备份\\<时间戳>\\（含 -wal/-shm/租约）" + Environment.NewLine +
            "　云端与批次文件: 不改动" + Environment.NewLine + Environment.NewLine +
            "前提：本地服务端与管理工具必须先停止（工具会检测并在运行时拒绝）。" + Environment.NewLine +
            "换档后本地与云端存档各自分叉，之后云端产生的数据不会自动回到本地。" + Environment.NewLine + Environment.NewLine +
            "确认执行换档覆盖？";
        if (MessageBox.Show(confirm, "换档覆盖确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        Busy(true);
        BeginProgress("正在换档覆盖");
        Append("开始: 换档覆盖（来源批次 " + from + "，纯本地操作，不连接云服）");
        System.Threading.Tasks.Task.Run(() => RunLocalProcess(SwitchScript, new Dictionary<string, string>
        {
            { "DFO_SYNC_LOCAL_ROOT", AppDomain.CurrentDomain.BaseDirectory },
            { "DFO_SYNC_SWITCH_BATCH", batch }
        }));
    }

    private void Append(string line)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(line)) return;
        if (InvokeRequired) { BeginInvoke(new Action<string>(Append), line); return; }
        if (line.StartsWith("ROOT|", StringComparison.Ordinal)) remoteBox.Text = line.Substring(5);
        if (line.StartsWith("BATCH|", StringComparison.Ordinal)) batchPath = line.Substring(6);
        if (line.StartsWith("COMPLETE|", StringComparison.Ordinal)) batchPath = line.Substring(9);
        if (line.StartsWith("STAGE|", StringComparison.Ordinal))
        {
            currentStage = line.Substring(6);
            UpdateProgress();
            statusBox.AppendText(currentStage + Environment.NewLine);
            return;
        }
        if (line.StartsWith("TOTAL|", StringComparison.Ordinal))
        {
            long.TryParse(line.Substring(6), out plannedBytes);
            startingBytes = ReadBatchBytes();
            transferStarted = DateTime.UtcNow;
            transferMeasured = plannedBytes > 0;
            UpdateProgress();
            return;
        }
        if (line.StartsWith("ERROR|", StringComparison.Ordinal)) currentStage = "失败：" + line.Substring(6);
        statusBox.AppendText(line + Environment.NewLine);
        statusBox.SelectionStart = statusBox.TextLength;
        statusBox.ScrollToCaret();
    }

    private void BeginProgress(string stage)
    {
        batchPath = null;
        plannedBytes = startingBytes = 0;
        transferMeasured = false;
        operationStarted = DateTime.UtcNow;
        currentStage = stage;
        progressBar.Style = ProgressBarStyle.Marquee;
        progressTimer.Start();
        UpdateProgress();
    }

    private long ReadBatchBytes()
    {
        if (string.IsNullOrEmpty(batchPath) || !Directory.Exists(batchPath)) return 0;
        long bytes = 0;
        try
        {
            foreach (string file in Directory.GetFiles(batchPath, "*", SearchOption.AllDirectories))
                try { bytes += new FileInfo(file).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return bytes;
    }

    private static string SizeText(long bytes)
    {
        if (bytes >= 1073741824) return (bytes / 1073741824.0).ToString("0.00") + " GB";
        if (bytes >= 1048576) return (bytes / 1048576.0).ToString("0.0") + " MB";
        return (bytes / 1024.0).ToString("0.0") + " KB";
    }

    private void UpdateProgress()
    {
        TimeSpan elapsed = DateTime.UtcNow - operationStarted;
        stageLabel.Text = currentStage;
        stageLabel.Text += "  |  已用 " + elapsed.ToString(@"hh\:mm\:ss");
        if (currentStage == "完成")
        {
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Value = 1000;
            progressLabel.Text = "本次操作完成";
            return;
        }
        if (!transferMeasured || currentStage.StartsWith("正在核对批次") || currentStage.StartsWith("正在建立本地") || currentStage.StartsWith("正在统计云端") || currentStage.StartsWith("正在复用") || currentStage.StartsWith("正在清理云端") || currentStage.StartsWith("失败"))
        {
            progressBar.Style = ProgressBarStyle.Marquee;
            progressLabel.Text = "当前阶段无法准确估时";
            return;
        }
        long copied = Math.Min(ReadBatchBytes(), plannedBytes);
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Value = (int)Math.Min(999, copied * 1000.0 / plannedBytes);
        double seconds = Math.Max(1, (DateTime.UtcNow - transferStarted).TotalSeconds);
        double speed = Math.Max(0, copied - startingBytes) / seconds;
        string eta = speed > 10240 && seconds >= 5 ? TimeSpan.FromSeconds(Math.Min(359999, (plannedBytes - copied) / speed)).ToString(@"hh\:mm\:ss") : "计算中";
        progressLabel.Text = SizeText(copied) + " / " + SizeText(plannedBytes) + "  |  " + SizeText((long)speed) + "/秒  |  预计剩余 " + eta;
    }

    private void Busy(bool value)
    {
        if (!value) progressTimer.Stop();
        statusButton.Enabled = pullButton.Enabled = logsButton.Enabled = setupButton.Enabled = !value;
        switchButton.Enabled = batchBox.Enabled = !value;
        hostBox.Enabled = userBox.Enabled = passwordBox.Enabled = remoteBox.Enabled = pvfCheck.Enabled = incrementalCheck.Enabled = !value;
        rememberCheck.Enabled = !value;
    }

    private void LoadPassword()
    {
        if (!File.Exists(secretPath)) return;
        try
        {
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(secretPath), null, DataProtectionScope.CurrentUser);
            passwordBox.Text = Encoding.UTF8.GetString(plain);
            Array.Clear(plain, 0, plain.Length);
            rememberCheck.Checked = true;
        }
        catch (Exception error) { Append("已保存的密码无法读取，请重新输入：" + error.Message); }
    }

    private void SavePassword()
    {
        if (!rememberCheck.Checked)
        {
            if (File.Exists(secretPath)) File.Delete(secretPath);
            return;
        }
        byte[] plain = Encoding.UTF8.GetBytes(passwordBox.Text);
        try { File.WriteAllBytes(secretPath, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)); }
        finally { Array.Clear(plain, 0, plain.Length); }
    }

    private void Run(string mode)
    {
        if (string.IsNullOrWhiteSpace(hostBox.Text) || string.IsNullOrWhiteSpace(userBox.Text) || passwordBox.Text.Length == 0)
        { MessageBox.Show("请输入服务器、用户名和密码。", Text); return; }
        try { SavePassword(); }
        catch (Exception error) { MessageBox.Show("保存密码失败：" + error.Message, Text); return; }
        Busy(true);
        BeginProgress("正在连接云服");
        string host = hostBox.Text.Trim(), user = userBox.Text.Trim(), password = passwordBox.Text;
        string remote = remoteBox.Text.Trim(), root = AppDomain.CurrentDomain.BaseDirectory;
        bool includePvf = pvfCheck.Checked;
        bool incremental = incrementalCheck.Checked;
        Append("开始: " + mode + (incremental ? "（增量：跳过已有未变化文件）" : "（全量：全部重新拉取）"));
        System.Threading.Tasks.Task.Run(() =>
        {
            var environment = new Dictionary<string, string>
            {
                { "DFO_SYNC_HOST", host },
                { "DFO_SYNC_USER", user },
                { "DFO_SYNC_PASSWORD", password },
                { "DFO_SYNC_REMOTE_ROOT", remote },
                { "DFO_SYNC_LOCAL_ROOT", root },
                { "DFO_SYNC_MODE", mode },
                { "DFO_SYNC_PVF", includePvf ? "1" : "0" },
                { "DFO_SYNC_INCREMENTAL", incremental ? "1" : "0" },
                { "DFO_SYNC_HELPER", Path.Combine(root, "cloudbackup-v2.exe") }
            };
            RunLocalProcess(PullScript, environment);
        });
    }

    // 在本地 powershell 里跑一段脚本常量；环境变量只经由本次进程传入，脚本落盘不含密码，用完删除。
    private void RunLocalProcess(string script, Dictionary<string, string> environment)
    {
        string scriptPath = null;
        try
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string scriptDirectory = Path.Combine(root, "云服原始资料", "同步临时脚本");
            Directory.CreateDirectory(scriptDirectory);
            scriptPath = Path.Combine(scriptDirectory, Guid.NewGuid().ToString("N") + ".ps1");
            File.WriteAllText(scriptPath, script, new UTF8Encoding(true));
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + scriptPath + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            foreach (KeyValuePair<string, string> item in environment) psi.EnvironmentVariables[item.Key] = item.Value ?? "";
            environment.Clear();
            using (var process = new Process { StartInfo = psi })
            {
                active = process;
                process.OutputDataReceived += (s, e) => Append(e.Data);
                process.ErrorDataReceived += (s, e) => { if (e.Data != null && !e.Data.StartsWith("#< CLIXML") && !e.Data.StartsWith("<Objs ") && !e.Data.StartsWith("<Obj ")) Append(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                Append("STAGE|" + (process.ExitCode == 0 ? "完成" : "失败"));
                Append("结束，退出码: " + process.ExitCode);
            }
        }
        catch (Exception error) { Append("STAGE|失败"); Append("失败: " + error.Message); }
        finally
        {
            if (scriptPath != null)
                try { File.Delete(scriptPath); }
                catch (IOException error) { Append("清理本地临时脚本失败: " + error.Message); }
            active = null;
            if (!IsDisposed) BeginInvoke(new Action(() => { Busy(false); RefreshLocal(); }));
        }
    }

    private void ConfigureLocalWinRm()
    {
        IPAddress address;
        if (!IPAddress.TryParse(hostBox.Text.Trim(), out address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        { MessageBox.Show("请先填写有效的服务器 IPv4 地址。", Text); return; }
        if (MessageBox.Show("将启动本机 WinRM 服务，并仅把 " + address + " 加入本机 TrustedHosts。需要管理员授权；不会更改云服。", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        Busy(true);
        BeginProgress("正在配置本机 WinRM");
        string script = "$ErrorActionPreference='Stop'; try { " +
            "if ((Get-Service WinRM).Status -ne 'Running') { Start-Service WinRM }; " +
            "$item = Get-Item 'WSMan:\\localhost\\Client\\TrustedHosts'; " +
            "if (($item.Value -split ',') -notcontains '" + address + "' -and $item.Value -ne '*') { " +
            "Set-Item 'WSMan:\\localhost\\Client\\TrustedHosts' -Value '" + address + "' -Concatenate -Force }; " +
            "exit 0 } catch { exit 1 }";
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (var process = Process.Start(psi))
                {
                    process.WaitForExit();
                    Append("STAGE|" + (process.ExitCode == 0 ? "完成" : "失败"));
                    Append(process.ExitCode == 0 ? "本机 WinRM 配置完成，请重新查看状态。" : "本机 WinRM 配置失败或已取消管理员授权，请查看使用说明。 ");
                }
            }
            catch (Exception error) { Append("本机连接配置未完成: " + error.Message); }
            finally { if (!IsDisposed) BeginInvoke(new Action(() => Busy(false))); }
        });
    }

    [STAThread]
    private static void Main() { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new CloudSnapshot()); }
}
