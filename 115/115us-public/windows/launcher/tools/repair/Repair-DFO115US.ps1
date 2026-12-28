<#
D:\115us 现场修复脚本（玩家/现场用，不改启动器源码）
  症状 A：启动器日志里「检查启动器自身更新…（当前 0.0.0）」→ 把源仓库的旧版
          重新下载并替换自己（自降级）；第二次替换报 rename … .exe.old: Access is denied。
  症状 B：点「开始游戏」后 30~40 秒报
          「网关进程在写出 ready.json 之前就退出了（退出即失败，请查 gateway.err）」
          + dfolauncher.exe exit status 1。

用法（先看后修，默认只读）：
  powershell -NoProfile -ExecutionPolicy Bypass -File .\修复-115US启动器.ps1 -Root "D:\115us\新建文件夹"
  加 -Fix      执行修复（结束残留进程、清死租约、补 version.json、清 .old/.new 残留）
  加 -SwapOld  额外把 <exe>.old 换回来（危险：那是被降级前的程序，且盘上的配置已被换成
               另一版；两个版本读同一份 server\work\dfo-lan 配置，换回来可能起不来。
               默认不换。）

安全边界：脚本只碰四样东西 —— 残留进程、<库>.admin-guard 死租约、包根里
<exe>.old / <exe>.new / <exe>.new.part 残留、包根 version.json（写前备份）。
存档（runtime\storage\**）、客户端目录、服务端程序与配置一律不动、不删。
#>
[CmdletBinding()]
param(
    [string]$Root,
    [string]$Version,
    [switch]$Fix,
    [switch]$SwapOld
)

$ErrorActionPreference = 'Continue'
$script:Findings = @()
$script:Fixes = @()

function Say  { param([string]$Text) Write-Host $Text }
function Head { param([string]$Text) Write-Host ''; Write-Host ("=" * 72); Write-Host $Text; Write-Host ("=" * 72) }
function Find { param([string]$Level, [string]$Text) $script:Findings += "[$Level] $Text"; Say ("  [{0}] {1}" -f $Level, $Text) }
function Did  { param([string]$Text) $script:Fixes += $Text; Say ("  [已修复] " + $Text) }

function Get-AliveProcess {
    param($ProcId)
    try { $p = Get-Process -Id ([int]$ProcId) -ErrorAction Stop; return $p } catch { return $null }
}

function Read-LeasePid {   # 租约文件内容就是持有者 pid（纯文本）
    param([string]$Path)
    try {
        $txt = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
        $m = [regex]::Match([string]$txt, '\d{2,}')
        if ($m.Success) { return [int]$m.Value }
    } catch { }
    return $null
}

# ---------------------------------------------------------------- 0. 定包根
Head '0. 定位包根（启动器 exe 所在目录）'
$cands = @()
if ($Root) { $cands += $Root }
$cands += @(
    'D:\115us\新建文件夹',
    'D:\115us',
    (Join-Path $env:USERPROFILE 'Desktop\新建文件夹'),
    (Split-Path -Parent $MyInvocation.MyCommand.Path),
    (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path))
)
$PackRoot = $null
foreach ($c in $cands) {
    if (-not $c) { continue }
    if (-not (Test-Path -LiteralPath $c)) { continue }
    $hasExe = @(Get-ChildItem -LiteralPath $c -Filter 'DFO-115US*.exe' -File -ErrorAction SilentlyContinue).Count -gt 0
    if ($hasExe) { $PackRoot = (Resolve-Path -LiteralPath $c).Path; break }
}
if (-not $PackRoot) {
    Say '  没自动找到包根。请显式指定，例如：'
    Say '    -Root "D:\115us\新建文件夹"'
    exit 2
}
$LauncherExe = @(Get-ChildItem -LiteralPath $PackRoot -Filter 'DFO-115US*.exe' -File |
        Where-Object { $_.Name -notmatch '\.(old|new|part)$' } |
        Sort-Object LastWriteTime -Descending)[0]
Say ("  包根：{0}" -f $PackRoot)
Say ("  启动器：{0}（{1:N0} B，改于 {2}）" -f $LauncherExe.Name, $LauncherExe.Length, $LauncherExe.LastWriteTime)
if ($LauncherExe.Name -match '\s\(\d+\)') {
    Find WARN ("启动器文件名带括号（{0}）—— 通常是浏览器重复下载；自更新时改名容易失败" -f $LauncherExe.Name)
}

$ServerDir = Join-Path $PackRoot 'server\work\dfo-lan'
$StorageDir = Join-Path $ServerDir 'runtime\storage'
$RuntimeDir = Join-Path $ServerDir 'runtime'

# ------------------------------------------------- 1. 启动器版本（症状 A）
Head '1. 启动器自身版本（症状 A：当前 0.0.0 → 被自降级）'
$exeVer = $null
try {
    $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($LauncherExe.FullName)
    $exeVer = $vi.FileVersion
} catch { }
$verJsonPath = Join-Path $PackRoot 'version.json'
$manifestPath = Join-Path $PackRoot '资源清单.json'
$verJsonVer = $null; $verJsonSha = $null; $verJsonSize = $null
if (Test-Path -LiteralPath $verJsonPath) {
    try {
        $j = Get-Content -LiteralPath $verJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $verJsonVer = $j.version; $verJsonSha = ([string]$j.exe_sha256).ToLower(); $verJsonSize = $j.exe_size
    } catch { Find WARN "version.json 解析失败：$($_.Exception.Message)" }
}
$manifestVer = $null
if (Test-Path -LiteralPath $manifestPath) {
    try {
        $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $manifestVer = $m.version
    } catch { Find WARN "资源清单.json 解析失败：$($_.Exception.Message)" }
}
$ownSha = (Get-FileHash -LiteralPath $LauncherExe.FullName -Algorithm SHA256).Hash.ToLower()

Say ("  exe VERSIONINFO 版本 : {0}" -f $(if ($exeVer) { $exeVer } else { '(读不到)' }))
Say ("  包根 version.json    : {0}" -f $(if (Test-Path -LiteralPath $verJsonPath) { "version=$verJsonVer size=$verJsonSize sha=$($verJsonSha.Substring(0,[Math]::Min(12,$verJsonSha.Length)))…" } else { '(没有这个文件)' }))
Say ("  包根 资源清单.json   : {0}" -f $(if (Test-Path -LiteralPath $manifestPath) { "version=$manifestVer" } else { '(没有这个文件)' }))
Say ("  当前 exe 实际 sha256 : {0}…（{1:N0} B）" -f $ownSha.Substring(0, 12), $LauncherExe.Length)

$effectiveVer = $null
if ($manifestVer) { $effectiveVer = $manifestVer } elseif ($verJsonVer) { $effectiveVer = $verJsonVer }
$reason = if (-not $verJsonPath -or -not (Test-Path -LiteralPath $verJsonPath)) { '包根没有 version.json' }
          elseif (-not $verJsonVer) { 'version.json 里没有 version 字段' } else { '' }

if (-not $effectiveVer) {
    Find BAD ("启动器会把自己的版本读成 0.0.0（原因：{0}）→ 每次自更新都会去下载源仓库里那个更旧的版本并替换自己（自降级）" -f $reason)
}
elseif ($verJsonSize -and ([int64]$verJsonSize -ne $LauncherExe.Length)) {
    Find WARN ("version.json 记的大小（{0}）与当前 exe（{1}）不一致 —— 说明这个 exe 不是这份清单描述的那个；自更新仍可能来替换它" -f $verJsonSize, $LauncherExe.Length)
}

# 推导该写进 version.json 的版本号：显式参数 > exe VERSIONINFO > 清单/现有值
$targetVer = $null
if ($Version) { $targetVer = $Version.TrimStart('v') }
elseif ($exeVer -and $exeVer -notmatch '^0\.0\.') { $targetVer = ($exeVer -split '\.')[0..2] -join '.' }
elseif ($effectiveVer -and $effectiveVer -notmatch '^0\.0\.') { $targetVer = $effectiveVer }

# -------------------------------------------------- 2. 残留进程与旧件
Head '2. 残留进程 / .old .new 残留（自更新改名失败与启动失败都常由它们引起）'
$pat = 'wireprobe|dfolauncher|probe|gmtool'
$procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match $pat })
if ($procs.Count -eq 0) { Say '  没有 wireprobe / dfolauncher / probe / gmtool 进程在跑' }
foreach ($p in $procs) {
    $start = try { $p.StartTime } catch { $null }
    Say ("  pid {0,-6} {1,-28} 启动于 {2}" -f $p.Id, $p.ProcessName, $start)
}

$junk = @(Get-ChildItem -LiteralPath $PackRoot -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '\.(old|new|part)$' })
if ($junk.Count -eq 0) { Say '  包根没有 .old / .new / .part 残留' }
foreach ($f in $junk) {
    Say ("  {0}  {1:N0} B  改于 {2}" -f $f.Name, $f.Length, $f.LastWriteTime)
    Find WARN ("残留旧件：" + $f.Name + "（正在运行的 exe 不允许覆盖，只允许改名；这个残留说明上次替换/清理没走完）")
}

# ---------------------------------------------------- 3. 存档管理租约
Head '3. SQLite 管理租约（症状 B：网关写出 ready.json 之前就退出）'
$guards = @()
if (Test-Path -LiteralPath $StorageDir) {
    $guards = @(Get-ChildItem -LiteralPath $StorageDir -File -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like '*.admin-guard' })
}
if (-not (Test-Path -LiteralPath $StorageDir)) {
    Find WARN ("还没有存储目录（{0}）—— 说明这份包还没成功启动过哪怕一次" -f $StorageDir)
}
elseif ($guards.Count -eq 0) {
    Say '  没有 <库>.admin-guard 租约文件（正常状态）'
}
$liveLeasePids = @()
foreach ($g in $guards) {
    $holder = Read-LeasePid $g.FullName
    $age = [int]((Get-Date) - $g.LastWriteTime).TotalSeconds
    if (-not $holder) {
        Find BAD ("租约文件读不出持有者 pid：{0}（{1}s 未更新）—— 它会挡住下一次启动" -f $g.Name, $age)
    }
    else {
        $alive = Get-AliveProcess $holder
        if ($alive) {
            $liveLeasePids += $holder
            Say ("  {0}：持有者 pid {1}（{2}）仍在运行，最近续租 {3}s 前" -f $g.Name, $holder, $alive.ProcessName, $age)
            Find BAD ("存档管理租约正被活进程 {0} 占着 —— 网关拿不到租约就会拒绝启动、不写 ready.json、不听 7001（这就是症状 B 的机制）" -f $holder)
        }
        else {
            Say ("  {0}：持有者 pid {1} 已经不在（最近续租 {2}s 前）" -f $g.Name, $holder, $age)
            Find WARN ("死租约：" + $g.Name + "（持有者进程已退出；超过 60s 未续租，网关会忽略它，但留着也会让判断变脏）")
        }
    }
}

# ------------------------------------------------------- 4. 端口 / 客户端
Head '4. 端口与客户端（网关能不能起来的前置条件）'
$port = Get-NetTCPConnection -LocalPort 7001 -State Listen -ErrorAction SilentlyContinue
if ($port) {
    $owner = try { (Get-Process -Id $port.OwningProcess).ProcessName } catch { '未知' }
    Find WARN ("7001 已在监听（pid {0} {1}）—— 已有服务端在跑；请先「停止游戏」或结束它" -f $port.OwningProcess, $owner)
}
else { Say '  7001 当前空闲（正常）' }

$clientDir = $null
foreach ($cf in @((Join-Path $PackRoot 'server\launcher.local.json'), (Join-Path $PackRoot 'launcher.local.json'))) {
    if (Test-Path -LiteralPath $cf) {
        try { $clientDir = (Get-Content -LiteralPath $cf -Raw -Encoding UTF8 | ConvertFrom-Json).client_dir } catch { }
    }
    if ($clientDir) { break }
}
if (-not $clientDir) { $clientDir = Join-Path $PackRoot 'client' }
Say ("  游戏客户端目录：{0}" -f $clientDir)
foreach ($need in @('DFO.exe', 'Script.pvf', 'sk.dat')) {
    $p = Join-Path $clientDir $need
    if (Test-Path -LiteralPath $p) { Say ("    OK      {0}" -f $need) }
    else { Find BAD ("客户端缺少 {0}（服务端要拿 Script.pvf 解内层 PVF；缺了这一步就会失败）" -f $need) }
}
$inner = Join-Path $ServerDir '..\client-build\Script.inner.pvf'
if (Test-Path -LiteralPath $inner) { Say ("  内层 PVF：已生成（{0:N0} B）" -f (Get-Item -LiteralPath $inner).Length) }
else { Find WARN '内层 PVF 还没生成 —— 第一次点「开始游戏」时会自动生成（约 760 MB，要几十秒）' }

# ------------------------------------------------------------- 5. 执行修复
if ($Fix) {
    Head '5. 执行修复（-Fix）'
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $backupDir = Join-Path $RuntimeDir ("repair-backup\{0}" -f $stamp)
    function Backup-Item { param([string]$Path)
        if (-not (Test-Path -LiteralPath $Path)) { return }
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
        Copy-Item -LiteralPath $Path -Destination (Join-Path $backupDir (Split-Path -Leaf $Path)) -Force -ErrorAction SilentlyContinue
    }

    # 5.1 结束残留进程（只结束我们点名的那几类）
    foreach ($p in $procs) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
            Did ("结束残留进程 pid {0} {1}" -f $p.Id, $p.ProcessName)
        } catch {
            Say ("  结束 pid {0} 失败：{1}" -f $p.Id, $_.Exception.Message)
        }
    }
    Start-Sleep -Seconds 2
    # 再收一次：刚被结束的进程可能又拉起了子进程
    @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'wireprobe|dfolauncher|probe' }) |
        ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction Stop; Did ("结束 pid {0} {1}" -f $_.Id, $_.ProcessName) } catch { } }

    # 5.2 清死租约（活进程已在上一步结束；这里按"持有者是否还在"复核一遍）
    foreach ($g in $guards) {
        $holder = Read-LeasePid $g.FullName
        $alive = if ($holder) { Get-AliveProcess $holder } else { $null }
        if ($alive) {
            Say ("  保留 {0}：持有者 pid {1} 仍在运行（它还在写存档，删了它没有任何好处）" -f $g.Name, $holder)
        }
        else {
            Backup-Item $g.FullName
            try { Remove-Item -LiteralPath $g.FullName -Force -ErrorAction Stop; Did ("清掉租约 " + $g.Name) }
            catch { Say ("  删 {0} 失败：{1}" -f $g.Name, $_.Exception.Message) }
        }
    }
    # 保险：如果还有租约但持有者已死（新产生的），也清掉
    Get-ChildItem -LiteralPath $StorageDir -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like '*.admin-guard' } | ForEach-Object {
            $holder = Read-LeasePid $_.FullName
            if (-not $holder -or -not (Get-AliveProcess $holder)) {
                Backup-Item $_.FullName
                Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
                Did ("清掉租约 " + $_.Name)
            }
        }

    # 5.3 清 .old / .new / .part（进程已结束，改名/删除此时才可能成功）
    foreach ($f in @(Get-ChildItem -LiteralPath $PackRoot -File -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '\.(new|part)$' })) {
        try { Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop; Did ("删掉半成品 " + $f.Name) }
        catch { Say ("  删 {0} 失败：{1}（多半还被占用）" -f $f.Name, $_.Exception.Message) }
    }
    foreach ($f in @(Get-ChildItem -LiteralPath $PackRoot -File -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '\.old$' })) {
        if ($SwapOld) {
            $cur = $LauncherExe.FullName
            $bak = "$cur.before-swap-$stamp"
            try {
                Move-Item -LiteralPath $cur -Destination $bak -Force -ErrorAction Stop
                Move-Item -LiteralPath $f.FullName -Destination $cur -Force -ErrorAction Stop
                Did ("已把 {0} 换回原位（被降级前的程序）；换下来的那份留在 {1}" -f $f.Name, (Split-Path -Leaf $bak))
            } catch {
                Say ("  换回失败：{0}" -f $_.Exception.Message)
            }
        }
        else {
            Say ("  保留 {0}（想换回来就在 -Fix 之外再加 -SwapOld；注意它可能与盘上的配置不同版）" -f $f.Name)
        }
    }

    # 5.4 补 version.json（治症状 A 的根：让启动器读得到自己的版本，不再判成 0.0.0）
    if (-not $targetVer) {
        Say '  跳过写 version.json：推不出可信版本号。若确实需要，请显式传 -Version（例如 -Version 1.6.6）'
    }
    else {
        Backup-Item $verJsonPath
        $freshSha = (Get-FileHash -LiteralPath $LauncherExe.FullName -Algorithm SHA256).Hash.ToLower()
        $obj = [ordered]@{
            version    = $targetVer
            exe_url    = $LauncherExe.Name
            exe_size   = [int64]$LauncherExe.Length
            exe_sha256 = $freshSha
            notes      = ("现场修复脚本写入：把版本号钉成本机 exe 的真实版本（{0}），避免启动器把自己的版本读成 0.0.0 而反复自降级。" -f $targetVer)
        }
        $json = ($obj | ConvertTo-Json -Depth 4)
        [System.IO.File]::WriteAllText($verJsonPath, $json, (New-Object System.Text.UTF8Encoding($true)))
        Did ("写好 version.json：version={0} size={1} sha={2}…（写前已备份）" -f $targetVer, $LauncherExe.Length, $freshSha.Substring(0, 12))
        Say '  注意：若包根存在 资源清单.json，启动器优先认它里的 version；两者不一致时以资源清单为准。'
    }
}
else {
    Head '5. 没有执行修复（只读模式）'
    Say '  要动手就重跑一次，末尾加 -Fix：'
    Say ("    powershell -NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -Root `"$PackRoot`" -Fix")
}

# --------------------------------------------------------------- 6. 结论
Head '结论与下一步'
if ($script:Findings.Count -eq 0) { Say '  没有发现问题。' }
else { $script:Findings | ForEach-Object { Say ("  " + $_) } }
Say ''
Say '  下一步：'
Say '    1) 用【同一个】exe（不要另存成 (1)(2)）再点一次「开始游戏」；'
Say '    2) 若还报「网关进程在写出 ready.json 之前就退出了」，把这个文件发出来 —— 原因在里面：'
Say ("       {0}" -f (Join-Path $RuntimeDir 'roles_*\gateway.err（最新那个目录）'))
Say '    3) 别用命令行 --self-update 反复更新：源仓库那份比本机旧，会被它换掉自己。'
Say ''
Say ("  修复动作 {0} 项；只读发现 {1} 项。" -f $script:Fixes.Count, $script:Findings.Count)
