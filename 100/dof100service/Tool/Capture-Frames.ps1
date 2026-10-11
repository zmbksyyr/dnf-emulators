[CmdletBinding()]
param([ValidateSet('Menu','Start','Snapshot','Network','Watch')][string]$Mode='Menu',
    [string]$Root='', [string]$ServerRoot='', [string]$CaptureId='',
    [ValidateRange(0,256)][int]$Interface=0,[ValidateRange(1,3600)][int]$Seconds=60)
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot=[IO.Path]::GetFullPath($Root);$taskNext=Join-Path $taskRoot 'Server/Next'
. (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
try {
    if($Mode -eq 'Watch') {
        & (Join-Path $PSScriptRoot 'Capture-Console.ps1') -Root $taskRoot -ServerRoot $ServerRoot -CaptureId $CaptureId
        exit $LASTEXITCODE
    }
    if($Mode -eq 'Menu') {
        Write-Host '1 Start server with full application-frame logging'
        Write-Host '2 Snapshot complete frame-log records from this runtime'
        Write-Host '3 Optional TShark network capture (Npcap/interface required)'
        switch(Read-Host 'Choose1/2/3') {1 {$Mode='Start'} 2 {$Mode='Snapshot'} 3 {$Mode='Network'} default {throw 'Choose1/2/3'}}
    }
    if($Mode -eq 'Start') {& (Join-Path $taskRoot 'Tool/Commands/START_SERVER.bat');exit $LASTEXITCODE}
    $taskOutput=Join-Path $taskNext ('runtime/diagnostics/capture-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
    [IO.Directory]::CreateDirectory($taskOutput)|Out-Null
    if($Mode -eq 'Network') {
        $taskCommand=Get-Command tshark -ErrorAction SilentlyContinue
        $taskTshark=if($taskCommand){$taskCommand.Source}else{Join-Path ${env:ProgramFiles} 'Wireshark/tshark.exe'}
        if(!(Test-Path -LiteralPath $taskTshark -PathType Leaf)){throw 'TShark is not installed; application-frame capture remains available without it'}
        if($Interface -eq 0){& $taskTshark -D;if($LASTEXITCODE -ne 0){throw 'Cannot list capture interfaces'};$Interface=[int](Read-Host 'Interface number (select loopback for local client)')}
        if($Interface -lt 1 -or $Interface -gt 256){throw 'Invalid interface'}
        $taskChannel=[int](Get-RuntimeValue $taskNext 'Server' 'ChannelPort');$taskGame=[int](Get-RuntimeValue $taskNext 'Server' 'GamePort')
        $taskCapture=Join-Path $taskOutput 'network.pcapng'
        & $taskTshark -i $Interface -f "tcp port $taskChannel or tcp port $taskGame" -a "duration:$Seconds" -w $taskCapture
        if($LASTEXITCODE -ne 0){throw 'Network capture failed; check Npcap and capture permission'}
        Write-Host "Private network capture: $taskCapture";exit 0
    }
    $taskFrame=Get-FramePath $taskNext
    $taskFiles=@();$taskTotal=0;$taskRaw=0;$taskIncomplete=0
    # Read complete retained files without changing the existing diagnostic writer.
    $taskInputs=@(Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($taskFrame)) -File | Where-Object {
        $_.Name -eq [IO.Path]::GetFileName($taskFrame) -or $_.Name -match ('^'+[Regex]::Escape([IO.Path]::GetFileName($taskFrame))+'\.\d+$')
    } | Sort-Object @{Expression={if($_.Name -eq [IO.Path]::GetFileName($taskFrame)){0}else{[int]($_.Name.Split('.')[-1])}};Descending=$true})
    if(!$taskInputs){throw 'No frame logs yet; start with Tool/Commands/START_SERVER.bat, reproduce the action, then snapshot'}
    foreach($taskInput in $taskInputs) {
        $taskTarget=Join-Path $taskOutput ($taskInput.Name+'.snapshot.jsonl')
        $taskStream=[IO.File]::Open($taskInput.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
        $taskEndsWithNewline=$true
        if($taskStream.Length -gt 0){[void]$taskStream.Seek(-1,[IO.SeekOrigin]::End);$taskEndsWithNewline=$taskStream.ReadByte() -eq 10;[void]$taskStream.Seek(0,[IO.SeekOrigin]::Begin)}
        $taskReader=[IO.StreamReader]::new($taskStream,[Text.UTF8Encoding]::new($false,$true))
        $taskWriter=[IO.StreamWriter]::new($taskTarget,$false,[Text.UTF8Encoding]::new($false));$taskWriter.NewLine="`n"
        $taskCount=0
        try {
            while($null -ne ($taskLine=$taskReader.ReadLine())) {
                if(!$taskLine){continue}
                try{$taskRecord=$taskLine|ConvertFrom-Json}
                catch{if($taskReader.EndOfStream -and !$taskEndsWithNewline){$taskIncomplete++;break};throw 'Invalid complete JSON record in frame log'}
                if(!$taskRecord.PSObject.Properties['Outcome'] -or !$taskRecord.PSObject.Properties['Length']){throw 'File is not a frame diagnostic log'}
                $taskWriter.WriteLine($taskLine);$taskCount++;$taskTotal++
                if($taskRecord.RawHex){$taskRaw++}
            }
        }finally{$taskWriter.Dispose();$taskReader.Dispose()}
        $taskFiles+=@{Name=[IO.Path]::GetFileName($taskTarget);Records=$taskCount;SHA256=(Get-FileHash -LiteralPath $taskTarget -Algorithm SHA256).Hash}
    }
    if($taskTotal -eq 0){throw 'No complete frame records found'}
    $taskManifest=@{Schema=1;CreatedUtc=[DateTime]::UtcNow.ToString('o');Scope='Complete retained application-log lines; RawHex unchanged; newline normalized; no IP/TCP headers';
        Records=$taskTotal;RawRecords=$taskRaw;DroppedPartialTailLines=$taskIncomplete;Files=$taskFiles;Private=$true;ClientUI='NOT_OBSERVED'}
    [IO.File]::WriteAllText((Join-Path $taskOutput 'manifest.json'),($taskManifest|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    Write-Host "Private application-frame snapshot: $taskOutput; records=$taskTotal raw=$taskRaw"
    if($taskRaw -eq 0){Write-Host 'Metadata only: restart normally with Tool/Commands/START_SERVER.bat to record full RawHex'}
    exit 0
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
