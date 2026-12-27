param([ValidateSet('Clean','Install','Remove','Preview','Daily')]$Mode='Clean')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$runtime=Join-Path $root 'runtime'
$logs=Join-Path $runtime 'Logs'

$key=[guid]::new([byte[]]([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToLowerInvariant()))[0..15]))
$link=Join-Path ([Environment]::GetFolderPath('Startup')) "DNF100-LogCleanup-$key.lnk"
if($Mode -eq 'Remove'){
    if(Test-Path -LiteralPath $link){Remove-Item -LiteralPath $link}
    Write-Host '已取消本客户端的每日清理。'
    return
}
if($Mode -eq 'Daily'){
    $mutex=New-Object Threading.Mutex($false,"Local\DNFLog-$key")
    if(!$mutex.WaitOne(0)){return}
    try{
        while(Test-Path -LiteralPath $link){
            & $PSCommandPath -Mode Clean
            $next=(Get-Date).AddDays(1)
            while((Get-Date) -lt $next -and (Test-Path -LiteralPath $link)){Start-Sleep -Seconds 60}
        }
    }finally{$mutex.ReleaseMutex();$mutex.Dispose()}
    return
}
foreach($path in $runtime,$logs){
    $item=Get-Item -LiteralPath $path
    if(!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw '请将 LogCleanup 文件夹放在客户端根目录，日志目录不能是链接。'}
}

if($Mode -eq 'Install'){
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($link)
    $shortcut.TargetPath="$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $shortcut.Arguments='-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$PSCommandPath+'" -Mode Daily'
    $shortcut.WindowStyle=7
    $shortcut.Save()
    Start-Process -FilePath $shortcut.TargetPath -ArgumentList $shortcut.Arguments -WindowStyle Hidden
    Write-Host '已开启登录时及每隔24小时清理。'
    return
}
$cutoff=[datetime]::UtcNow.AddDays(-7)
$count=0
$bytes=0
$skipped=0
foreach($file in Get-ChildItem -LiteralPath $logs -File){
    if($file.Name -notmatch '^\d{8}T\d+Z-p(\d+)-(client|packets)\.log(\.previous)?$' -or $file.LastWriteTimeUtc -ge $cutoff -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){continue}
    $owner=Get-Process -Id ([int]$Matches[1]) -ErrorAction SilentlyContinue
    if($owner -and $owner.ProcessName -notin @("svchost","crashpad_handler") -and (!$owner.StartTime -or $owner.StartTime -le $file.LastWriteTime)){$skipped++;continue}
    try{
        $size=$file.Length
        if($Mode -ne 'Preview'){
            $stream=[IO.File]::Open($file.FullName,'Open','Read','None')
            $stream.Dispose()
            $file.Refresh()
            if($file.LastWriteTimeUtc -ge $cutoff){continue}
            Remove-Item -LiteralPath $file.FullName -ErrorAction Stop
        }
        $count++
        $bytes+=$size
    }catch{$skipped++;Write-Warning $_.Exception.Message}
}
Write-Host "$Mode  超过7天的日志 $count 个，共 $([math]::Round($bytes/1MB,2)) MB，跳过 $skipped 个。"
