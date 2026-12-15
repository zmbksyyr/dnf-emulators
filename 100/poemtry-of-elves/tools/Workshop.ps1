param(
 [Parameter(Mandatory=$true)][int]$CharacterId,
 [ValidateSet('workshop','guild')][string]$Module='workshop',
 [string]$Action='info',[int]$Item=0,[int]$Quantity=1,
 [int]$GuildId=0,[int]$Target=-1,[int]$Source=-1,[int]$List=0,
 [string]$Text='',[int]$Amount=0
)
$ErrorActionPreference='Stop'
$path=(Resolve-Path (Join-Path $PSScriptRoot '../state/store.json')).Path.ToUpperInvariant()
$sha=[Security.Cryptography.SHA256]::Create()
$name='DNF100-GM-'+([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-','').Substring(0,24))
$sha.Dispose()
$msg=@{operation=$Module;payload=@{characterId=$CharacterId;action=$Action;item=$Item;quantity=$Quantity;guildId=$GuildId;target=$Target;source=$Source;list=$List;text=$Text;amount=$Amount}}|ConvertTo-Json -Compress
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
    $reply.data|ConvertTo-Json -Depth 12
} finally {$pipe.Dispose()}
