# 一键编译成品：dist\ 里得到 DNF控制台.exe + Console\ + Server\，目标机器不用装 .NET。网页 GM 前端跟随服务端放在 Server\GmWeb。
# 服务端不做单文件：它要按自身程序集位置加载 SQLite 原生库、计算自身哈希，所以完整放在 Server\bin。
# 由仓库根目录 BUILD.bat 调用（Windows PowerShell 5.1）。
# 重新编译只替换程序文件；dist\Server\runtime（存档）、dist\Server\config\local.json、dist\Console 里的设置不动。
[CmdletBinding()]
param(
    [string]$Root,
    # 另外打一个控制台自动更新用的 zip：Work\release\DNF100Console-<版本>.zip（不含存档、本机配置和 Script.pvf）
    [switch]$Package
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if(!$Root){ $Root=Split-Path -Parent $PSScriptRoot }
$Root=(Resolve-Path -LiteralPath $Root).Path
$dist=Join-Path $Root 'dist'
$stage=Join-Path $Root 'Work\dist-stage'
$rid='win-x64'

function Step([string]$text){ Write-Host ''; Write-Host ('== '+$text) -ForegroundColor Cyan }
function Fail([string]$text){ Write-Host ''; Write-Host ('失败：'+$text) -ForegroundColor Red; exit 1 }
function Invoke-Checked([string]$what,[scriptblock]$block){ & $block; if($LASTEXITCODE -ne 0){ Fail "$what (exit $LASTEXITCODE)" } }

# ── 1. 环境检查 ──
Step '检查 .NET SDK'
$sdks=@(& dotnet --list-sdks 2>$null)
if($LASTEXITCODE -ne 0 -or !($sdks | Where-Object { $_ -match '^10\.' })){
    Fail '没有找到 .NET 10 SDK。请到 https://dotnet.microsoft.com/download/dotnet/10.0 安装 SDK（x64）后重试。'
}
Write-Host ('  '+(($sdks | Where-Object { $_ -match '^10\.' }) -join '; '))

# ── 2. 成品正在运行也能编译 ──
# 控制台开着：exe 改名让位，新版下次打开控制台生效（Windows 允许给运行中的 exe 改名）。
# 服务端开着：编译完、写入 dist 前用 --request-stop 让它正常存盘退出，之后在控制台里点启动即可。
function Get-Running([string]$exe){
    @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -and ([IO.Path]::GetFullPath($_.Path) -ieq $exe) } catch { $false } })
}
$serverExe=Join-Path $dist 'Server\bin\Serve100.Host.exe'
$consoleExe=Join-Path $dist 'DNF控制台.exe'
# 清理上次让位留下的旧控制台（还在运行就留着）
Get-ChildItem -LiteralPath $dist -Filter 'DNF控制台.exe.old*' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop } catch {} }

# ── 3. 版本号：日期_当天第几次编译 ──
$today=Get-Date -Format 'yyyyMMdd'
$counter=Join-Path $Root 'Work\build-number.txt'
$n=1
if(Test-Path -LiteralPath $counter){
    $parts=([IO.File]::ReadAllText($counter)).Trim() -split '_'
    if($parts.Count -eq 2 -and $parts[0] -eq $today){ $n=[int]$parts[1]+1 }
}
$version="${today}_$n"
Step "版本 $version"

if(Test-Path -LiteralPath $stage){ Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

# ── 4. 服务端 ──
Step '编译服务端（自带运行库，程序放在 Server\bin）'
$serverStage=Join-Path $stage 'Server'
Invoke-Checked '服务端编译失败' { dotnet publish (Join-Path $Root 'Server\src\Serve100.Host\Serve100.Host.csproj') -c Release -r $rid --self-contained true --nologo -v q `
    -p:DebugType=none -o (Join-Path $serverStage 'bin') }

# 配置：server.json 跟随源码；local.json 只在成品里还没有时从 local.example.json 生成（之后归用户管）。
New-Item -ItemType Directory -Force -Path (Join-Path $serverStage 'config') | Out-Null
Copy-Item -LiteralPath (Join-Path $Root 'Server\config\server.json') -Destination (Join-Path $serverStage 'config\server.json')
Copy-Item -LiteralPath (Join-Path $Root 'Server\config\local.example.json') -Destination (Join-Path $serverStage 'config\local.example.json')

# 资源：PVF 另外处理（300MB，不每次复制）。
$dataSrc=Join-Path $Root 'Server\Data'
foreach($rel in @('channel_info.etc','resource-manifest.json','README.md','Pvf\sk.dat','Pvf\Client100Profile.json',
                  'Pvf\CompanionMaps.json','Pvf\CompanionMaps.json.sha256')){
    $src=Join-Path $dataSrc $rel
    if(!(Test-Path -LiteralPath $src)){ Fail "缺少服务端资源 Server\Data\$rel" }
    $dst=Join-Path (Join-Path $serverStage 'Data') $rel
    New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
    Copy-Item -LiteralPath $src -Destination $dst
}

# ── 5. 客户端插件（嵌进控制台和玩家登录器）、控制台 ──
Step '编译客户端插件'
try { & (Join-Path $PSScriptRoot 'Pack-Plugins.ps1') -Root $Root } catch { Fail $_.Exception.Message }

Step '编译控制台（单文件，自带运行库）'
$consoleStage=Join-Path $stage 'console-publish'
Invoke-Checked '控制台编译失败' { dotnet publish (Join-Path $Root 'Console\src\Console\DnfConsole.csproj') -c Release --nologo -v q `
    "-p:InformationalVersion=$version" -p:DebugType=none -o $consoleStage }

Step '编译玩家登录器（单个小 exe，Win7 可用）'
$loginStage=Join-Path $stage 'login'
Invoke-Checked '玩家登录器编译失败' { dotnet build (Join-Path $Root 'Console\src\Login\DnfLogin.csproj') -c Release --nologo -v q -o $loginStage }
# 检查玩家实际拿到的程序。开发机客户端目录里残留的插件不能证明模板带了内辅。
$loginAssembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $loginStage 'DNF100登录器.exe')))
$pack=$loginAssembly.GetManifestResourceStream('plugins.zip')
if(!$pack){ Fail '登录器模板缺少 plugins.zip。' }
$archive=[IO.Compression.ZipArchive]::new($pack,[IO.Compression.ZipArchiveMode]::Read)
try{
    foreach($file in 'DnfDebug/DnfAssist.dll','DnfDebug/RapidInputHelper.exe'){
        if($archive.GetEntry($file).Length -le 0){ Fail "登录器模板缺少 $file" }
    }
    Write-Host '  登录器已内嵌内辅和按键连发程序。'
}finally{ $archive.Dispose() }

# 本机选装的存档副本服务。网页始终使用 Server\GmWeb，工作区和外部组件不进更新包。
$gmStage=Join-Path $stage 'gm-workspace'
$gmSdk=Join-Path (Split-Path -Parent $Root) '_gm_extract\full\login'
$gmInstall=Join-Path (Split-Path -Parent $Root) 'service100'
if((Test-Path -LiteralPath (Join-Path $gmSdk 'DNF100CN.GM.dll')) -and (Test-Path -LiteralPath (Join-Path $gmInstall 'Dnf100.Launcher.Core.dll'))){
    Step '编译网页 GM 存档工作区'
    Invoke-Checked '网页 GM 工作区编译失败' { dotnet publish (Join-Path $Root 'Tool\GmStudio\GmStudio.csproj') -c Release -r $rid --self-contained false --nologo -v q -p:DebugType=none -o $gmStage }
}

# ── 6. 装进 dist ──
Step "写入 $dist"
New-Item -ItemType Directory -Force -Path $dist,(Join-Path $dist 'Console'),(Join-Path $dist 'Server') | Out-Null
$serverWasRunning=$false
$running=Get-Running $serverExe
if($running.Count -gt 0){
    $serverWasRunning=$true
    Write-Host "  服务端正在运行（PID $($running[0].Id)），发送停止请求……" -ForegroundColor Yellow
    & $serverExe --request-stop --root (Join-Path $dist 'Server') | Out-Null
    foreach($p in $running){ if(!$p.WaitForExit(90000)){ Fail "服务端 90 秒内没有退出（PID $($p.Id)），请在控制台里停止后重试。" } }
    Write-Host '  服务端已停止。' -ForegroundColor Green
}
# Server：镜像程序和资源，保留 runtime（存档/日志）、config\local.json、Script.pvf。
& robocopy $serverStage (Join-Path $dist 'Server') /MIR /XD runtime GmWeb GmCatalog /XF local.json Script.pvf /NFL /NDL /NJH /NJS /NP | Out-Null
if($LASTEXITCODE -ge 8){ Fail "复制服务端到 dist 失败 (robocopy $LASTEXITCODE)" }
$localJson=Join-Path $dist 'Server\config\local.json'
if(!(Test-Path -LiteralPath $localJson)){ Copy-Item -LiteralPath (Join-Path $dist 'Server\config\local.example.json') -Destination $localJson }
# PVF：仓库里有就同步（大小或时间不同才复制）；没有也行，控制台第一次启动服务端时会从客户端复制。
$pvfSrc=Join-Path $dataSrc 'Pvf\Script.pvf'
$pvfDst=Join-Path $dist 'Server\Data\Pvf\Script.pvf'
if(Test-Path -LiteralPath $pvfSrc){
    $a=Get-Item -LiteralPath $pvfSrc
    $b=if(Test-Path -LiteralPath $pvfDst){ Get-Item -LiteralPath $pvfDst }else{ $null }
    if(!$b -or $a.Length -ne $b.Length -or $a.LastWriteTimeUtc -ne $b.LastWriteTimeUtc){
        Write-Host '  复制 Script.pvf……'
        Copy-Item -LiteralPath $pvfSrc -Destination $pvfDst -Force
    }
}elseif(!(Test-Path -LiteralPath $pvfDst)){
    Write-Host '  仓库里没有 Server\Data\Pvf\Script.pvf；第一次启动服务端时控制台会从客户端复制。' -ForegroundColor Yellow
}
$companionHash=[IO.File]::ReadAllText((Join-Path $dist 'Server\Data\Pvf\CompanionMaps.json.sha256')).Trim()
if(!(Test-Path -LiteralPath $pvfDst)){
    Write-Host "  使用智能队友时，客户端和服务端需使用同一份 Script.pvf，SHA256 为 $companionHash"
}elseif((Get-FileHash -LiteralPath $pvfDst -Algorithm SHA256).Hash -ne $companionHash){
    Write-Warning "智能队友不可用。请同步客户端和服务端的配套 Script.pvf（SHA256 $companionHash），或部署自建 PVF 的配套映射。"
}else{ Write-Host '  智能队友地图指纹与服务端 Script.pvf 匹配。' }
# 网页 GM 前端：服务端按 <root>\GmWeb 加载，所以放进 dist\Server\GmWeb（先镜像服务端时 /MIR 会删掉它，这里再补上）
& robocopy (Join-Path $Root 'Server\GmWeb') (Join-Path $dist 'Server\GmWeb') /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if($LASTEXITCODE -ge 8){ Fail "复制网页 GM 到 dist 失败 (robocopy $LASTEXITCODE)" }
# 只合并已复制的页面；不支持的资源格式或写入故障均保留原始入口。
try { & (Join-Path $PSScriptRoot 'Pack-GmWeb.ps1') -WebRoot (Join-Path $dist 'Server\GmWeb') }
catch { Write-Warning ("网页 GM 合并未完成，保留原版页面："+$_.Exception.Message) }
# 控制台 exe：正在运行就先改名让位
$consoleWasRunning=(Get-Running $consoleExe).Count -gt 0
if($consoleWasRunning){
    Move-Item -LiteralPath $consoleExe -Destination ($consoleExe+'.old'+(Get-Date -Format 'HHmmss')) -Force
}
Copy-Item -LiteralPath (Join-Path $consoleStage 'DnfConsole.exe') -Destination $consoleExe -Force
# 有的沙箱工具会给源码目录加“低完整性”标签，编译出的 exe 继承后以低权限运行：控制台一启动就崩、存档转换失败、游戏弹 TP 540。
# 只在带这个标签时改：控制台要高级别（管理员运行时进程级别不会超过文件的级别），服务端普通级别即可。
foreach($item in @(@($consoleExe,'H'),@($serverExe,'M'))){
    if(!((& icacls $item[0]) -match 'Low Mandatory Level|S-1-16-4096')){ continue }
    & icacls $item[0] /setintegritylevel $item[1] | Out-Null
    if($LASTEXITCODE -ne 0){ Write-Warning "没能设置完整性级别：$($item[0])。如果打不开，请用管理员身份重新编译。" }
}
# 控制台「制作登录器」用的模板
$template=Join-Path $dist 'Console\登录器模板'
New-Item -ItemType Directory -Force -Path $template | Out-Null
Copy-Item -LiteralPath (Join-Path $loginStage 'DNF100登录器.exe') -Destination $template -Force
Copy-Item -LiteralPath (Join-Path $Root 'Tool\GmStudy\SnapshotPlayers.cmd') -Destination (Join-Path $dist '存档快照.cmd') -Force
if(Test-Path -LiteralPath $gmStage){
    $gmDir=Join-Path $dist 'GM组件'
    $gmExe=Join-Path $gmDir 'GmStudio.exe'
    # 控制台启动的工作区可能以管理员身份运行，普通构建进程读不到它的 Path。
    $gmRunning=Get-Process -Name GmStudio -ErrorAction SilentlyContinue | Where-Object { !$_.Path -or $_.Path -ieq $gmExe }
    if($gmRunning){
        Write-Warning '网页 GM 工作区正在运行，已保留该组件的当前版本。关闭工作区后可重新构建以更新组件。'
    }else{
        & robocopy $gmStage $gmDir /E /R:0 /W:0 /NFL /NDL /NJH /NJS /NP | Out-Null
        if($LASTEXITCODE -ge 8){ Fail "复制网页 GM 工作区失败 (robocopy $LASTEXITCODE)" }
    }
}
$catalog=Join-Path $Root 'Work\GmCatalog'
if(Test-Path -LiteralPath $catalog){
    & robocopy $catalog (Join-Path $dist 'Server\GmCatalog') *.json.gz /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if($LASTEXITCODE -ge 8){ Fail '复制 GM 资源目录失败。' }
}

# ── 7. 预热 PVF 缓存：服务端第一次启动要花约 2 分钟把 PVF 解析成缓存，放到编译时做，成品第一次打开就快 ──
$srvRoot=Join-Path $dist 'Server'
$cacheFile=Join-Path $srvRoot 'runtime\cache\pvf-prepared-v1.bin'
$pvfNow=Join-Path $srvRoot 'Data\Pvf\Script.pvf'
# 缓存只跟 PVF、配套文件、区域设置和“缓存格式版本”有关。普通代码修复不再让整份 300MB PVF
# 重读重解析；只有 PVF/配套文件变化，或开发者显式提升 PvfResourceProvider.PreparationFormat 才重建。
$providerSource=[IO.File]::ReadAllText((Join-Path $Root 'Server\src\Serve100.Infrastructure\Resources\PvfResourceProvider.cs'))
$cacheFormat=[regex]::Match($providerSource,'PreparationFormat="([^"]+)"').Groups[1].Value
if(!$cacheFormat){ Fail '读不到 PvfResourceProvider.PreparationFormat。' }
$stampFile=Join-Path $srvRoot 'runtime\cache\warm-stamp.txt'
$stamp=''
if(Test-Path -LiteralPath $pvfNow){
    # 与服务端缓存身份一致（PvfProvider.PreparationFormat）：PVF + sk.dat + Client100Profile.json + 格式版本。
    # 不再包含程序集 MVID，改一次小 bug 后可以直接复用上次预热好的解析结果。
    $keyFiles=@('Data\Pvf\sk.dat','Data\Pvf\Client100Profile.json')
    $parts=@($keyFiles | ForEach-Object { $f=Join-Path $srvRoot $_; $_+':'+$(if(Test-Path -LiteralPath $f){ (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash }else{ 'MISSING' }) })
    $pv=Get-Item -LiteralPath $pvfNow; $parts+=('format:'+$cacheFormat); $parts+=('pvf:'+$pv.Length+':'+$pv.LastWriteTimeUtc.Ticks)
    $stamp=$parts -join "`n"
}
$oldStamp=if(Test-Path -LiteralPath $stampFile){ [IO.File]::ReadAllText($stampFile) }else{ '' }
if($stamp -and (!(Test-Path -LiteralPath $cacheFile) -or $oldStamp -ne $stamp)){
    Step '预热 PVF 缓存（第一次、PVF 或服务端代码变化时做，约 2 分钟）'
    $busyPorts=@(Get-NetTCPConnection -State Listen -LocalPort 7001,10019 -ErrorAction SilentlyContinue)
    if($busyPorts.Count -gt 0){
        Write-Host '  7001/10019 被占用（有别的服务端在跑），跳过预热；成品第一次启动会自己建缓存。' -ForegroundColor Yellow
    }else{
        $hostExe=Join-Path $srvRoot 'bin\Serve100.Host.exe'
        $warmLog=Join-Path $Root 'Work\cache-warm.log'
        New-Item -ItemType Directory -Force -Path (Split-Path $warmLog) | Out-Null
        if(Test-Path -LiteralPath $warmLog){ Remove-Item -LiteralPath $warmLog -Force }
        $psi=New-Object Diagnostics.ProcessStartInfo $hostExe,"--root `"$srvRoot`" --gm-web"
        $psi.UseShellExecute=$false; $psi.CreateNoWindow=$true; $psi.WorkingDirectory=$srvRoot
        $psi.RedirectStandardOutput=$true; $psi.RedirectStandardError=$true
        foreach($kv in @{Server__RemoteAccess='false';Server__Address='127.0.0.1';Server__AdvertisedAddress='127.0.0.1';Server__HttpPort='0'}.GetEnumerator()){ $psi.EnvironmentVariables['SERVE100_NEXT_'+$kv.Key]=$kv.Value }
        Remove-Item -LiteralPath (Join-Path $srvRoot 'runtime\gm-web.json') -ErrorAction SilentlyContinue
        $proc=[Diagnostics.Process]::Start($psi)
        $outTask=$proc.StandardOutput.ReadToEndAsync(); $errTask=$proc.StandardError.ReadToEndAsync()
        $sw=[Diagnostics.Stopwatch]::StartNew(); $ready=$false
        while($sw.Elapsed.TotalMinutes -lt 6 -and !$proc.HasExited){
            Start-Sleep -Seconds 2
            if(Test-Path -LiteralPath (Join-Path $srvRoot 'runtime\gm-web.json')){ $ready=$true; break }
            Write-Host ("`r  已用 {0} 秒" -f [int]$sw.Elapsed.TotalSeconds) -NoNewline
        }
        Write-Host ''
        & $hostExe --request-stop --root $srvRoot | Out-Null
        if(!$proc.WaitForExit(60000)){ $proc.Kill() }
        [IO.File]::WriteAllText($warmLog,$outTask.Result+$errTask.Result)
        if($ready){ [IO.File]::WriteAllText($stampFile,$stamp); Write-Host ("  缓存已建好（{0} 秒）" -f [int]$sw.Elapsed.TotalSeconds) -ForegroundColor Green }
        else{ Write-Host "  预热没完成（详见 $warmLog），成品第一次启动会自己建缓存。" -ForegroundColor Yellow }
    }
}

if($Package){
    Step '打控制台更新包'
    Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
    $number=([xml][IO.File]::ReadAllText((Join-Path $Root 'Console\Directory.Build.props'))).Project.PropertyGroup.Version
    $release=Join-Path $Root 'Work\release'
    New-Item -ItemType Directory -Force -Path $release | Out-Null
    $zipPath=Join-Path $release "DNF100Console-$number.zip"
    if(Test-Path -LiteralPath $zipPath){ Remove-Item -LiteralPath $zipPath -Force }
    $zip=[IO.Compression.ZipFile]::Open($zipPath,'Create')
    try{
        $files=@(Get-Item -LiteralPath $consoleExe,(Join-Path $dist '存档快照.cmd'))+@(Get-ChildItem -LiteralPath $template,(Join-Path $dist 'Server') -Recurse -File)
        foreach($f in $files){
            $rel=$f.FullName.Substring($dist.Length+1)
            if($rel -like 'Server\runtime\*' -or $rel -eq 'Server\config\local.json' -or $rel -eq 'Server\Data\Pvf\Script.pvf'){ continue }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel.Replace('\','/'),'Optimal')
        }
    }finally{ $zip.Dispose() }
    Write-Host "  $zipPath" -ForegroundColor Green
}

[IO.File]::WriteAllText($counter,$version)
Remove-Item -LiteralPath $stage -Recurse -Force
Step "完成：$dist\DNF控制台.exe  v$version"
if($serverWasRunning){ Write-Host '  服务端已为更新停止，在控制台里点“启动”即可用新版。' -ForegroundColor Yellow }
if($consoleWasRunning){ Write-Host '  控制台本身有新版，下次打开控制台时生效（不影响现在使用）。' -ForegroundColor Yellow }
exit 0
