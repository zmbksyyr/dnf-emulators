[CmdletBinding()]
param(
    [string]$Probe='D:\x\tools\probe100-dun\out\probe100.exe',
    [string]$HostName='127.0.0.1',
    [int]$Port=10019,
    [string]$OutDir='',
    [string]$Baseline='D:\x\captures\relay-replay-1\raw.jsonl',
    [switch]$Full
)
$ErrorActionPreference='Stop'
if(!(Test-Path -LiteralPath $Probe)){throw "Missing replay probe: $Probe"}
if(!(Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue)){throw "No listener on port $Port; start the server first."}
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss'
if(!$OutDir){$OutDir=Join-Path $env:TEMP ("golden-replay-"+$stamp)}
if(Test-Path -LiteralPath $OutDir){Remove-Item -LiteralPath $OutDir -Recurse -Force}
$mode=if($Full){'fullsweep'}else{'replay'}
& $Probe $mode $HostName $Port $OutDir 2>&1 | ForEach-Object { Write-Host $_ }
$raw=Join-Path $OutDir 'raw.jsonl'
if(!(Test-Path -LiteralPath $raw)){throw "Replay produced no capture: $raw"}
function Read-Frames([string]$Path){
    $rows=@()
    foreach($line in [IO.File]::ReadLines($Path)){
        if([string]::IsNullOrWhiteSpace($line)){continue}
        try{$o=$line|ConvertFrom-Json}catch{continue}
        $rows+=[pscustomobject]@{Dir=$o.dir;Class=[int]$o.cls;Op=[int]$o.op;Len=[int]$o.len}
    }
    return $rows
}
$actual=Read-Frames $raw
Write-Host ("Captured {0} frames -> {1}" -f $actual.Count,$raw)
$s2c=$actual | Where-Object {$_.Dir -eq 's2c'}
Write-Host ("Server replies: {0}" -f $s2c.Count)
$s2c | ForEach-Object { Write-Host ("  s2c {0}/{1} {2}" -f $_.Class,$_.Op,$_.Len) }
if($Baseline -and (Test-Path -LiteralPath $Baseline)){
    $expected=(Read-Frames $Baseline) | Where-Object {$_.Dir -eq 's2c'}
    $missing=@()
    foreach($e in $expected){
        if(-not ($s2c | Where-Object {$_.Class -eq $e.Class -and $_.Op -eq $e.Op})){ $missing+=("{0}/{1}" -f $e.Class,$e.Op) }
    }
    if($missing.Count -gt 0){
        Write-Host ("MISSING replies vs baseline: {0}" -f (($missing | Select-Object -Unique) -join ', ')) -ForegroundColor Yellow
    } else { Write-Host 'All baseline reply opcodes present.' -ForegroundColor Green }
}
exit 0