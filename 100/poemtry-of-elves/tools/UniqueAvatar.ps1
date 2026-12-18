param(
    [Parameter(Mandatory=$true)][int]$CharacterId,
    [int]$Slot=-1,
    [long]$Item=0
)
$ErrorActionPreference='Stop'
$path=(Resolve-Path (Join-Path $PSScriptRoot '../state/store.json')).Path.ToUpperInvariant()
$sha=[Security.Cryptography.SHA256]::Create()
$name='DNF100-GM-'+([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-','').Substring(0,24))
$sha.Dispose()
$op='unique-avatar-info'
if($Slot -ge 0 -or $Item -ne 0){
    if($Slot -lt 0 -or $Item -le 0){throw 'Specify both -Slot and -Item to exchange one ticket.'}
    $op='unique-avatar-exchange'
}
$msg=@{operation=$op;payload=@{characterId=$CharacterId;slot=$Slot;item=$Item}}|ConvertTo-Json -Compress
$pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$name,[IO.Pipes.PipeDirection]::InOut)
try{
    $pipe.Connect(3000)
    $body=[Text.Encoding]::UTF8.GetBytes($msg)
    $writer=[IO.BinaryWriter]::new($pipe)
    $writer.Write([int]$body.Length)
    $writer.Write($body)
    $writer.Flush()
    $reader=[IO.BinaryReader]::new($pipe)
    $length=$reader.ReadInt32()
    if($length -lt 1 -or $length -gt 8388608){throw 'Invalid GM reply'}
    $reply=[Text.Encoding]::UTF8.GetString($reader.ReadBytes($length))|ConvertFrom-Json
    if(!$reply.success){throw $reply.error}
    $reply.data|Select-Object name,pieces,effect,tickets
    $reply.data.bag|Format-Table slot,itemId,name,ability,other
} finally {$pipe.Dispose()}
