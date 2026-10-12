[CmdletBinding()]
param([string]$Root='', [string]$ServerRoot='', [string]$CaptureId='')
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
$captureRoot=[IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$captureNext=if($ServerRoot){[IO.Path]::GetFullPath($ServerRoot).TrimEnd('\','/')}else{Join-Path $captureRoot 'Server'}
. (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
$captureStream=$null;$captureWriter=$null;$captureErrorWriter=$null;$captureDirectory='';$captureStatus=''
$captureRecords=0L;$captureErrors=0L;$capturePending=[Text.StringBuilder]::new();$capturePaused=$false
function Save-CaptureStatus([string]$State){
    $value=[ordered]@{Schema=1;Id=$CaptureId;State=$State;ProcessId=$PID;UpdatedUtc=[DateTime]::UtcNow.ToString('o');Records=$captureRecords;Errors=$captureErrors;SourceOffset=$(if($captureStream){$captureStream.Position}else{0});PacketLog=$(if($captureDirectory){Join-Path $captureDirectory 'packets.log'}else{''})}
    $temporary=$captureStatus+'.pending'
    [IO.File]::WriteAllText($temporary,($value|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temporary -Destination $captureStatus -Force
}
function Write-CaptureError([string]$Message){
    $script:captureErrors++
    if($captureErrorWriter){$captureErrorWriter.WriteLine([DateTime]::UtcNow.ToString('o')+' '+$Message);$captureErrorWriter.Flush()}
    Write-Host $Message -ForegroundColor Red
}
function Show-CaptureLine([string]$Line,[string]$Color){
    # The log gets the complete line before the display-only limit is applied.
    $captureWriter.WriteLine($Line)
    if(!$capturePaused){
        if($Line.Length -gt 1024){$Line=$Line.Substring(0,1024)+' …（完整内容已写入磁盘日志）'}
        Write-Host $Line -ForegroundColor $Color
    }
}
function Format-CaptureHex([string]$Hex){
    return [regex]::Replace($Hex,'(..)(?=.)','$1 ')
}
function Show-CaptureScriptText($Record,[string]$Color){
    # Only the confirmed channel script is UTF-8 text. Other bodies stay binary.
    if($Record.Transport -ne 'Channel' -or $Record.Direction -ne 'ServerToClient' -or
        $Record.Opcode -ne 10 -or $Record.PlainBodyEncoding -ne 'channel-zlib-aes'){return}
    try{
        $hex=[string]$Record.PlainBodyHex
        if(!$hex -or $hex.Length % 32 -ne 0 -or $hex -notmatch '^[0-9A-Fa-f]+$'){throw 'Invalid channel script block boundary'}
        $bytes=New-Object byte[] ($hex.Length/2)
        for($i=0;$i -lt $bytes.Length;$i++){$bytes[$i]=[Convert]::ToByte($hex.Substring($i*2,2),16)}
        $end=$bytes.Length
        while($end -gt 0 -and $bytes[$end-1] -eq 0){$end--}
        if($bytes.Length-$end -gt 15){throw 'Invalid channel script padding'}
        $text=[Text.UTF8Encoding]::new($false,$true).GetString($bytes,0,$end)
        if($text.IndexOf('[server]',[StringComparison]::OrdinalIgnoreCase) -lt 0 -or
            !$text.TrimEnd().EndsWith('[/server]',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid channel script text'}
    }catch{
        # Binary plaintext and the raw frame remain intact even when a text view fails.
        Show-CaptureLine ' text-error: channel script is not valid padded UTF-8 text' 'Yellow'
        return
    }
    # Output errors belong to the viewer lifecycle, not to script decoding.
    foreach($textLine in $text.Replace("`r",'').Split([char]10)){
        if($textLine){Show-CaptureLine (' text: '+[regex]::Replace($textLine,'[\x00-\x08\x0B-\x1F\x7F]',' ')) $Color}
    }
}
function Write-CaptureRecord([string]$Line){
    try{
        $record=$Line|ConvertFrom-Json
        if(!$record.PSObject.Properties['Outcome'] -or !$record.PSObject.Properties['Length']){throw 'Missing Outcome/Length'}
    }catch{
        Show-CaptureLine ('INVALID_JSON '+$Line) 'Red'
        Write-CaptureError ('Invalid complete frame-log record at source offset '+$captureStream.Position+': '+$_.Exception.Message)
        $captureWriter.Flush();return
    }
    $direction=if($record.Direction -eq 'ClientToServer'){'C->S [客户端发送]'}elseif($record.Direction -eq 'ServerToClient'){'S->C [服务端发送]'}else{[string]$record.Direction}
    $color=if($record.Direction -eq 'ClientToServer'){'Cyan'}elseif($record.Direction -eq 'ServerToClient'){'Green'}else{'Yellow'}
    $class=if($null -ne $record.Class){'0x{0:X2}' -f [int]$record.Class}else{'-'}
    $opcode=if($null -ne $record.Opcode){'0x{0:X4}' -f [int]$record.Opcode}else{'-'}
    $decode=if($record.PSObject.Properties['DecodeStatus']){[string]$record.DecodeStatus}else{'Unavailable'}
    $hasPlain=$decode -eq 'Decoded' -and $record.PSObject.Properties['PlainBodyHex'] -and $null -ne $record.PlainBodyHex
    $plainStatus=if($hasPlain){'OK'}elseif($decode -eq 'Invalid'){'DECODE_FAILED'}else{'UNAVAILABLE'}
    $codec=switch([string]$record.PlainBodyEncoding){'wire'{'plaintext'} 'channel-zlib-aes'{'zlib+AES-128-ECB'} 'zlib'{'zlib'} default{'none'}}
    $plainLength=if($hasPlain){([string]$record.PlainBodyHex).Length/2}else{'-'}
    Show-CaptureLine ($direction+' ['+$record.Time+'] '+$record.Transport+' conn='+$record.Connection+' class='+$class+' op='+$opcode+' wire='+$record.Length+'B body='+$plainLength+'B plain='+$plainStatus+' codec='+$codec+' outcome='+$record.Outcome+' decode='+$decode) $color
    if($hasPlain){Show-CaptureLine (' plain: '+(Format-CaptureHex ([string]$record.PlainBodyHex))) $color;Show-CaptureScriptText $record $color}
    elseif($record.RawHex){Show-CaptureLine ' plain: unavailable; see DecodeStatus/DecodeError in frames.jsonl' 'Yellow'}
    if($record.BodyHex -and $record.BodyHex -ne $record.PlainBodyHex){Show-CaptureLine (' body: '+(Format-CaptureHex ([string]$record.BodyHex))) $color}
    if($record.RawHex){Show-CaptureLine (' raw: '+(Format-CaptureHex ([string]$record.RawHex))) $color}
    if($record.Detail){Show-CaptureLine (' detail: '+[string]$record.Detail) $color}
    if($record.DecodeError){Show-CaptureLine (' decode-error: '+[string]$record.DecodeError) 'Yellow'}
    if($record.ParseError){Show-CaptureLine (' parse-error: '+[string]$record.ParseError) 'Yellow'}
    $captureWriter.Flush();$script:captureRecords++
}
function Read-CaptureAvailable{
    # Preserve partial UTF-8 and JSON until a newline arrives; bound each poll.
    $buffer=New-Object byte[] 65536
    $latin=[Text.Encoding]::GetEncoding(28591);$utf8=[Text.UTF8Encoding]::new($false,$true)
    $reads=0
    while($captureStream.Position -lt $captureStream.Length -and $reads++ -lt 16){
        $count=$captureStream.Read($buffer,0,$buffer.Length)
        if(!$count){break}
        [void]$capturePending.Append($latin.GetString($buffer,0,$count))
        $text=$capturePending.ToString();$begin=0
        while(($end=$text.IndexOf("`n",$begin)) -ge 0){
            $bytes=$latin.GetBytes($text.Substring($begin,$end-$begin).TrimEnd("`r"))
            try{$line=$utf8.GetString($bytes)}catch{Write-CaptureError ('Invalid UTF-8 at source offset '+$captureStream.Position);$line=$null}
            if($line){Write-CaptureRecord $line}
            $begin=$end+1
        }
        [void]$capturePending.Clear();[void]$capturePending.Append($text.Substring($begin))
        if($capturePending.Length -gt 8MB){throw 'An unfinished frame-log line exceeds 8 MiB; the original JSONL is retained.'}
    }
}
try{
    if($CaptureId -notmatch '^[0-9a-f]{32}$'){throw 'Invalid capture session ID.'}
    $allowedNext=Join-Path $captureRoot 'Server'
    $allowedWork=([IO.Path]::GetFullPath((Join-Path $captureRoot 'Work'))).TrimEnd('\')+'\'
    if(![string]::Equals($captureNext,$allowedNext,[StringComparison]::OrdinalIgnoreCase) -and !$captureNext.StartsWith($allowedWork,[StringComparison]::OrdinalIgnoreCase)){throw 'Capture ServerRoot must belong to this project.'}
    $captureDirectory=Join-Path $captureNext ('runtime/logs/captures/'+$CaptureId)
    $sessionPath=Join-Path $captureDirectory 'session.json'
    $session=[IO.File]::ReadAllText($sessionPath)|ConvertFrom-Json
    if($session.Id -cne $CaptureId -or ![string]::Equals([string]$session.ProjectRoot,$captureRoot,[StringComparison]::OrdinalIgnoreCase) -or ![string]::Equals([string]$session.ServerRoot,$captureNext,[StringComparison]::OrdinalIgnoreCase)){throw 'Capture receipt does not match this project.'}
    $framePath=Get-FramePath $captureNext
    if(![string]::Equals($framePath,[string]$session.FramePath,[StringComparison]::OrdinalIgnoreCase)){throw 'Frame log configuration changed after capture preparation.'}
    $captureStatus=Join-Path $captureDirectory 'status.json'
    $captureWriter=[IO.StreamWriter]::new((Join-Path $captureDirectory 'packets.log'),$true,[Text.UTF8Encoding]::new($false))
    $captureErrorWriter=[IO.StreamWriter]::new((Join-Path $captureDirectory 'viewer.log'),$true,[Text.UTF8Encoding]::new($false))
    $captureErrorWriter.WriteLine([DateTime]::UtcNow.ToString('o')+' Capture window started; raw source='+$framePath);$captureErrorWriter.Flush()
    try{$Host.UI.RawUI.WindowTitle='S9A1 明文抓包 | plain 明文包体 | raw 原始帧 | C->S / S->C'}catch{}
    Write-Host ('完整帧日志：'+$framePath) -ForegroundColor Yellow
    Write-Host ('完整显示日志：'+(Join-Path $captureDirectory 'packets.log')) -ForegroundColor Yellow
    Write-Host 'plain=OK 表示明文包体；codec 显示解压/解密方式；raw 保留完整线上帧。' -ForegroundColor Yellow
    Write-Host 'P 暂停/恢复窗口显示；Q 关闭窗口。磁盘帧记录始终继续；重复记录按 Outcome 区分。' -ForegroundColor Yellow
    $sourceDeadline=[DateTime]::UtcNow.AddSeconds(10)
    while(!(Test-Path -LiteralPath $framePath -PathType Leaf)){
        if([DateTime]::UtcNow -ge $sourceDeadline){throw 'Frame log did not appear before capture readiness deadline.'}
        Start-Sleep -Milliseconds 100
    }
    $captureStream=[IO.FileStream]::new($framePath,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    if([long]$session.StartOffset -gt $captureStream.Length){throw 'Frame log was truncated after capture preparation.'}
    [void]$captureStream.Seek([long]$session.StartOffset,[IO.SeekOrigin]::Begin)
    Save-CaptureStatus 'Ready'
    $stopPath=Join-Path $captureDirectory 'stop.request'
    $captureLastHeartbeat=[DateTime]::UtcNow
    while($true){
        Read-CaptureAvailable
        $serverAlive=$false
        try{
            $server=Get-Process -Id ([int]$session.Server.ProcessId) -ErrorAction Stop
            $serverAlive=!$server.HasExited -and $server.StartTime.ToUniversalTime().Ticks -eq [long]$session.Server.StartedUtcTicks
        }catch{$serverAlive=$false}
        if((Test-Path -LiteralPath $stopPath) -or !$serverAlive){
            if($captureStream.Position -lt $captureStream.Length){continue}
            if($capturePending.Length){Write-CaptureError ('Incomplete final JSON/UTF-8 line retained in source; bytes='+$capturePending.Length)}
            break
        }
        if([DateTime]::UtcNow -ge $captureLastHeartbeat.AddSeconds(1)){Save-CaptureStatus 'Ready';$captureLastHeartbeat=[DateTime]::UtcNow}
        if(![Console]::IsInputRedirected){
            try{
                if([Console]::KeyAvailable){
                    $captureKey=[Console]::ReadKey($true).Key
                    if($captureKey -eq 'Q'){break}
                    if($captureKey -eq 'P'){$capturePaused=!$capturePaused;Write-Host ('窗口暂停='+$capturePaused+'；磁盘记录继续。') -ForegroundColor Yellow}
                }
            }catch [InvalidOperationException]{}
        }
        Start-Sleep -Milliseconds 200
    }
    Save-CaptureStatus 'Stopped';exit 0
}catch{
    Write-CaptureError $_.Exception.Message
    if($captureStatus){try{Save-CaptureStatus 'Failed'}catch{[Console]::Error.WriteLine($_.Exception.Message)}}
    [Console]::Error.WriteLine($_.Exception.Message);exit 1
}finally{
    if($captureWriter){$captureWriter.Dispose()};if($captureErrorWriter){$captureErrorWriter.Dispose()};if($captureStream){$captureStream.Dispose()}
}
