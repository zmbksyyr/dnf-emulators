[CmdletBinding()]
param(
    [string]$Root='',
    [ValidateSet('Start','BuildRun','Stop','Status')][string]$Mode='Start',
    [string]$ServerRoot='',
    [switch]$ServerOnly,
    [switch]$NoCapture,
    [switch]$NonInteractive,
    [string]$ClientDirectory='',
    [ValidateRange(5,300)][int]$ReadyTimeoutSeconds=90
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$Root=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$isolated=![string]::IsNullOrWhiteSpace($ServerRoot)
$next=if($isolated){[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')}else{Join-Path $Root 'Server/Next'}
if($isolated -and (!$ServerOnly -or !$next.StartsWith((Join-Path $Root 'Work')+'\',[StringComparison]::OrdinalIgnoreCase))){throw 'An overridden ServerRoot must be inside Repository/Work and requires -ServerOnly.'}
$hostFile=Join-Path $next 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
$runtime=Join-Path $next 'runtime'
$receiptFile=Join-Path $runtime 'local-run.json'
$readyFile=Join-Path $runtime 'next-ready.json'
$bridge=Join-Path $runtime 'client-launch'
$shell=Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$dotnet=(Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$lifecycleLock=$null
$attemptStarted=$false
function Read-Json([string]$Path){if(Test-Path -LiteralPath $Path -PathType Leaf){try{return ([IO.File]::ReadAllText($Path)|ConvertFrom-Json)}catch{Write-Warning ('Ignored invalid metadata: '+$Path)}};return $null}
function Save-Json([string]$Path,$Value){[void][IO.Directory]::CreateDirectory((Split-Path -Parent $Path));$tmp=$Path+'.pending';[IO.File]::WriteAllText($tmp,($Value|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false));Move-Item -LiteralPath $tmp -Destination $Path -Force}
function Same-Path([string]$A,[string]$B){return $A -and $B -and [string]::Equals([IO.Path]::GetFullPath($A),[IO.Path]::GetFullPath($B),[StringComparison]::OrdinalIgnoreCase)}
function Process-Identity([int]$ProcessId){
    try{
        $p=Get-Process -Id $ProcessId -ErrorAction Stop
        $c=Get-CimInstance Win32_Process -Filter ('ProcessId='+$ProcessId) -ErrorAction Stop
        if($p.HasExited -or !$c -or !$c.ExecutablePath){return $null}
        return [pscustomobject]@{ProcessId=$ProcessId;ExecutablePath=[string]$c.ExecutablePath;StartedUtcTicks=$p.StartTime.ToUniversalTime().Ticks;CommandLine=[string]$c.CommandLine;ParentProcessId=[int]$c.ParentProcessId}
    }catch{return $null}
}
function Match-Identity($Identity){
    if(!$Identity){return $null};$live=Process-Identity ([int]$Identity.ProcessId)
    if($live -and (Same-Path $live.ExecutablePath $Identity.ExecutablePath) -and $live.StartedUtcTicks -eq [long]$Identity.StartedUtcTicks){return $live};return $null
}
function Is-Server($p){
    if(!$p -or !(Same-Path $p.ExecutablePath $dotnet)){return $false}
    # Both positional DLL and --root must be full, exact arguments.
    return $p.CommandLine -match ('(?:^|\s)"?'+[regex]::Escape($hostFile)+'"?(?=\s|$)') -and $p.CommandLine -match ('(?:^|\s)--root\s+"?'+[regex]::Escape($next)+'"?(?=\s|$)')
}
function Find-Servers{
    $found=@{}
    $ready=Read-Json $readyFile
    if($ready -and (Same-Path $ready.HostPath $hostFile)){
        $p=Process-Identity ([int]$ready.ProcessId)
        if((Is-Server $p) -and $p.StartedUtcTicks -eq [long]$ready.StartedUtcTicks){$found[$p.ProcessId]=$p}
    }
    foreach($c in @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'")){
        $p=Process-Identity ([int]$c.ProcessId)
        if(Is-Server $p){$found[$p.ProcessId]=$p}
    }
    return @($found.Values)
}
function Stop-Verified($Identity){
    $live=Match-Identity $Identity
    if(!$live){return}
    $p=Get-Process -Id $live.ProcessId -ErrorAction Stop
    [void]$p.CloseMainWindow()
    if(!$p.WaitForExit(1500)){
        if(Match-Identity $Identity){Stop-Process -Id $live.ProcessId -Force -ErrorAction Stop}
        if(!$p.WaitForExit(10000)){throw ('Process did not exit: '+$live.ProcessId)}
    }
}
function Owned-Clients($Receipt){
    if($ServerOnly){return @()}
    $found=@{};$parents=@{}
    $configuration=Read-Json (Join-Path $next 'config/local.json')
    $clientBoundary=if($configuration -and $configuration.Gameplay.ClientDirectory){[IO.Path]::GetFullPath([string]$configuration.Gameplay.ClientDirectory).TrimEnd('\')+'\'}else{''}
    if($Receipt -and (Same-Path $Receipt.ProjectRoot $Root) -and (Same-Path $Receipt.ServerRoot $next)){
        foreach($identity in @($Receipt.ClientProcesses)){
            $p=Match-Identity $identity
            if($clientBoundary -and (Same-Path $Receipt.ClientDirectory $configuration.Gameplay.ClientDirectory) -and $identity.ExecutablePath -and $identity.ExecutablePath.StartsWith($clientBoundary,[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($identity.ExecutablePath) -in @('DNF.exe','DNF100Launcher.exe','GameLoader.exe','TP3Helper.exe','Noop.exe'))){
                if($p){$found[$p.ProcessId]=$p}
                # Native DNF replaces its bootstrap with a child. Retain the
                # exited parent's identity, bounded by any later PID reuse.
                $reused=if(!$p){Process-Identity ([int]$identity.ProcessId)}else{$null}
                $parents[[int]$identity.ProcessId]=@{Start=[long]$identity.StartedUtcTicks;End=$(if($reused){[long]$reused.StartedUtcTicks}else{[long]::MaxValue})}
            }
        }
    }
    # Recover this bridge's launcher after an interrupted startup, without using process names alone.
    $all=@(Get-CimInstance Win32_Process)
    foreach($c in $all){
        if($c.Name -eq 'DNF100Launcher.exe' -and $c.CommandLine -match ('(?:^|\s)--project\s+"?'+[regex]::Escape($bridge)+'"?(?=\s|$)')){
            $p=Process-Identity ([int]$c.ProcessId);if($p -and $configuration -and (Same-Path $p.ExecutablePath $configuration.Gameplay.Launcher)){$found[$p.ProcessId]=$p;$parents[$p.ProcessId]=@{Start=[long]$p.StartedUtcTicks;End=[long]::MaxValue}}
        }
    }
    for($depth=0;$depth -lt 5;$depth++){
        foreach($c in $all){
            if($parents.ContainsKey([int]$c.ParentProcessId) -and $c.Name -in @('DNF.exe','GameLoader.exe','TP3Helper.exe','Noop.exe')){
                $p=Process-Identity ([int]$c.ProcessId)
                $parent=$parents[[int]$c.ParentProcessId]
                if($p -and $clientBoundary -and $p.ExecutablePath.StartsWith($clientBoundary,[StringComparison]::OrdinalIgnoreCase) -and $p.StartedUtcTicks -ge $parent.Start -and $p.StartedUtcTicks -lt $parent.End){$found[$p.ProcessId]=$p;$parents[$p.ProcessId]=@{Start=[long]$p.StartedUtcTicks;End=[long]::MaxValue}}
            }
        }
    }
    return @($found.Values)
}
function Merge-ClientHistory($Existing,$Live){
    $history=@{}
    foreach($item in @($Existing)+@($Live)){if($item){$history[([string]$item.ProcessId+':'+$item.StartedUtcTicks)]=$item}}
    return @($history.Values)
}
function Is-CaptureWindow($p){
    if(!$p -or !(Same-Path $p.ExecutablePath $shell)){return $false}
    $captureScript=Join-Path $Root 'Tool/Capture-Frames.ps1'
    return $p.CommandLine -match ('(?:^|\s)-File\s+"?'+[regex]::Escape($captureScript)+'"?(?=\s|$)') -and
        $p.CommandLine -match '(?:^|\s)-Mode\s+Watch(?=\s|$)' -and
        $p.CommandLine -match ('(?:^|\s)-Root\s+"?'+[regex]::Escape($Root)+'"?(?=\s|$)') -and
        $p.CommandLine -match ('(?:^|\s)-ServerRoot\s+"?'+[regex]::Escape($next)+'"?(?=\s|$)') -and
        $p.CommandLine -match '(?:^|\s)-CaptureId\s+[0-9a-f]{32}(?=\s|$)'
}
function Stop-CaptureWindows{
    foreach($candidate in @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'")){
        $identity=Process-Identity ([int]$candidate.ProcessId)
        if(!(Is-CaptureWindow $identity)){continue}
        $id=[regex]::Match($identity.CommandLine,'(?:^|\s)-CaptureId\s+([0-9a-f]{32})(?=\s|$)').Groups[1].Value
        $directory=Join-Path $runtime ('logs/captures/'+$id)
        if(Test-Path -LiteralPath (Join-Path $directory 'session.json')){
            [IO.File]::WriteAllText((Join-Path $directory 'stop.request'),[DateTime]::UtcNow.ToString('o'),[Text.UTF8Encoding]::new($false))
        }
        $process=Get-Process -Id $identity.ProcessId -ErrorAction SilentlyContinue
        if($process -and !$process.WaitForExit(5000)){Stop-Verified $identity}
    }
}
function Start-CaptureWindow($Receipt,[long]$StartOffset){
    $id=[guid]::NewGuid().ToString('N')
    $directory=Join-Path $runtime ('logs/captures/'+$id)
    [void][IO.Directory]::CreateDirectory($directory)
    Save-Json (Join-Path $directory 'session.json') ([ordered]@{Schema=1;Id=$id;StartedUtc=[DateTime]::UtcNow.ToString('o');ProjectRoot=$Root;ServerRoot=$next;Server=$Receipt.Server;FramePath=(Get-FramePath $next);StartOffset=$StartOffset})
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $Root 'Tool/Capture-Frames.ps1'),'-Mode','Watch','-Root',$Root,'-ServerRoot',$next,'-CaptureId',$id)
    $argumentLine=($arguments|ForEach-Object{if($_ -match '^[-a-zA-Z0-9]+$'){[string]$_}else{ConvertTo-LocalCandidateArgument ([string]$_)}}) -join ' '
    # Like the server, the viewer must survive the invoking shell's process job.
    # The user-facing capture window is intentional; automation stays hidden.
    $captureStartup=New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ShowWindow=[uint16]$(if($NonInteractive){0}else{1})}
    $captureCommand=(ConvertTo-LocalCandidateArgument $shell)+' '+$argumentLine
    $created=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine=$captureCommand;CurrentDirectory=$Root;ProcessStartupInformation=$captureStartup}
    if($created.ReturnValue -ne 0){throw ('Capture window creation failed (code='+$created.ReturnValue+').')}
    $process=Get-Process -Id ([int]$created.ProcessId) -ErrorAction Stop
    $identity=Process-Identity $process.Id
    if(!(Is-CaptureWindow $identity)){throw 'Could not identify the capture window process.'}
    $Receipt.Capture=[ordered]@{Id=$id;Directory=$directory;Process=$identity;FrameLog=(Get-FramePath $next);PacketLog=(Join-Path $directory 'packets.log');ErrorLog=(Join-Path $directory 'viewer.log')}
    Save-Json $receiptFile $Receipt
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    do{
        $status=Read-Json (Join-Path $directory 'status.json')
        if($status -and $status.Id -ceq $id -and $status.ProcessId -eq $process.Id -and $status.State -eq 'Ready'){break}
        if($process.HasExited -or ($status -and $status.State -eq 'Failed')){throw ('Capture window failed. See '+(Join-Path $directory 'viewer.log'))}
        if([DateTime]::UtcNow -ge $deadline){throw ('Capture window readiness timed out. See '+(Join-Path $directory 'viewer.log'))}
        Start-Sleep -Milliseconds 100
    }while($true)
    Write-Host ('抓包已就绪；完整帧日志：'+$Receipt.Capture.FrameLog)
    Write-Host ('本次抓包显示日志：'+$Receipt.Capture.PacketLog)
}
function Stop-Local{
    $receipt=Read-Json $receiptFile
    $owned=@(Owned-Clients $receipt)
    foreach($p in @($owned|Sort-Object @{Expression={if([IO.Path]::GetFileName($_.ExecutablePath) -eq 'DNF100Launcher.exe'){1}else{0}}})){Stop-Verified $p}
    $servers=@(Find-Servers)
    if($servers.Count){
        & $dotnet $hostFile --request-stop --root $next | Out-Host
        if($LASTEXITCODE -ne 0){throw 'Server stop request failed; existing artifacts were preserved.'}
        foreach($identity in $servers){
            $p=Get-Process -Id $identity.ProcessId -ErrorAction SilentlyContinue
            if($p -and !$p.WaitForExit(25000)){
                $live=Match-Identity $identity
                if(Is-Server $live){Write-Warning 'Server shutdown timed out; ending the verified project process.';Stop-Verified $identity}
            }
        }
    }
    if(@(Find-Servers).Count){throw 'The project server is still running; startup was cancelled.'}
    Stop-CaptureWindows
    if(Test-Path -LiteralPath $receiptFile){Remove-Item -LiteralPath $receiptFile -Force}
    Write-Host ('Closed this project: client processes='+$owned.Count+'; server processes='+$servers.Count)
}
function Prepare-LocalConfig{
    return (Get-StartupClientConfig -Root $Root -ClientDirectory $ClientDirectory -ServerOnly:$ServerOnly -NonInteractive:$NonInteractive)
}
Push-Location -LiteralPath $Root
try{
    . (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
    . (Join-Path $PSScriptRoot 'Client-Selection.ps1')
    . (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
    Assert-LocalCandidateNoReparse $Root $next
    Assert-LocalCandidateNoReparse $next $runtime
    # Shared start/stop lock prevents double clicks from starting competing sessions.
    $lockDirectory=Join-Path $Root 'Work/LocalRun'
    [void][IO.Directory]::CreateDirectory($lockDirectory)
    $lockKey=[BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($next.ToLowerInvariant()))).Replace('-','')
    $lifecycleLock=[IO.File]::Open((Join-Path $lockDirectory ($lockKey+'.lock')),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    if($Mode -eq 'Status'){
        $servers=@(Find-Servers);$clients=@(Owned-Clients (Read-Json $receiptFile))
        Write-Host ('Project status: server processes='+$servers.Count+'; client processes='+$clients.Count);exit 0
    }
    Stop-Local
    if($Mode -eq 'Stop'){exit 0}
    if(!$isolated){
        $clientInfo=Prepare-LocalConfig
        if(!(Test-Path -LiteralPath (Join-Path $Root '.git'))){
            & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Tool/Start-Source.ps1') --snapshot-only
            if($LASTEXITCODE -ne 0){throw 'Could not import the source archive.'}
        }
        & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Tool/Check-Resources.ps1') -Root $Root -FrameworkRoot $next
        if($LASTEXITCODE -ne 0){throw 'Resource check failed.'}
        $installed=Read-Json (Join-Path $runtime 'installed-source.json')
        $digest=& $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root -DigestOnly
        if($LASTEXITCODE -ne 0){throw 'Could not identify the current source.'}
        $reuse=$installed -and (Test-Path -LiteralPath $hostFile) -and $installed.SourceDigest -eq [string]$digest -and $installed.HostSHA256 -eq (Get-FileHash -LiteralPath $hostFile).Hash
        if($Mode -eq 'BuildRun' -or !$reuse){
            & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Tool/Build-LocalCandidate.ps1') -Root $Root
            if($LASTEXITCODE -ne 0){throw 'Candidate build failed; no server was started.'}
        }else{Write-Host 'Current source matches the installed build; reusing artifacts.'}
    }else{$clientInfo=$null}
    if(!(Test-Path -LiteralPath $hostFile)){throw 'Missing server host artifact.'}
    [void][IO.Directory]::CreateDirectory($runtime)
    $captureStartOffset=0L
    if(!$NoCapture){
        $framePath=Get-FramePath $next
        if(Test-Path -LiteralPath $framePath -PathType Leaf){$captureStartOffset=(Get-Item -LiteralPath $framePath).Length}
    }
    # WMI creates a detached process with no inherited entry-console pipes.
    # Start-Process redirects can keep a calling automation's output pipe alive
    # after PowerShell exits; CMD owns only the two project log file handles.
    $startup=New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ShowWindow=[uint16]0}
    if($next.Contains('%') -or $dotnet.Contains('%')){throw 'Percent characters are unsupported in the server launch path.'}
    $launchHeading='=== server launch '+[DateTime]::UtcNow.ToString('o')+' ==='+[Environment]::NewLine
    foreach($logName in @('local-server.stdout.log','local-server.stderr.log')){[IO.File]::AppendAllText((Join-Path $runtime $logName),$launchHeading,[Text.UTF8Encoding]::new($false))}
    $command='"'+(Join-Path $env:SystemRoot 'System32/cmd.exe')+'" /d /v:off /s /c ""'+$dotnet+'" "'+$hostFile+'" --root "'+$next+'" 1>>"'+(Join-Path $runtime 'local-server.stdout.log')+'" 2>>"'+(Join-Path $runtime 'local-server.stderr.log')+'""'
    $created=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine=$command;CurrentDirectory=$next;ProcessStartupInformation=$startup}
    if($created.ReturnValue -ne 0){throw ('Server process creation failed: '+$created.ReturnValue)}
    $spawnDeadline=[DateTime]::UtcNow.AddSeconds(10)
    $server=$null
    do{
        foreach($child in @(Get-CimInstance Win32_Process -Filter ('ParentProcessId='+$created.ProcessId))){
            $live=Process-Identity ([int]$child.ProcessId)
            if(Is-Server $live){$server=Get-Process -Id $live.ProcessId;break}
        }
        if($server){break}
        Start-Sleep -Milliseconds 100
    }while([DateTime]::UtcNow -lt $spawnDeadline)
    if(!$server){throw ('The server process was not created. See '+(Join-Path $runtime 'local-server.stderr.log'))}
    $attemptStarted=$true
    $identity=Process-Identity $server.Id
    if(!$identity){throw 'Could not identify the new server process.'}
    $identity|Add-Member HostPath $hostFile
    $receipt=[ordered]@{Schema=1;ProjectRoot=$Root;ServerRoot=$next;Server=$identity;ClientDirectory='';ClientProcesses=@()}
    Save-Json $receiptFile $receipt
    $deadline=[DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
    do{
        $ready=Read-Json $readyFile
        if($ready -and $ready.ProcessId -eq $server.Id -and $ready.StartedUtcTicks -eq $identity.StartedUtcTicks -and (Same-Path $ready.HostPath $hostFile) -and $ready.HostSHA256 -eq (Get-FileHash -LiteralPath $hostFile).Hash){break}
        if($server.HasExited){throw ('Server exited before readiness. See '+(Join-Path $runtime 'local-server.stderr.log'))}
        if([DateTime]::UtcNow -gt $deadline){throw 'Server readiness timed out.'}
        Start-Sleep -Milliseconds 200
    }while($true)
    Write-Host ('Server ready. PID='+$server.Id)
    if(!$NoCapture){Start-CaptureWindow $receipt $captureStartOffset}
    else{Write-Host 'Capture window disabled; complete server frame logging remains enabled.'}
    if(!$ServerOnly){
        $prepared=@(& $dotnet $hostFile --prepare-client --root $next)
        if($LASTEXITCODE -ne 0){throw 'Client launch preparation failed.'}
        $receipt.ClientDirectory=$clientInfo.Client
        $launcher=Start-Process -FilePath $clientInfo.Launcher -ArgumentList @('--project',('"'+$bridge+'"'),'--server-verified') -WorkingDirectory $clientInfo.Client -WindowStyle Hidden -PassThru
        $launcherIdentity=Process-Identity $launcher.Id
        if(!$launcherIdentity){throw 'Could not identify the client launcher.'}
        $receipt.ClientProcesses=@($launcherIdentity);Save-Json $receiptFile $receipt
        $deadline=[DateTime]::UtcNow.AddSeconds(15)
        $liveClients=@()
        do{
            $liveClients=@(Owned-Clients ([pscustomobject]$receipt))
            $receipt.ClientProcesses=@(Merge-ClientHistory $receipt.ClientProcesses $liveClients);Save-Json $receiptFile $receipt
            if(@($liveClients|Where-Object{[IO.Path]::GetFileName($_.ExecutablePath) -eq 'DNF.exe'}).Count){break}
            if($launcher.HasExited){throw 'The launcher exited before creating the game process.'}
            Start-Sleep -Milliseconds 300
        }while([DateTime]::UtcNow -lt $deadline)
        if(!@($liveClients|Where-Object{[IO.Path]::GetFileName($_.ExecutablePath) -eq 'DNF.exe'}).Count){throw 'The game process did not appear before the startup deadline.'}
        Write-Host 'Client launch requested. UI verification remains manual.'
    }
    exit 0
}catch [OperationCanceledException]{
    Write-Host $_.Exception.Message
    exit 0
}catch{
    [Console]::Error.WriteLine($_.Exception.Message)
    # Close only identities created by this attempt, never a name-based process set.
    if($attemptStarted -and $lifecycleLock){try{Stop-Local}catch{[Console]::Error.WriteLine('Cleanup: '+$_.Exception.Message)}}
    exit 1
}finally{if($lifecycleLock){$lifecycleLock.Dispose()};Pop-Location}
