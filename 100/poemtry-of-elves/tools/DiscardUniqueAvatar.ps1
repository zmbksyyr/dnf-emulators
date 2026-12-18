param([int]$CharacterId,[switch]$ListOnly,[switch]$Window)
$ErrorActionPreference='Stop'
$path=(Resolve-Path (Join-Path $PSScriptRoot '../state/store.json')).Path.ToUpperInvariant()
$sha=[Security.Cryptography.SHA256]::Create()
$name='DNF100-GM-'+([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-','').Substring(0,24))
$sha.Dispose()
function Invoke-AvatarRequest($operation,$payload){
$msg=@{operation=$operation;payload=$payload}|ConvertTo-Json -Compress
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
    return $reply.data
} finally {$pipe.Dispose()}
}
if($Window){
    Add-Type -AssemblyName Microsoft.VisualBasic
    $who=Invoke-AvatarRequest 'characters' @{} | Where-Object {!$_.online} |
        Select-Object @{n='角色名';e={$_.name}},@{n='等级';e={$_.level}},@{n='角色编号';e={$_.characterId}} |
        Out-GridView -Title '选择已下线角色，在线角色不会列出' -OutputMode Single
    if(!$who){return}
    $CharacterId=$who.角色编号
}
if($CharacterId -le 0){throw '请指定角色编号'}
$info=Invoke-AvatarRequest 'unique-avatar-info' @{characterId=$CharacterId}
if($ListOnly -or !$Window){
    Write-Host "角色 $($info.name) $CharacterId"
    $info.bag|Format-Table slot,itemId,name,ability,purchasedAt
}
if($ListOnly){return}
if(!$info.bag){Write-Host '背包内没有可列出的神器装扮';return}
if($Window){
    $selected=$info.bag | Select-Object @{n='背包槽位';e={$_.slot}},@{n='装扮名称';e={$_.name}},@{n='物品编号';e={$_.itemId}},@{n='属性';e={$_.ability}},@{n='获得时间戳';e={$_.purchasedAt}} |
        Out-GridView -Title "$($info.name) · 选择一件背包装扮，下一步确认" -OutputMode Single
    if(!$selected){return}
    $choice=[string]$selected.背包槽位
}else{$choice=Read-Host '要永久丢弃的背包槽位（回车取消）'}
if($choice -notmatch '^\d+$'){return}
$rows=@($info.bag|Where-Object slot -eq ([int]$choice))
if($rows.Count -ne 1){throw '槽位无效'}
$item=$rows[0]
$confirm="丢弃 $choice"
$message="永久丢弃 $($info.name) 背包第 $choice 槽的 $($item.name)（编号 $($item.itemId)）。无法撤销。输入「$confirm」确认。"
$answer=if($Window){[Microsoft.VisualBasic.Interaction]::InputBox($message,'确认丢弃一件神器装扮','')}else{Read-Host $message}
if($answer -cne $confirm){return}
$result=Invoke-AvatarRequest 'unique-avatar-discard' @{characterId=$CharacterId;slot=[int]$choice;item=$item.itemId;purchasedAt=$item.purchasedAt}
Write-Host "已丢弃 $($result.name) 的 $($item.name)，槽位 $choice"
