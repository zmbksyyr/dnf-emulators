param(
 [ValidateSet('install','uninstall')][string]$Action='install',
 [string]$ClientPath='D:\DFO\115US\115US天青整合\天青整合115us\115us\client'
)
$ErrorActionPreference='Stop'
$modId='qol.avatar-equipped-marker'
$state='.launcher-mods/modkit'
$asset='ImagePacks2/z_115us_beast_controls.NPK'
$v1='1916da6fa54868880eefce5500561f647fd5882ceba7e90dcf467579ad5f3604'
$hostFix='efe1231c674e2c1b292c7d5faf6cb869fb7e7148d7cd146dcb48b68f0185b9ef'
$original='f21c6fe1a4e52a8672fa25e4b9aee10cf2c5636b3ee4ba574c1e4b8df353e0a2'
function Hash([string]$Path) {
 if(Test-Path -LiteralPath $Path -PathType Leaf){return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()}
 return ''
}
function CheckClosed {
 if(Get-Process -Name DFO -ErrorAction SilentlyContinue){throw '游戏仍在运行，请退出后重试。'}
}
$snapshot=$null
$mutated=$false
$locked=$false
try {
 $ClientPath=[IO.Path]::GetFullPath($ClientPath)
 if(!(Test-Path -LiteralPath (Join-Path $ClientPath 'DFO.exe'))){throw '没有找到客户端 DFO.exe。'}
 $mutex=New-Object Threading.Mutex($false,'Local\115US-Beast-Candidate-Install')
 $locked=$mutex.WaitOne(0)
 if(!$locked){throw '另一个神兽安装操作正在运行。'}
 CheckClosed
 $tool=Join-Path $PSScriptRoot 'tools/modkit.exe'
 $package=Join-Path $PSScriptRoot 'beast-native-ui.mod.zip'
 $registry=Join-Path $ClientPath "$state/registry.json"
 $repair=$false
 $record=$null
 if(Test-Path -LiteralPath $registry){
  $reg=Get-Content -Raw -Encoding UTF8 -LiteralPath $registry | ConvertFrom-Json
  $record=@($reg.mods | Where-Object {$_.id -eq $modId})
  if($record.Count -gt 1){throw '存在重复安装记录，停止处理。'}
  if($record.Count -eq 1){$record=$record[0]}else{$record=$null}
 }
 if($record){
  foreach($entry in $record.entries){
   if($entry.target -notin @('dinput8.dll',$asset)){throw '旧记录包含本修复未识别的文件，停止处理。'}
   $actual=Hash (Join-Path $ClientPath $entry.target)
   if($entry.target -eq 'dinput8.dll' -and $Action -eq 'install' -and
      $record.version -eq '1.1.2-beast-native-ui-candidate' -and
      $entry.installedSHA256 -eq $v1 -and $actual -eq $hostFix -and
      $entry.originalSHA256 -eq $original){$repair=$true}
   elseif($actual -ne $entry.installedSHA256 -and
          !($entry.target -eq $asset -and !$actual)){
    throw ('文件与记录不符，未修改任何文件：'+$entry.target+'；实际SHA256='+$actual)
   }
   if($entry.target -eq 'dinput8.dll'){
    if($entry.backup -ne "backups/$modId/dinput8.dll"){throw '备份路径异常。'}
    if((Hash (Join-Path $ClientPath "$state/$($entry.backup)")) -ne $entry.originalSHA256){throw '原始备份校验失败。'}
   }
  }
 }
 if($repair -and (Hash (Join-Path $PSScriptRoot 'repair/v1-dinput8.bin')) -ne $v1){throw '升级桥接文件校验失败。'}
 if($Action -eq 'install'){
  & $tool verify --mod $package
  if($LASTEXITCODE -ne 0){throw '候选包校验失败，未修改客户端。'}
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip=[IO.Compression.ZipFile]::OpenRead($package)
  try{
   $reader=New-Object IO.StreamReader($zip.GetEntry('mod.json').Open())
   try{$manifest=$reader.ReadToEnd() | ConvertFrom-Json}finally{$reader.Dispose()}
  }finally{$zip.Dispose()}
  if($manifest.id -ne $modId -or $manifest.version -ne '1.1.4-beast-host-merged-candidate' -or
     @($manifest.layers.client.ops | Where-Object {$_.target -eq 'dinput8.dll' -and $_.sha256 -eq 'efc82ed6727917d51f0833ebb462154b89cd1b81f4eb6997573e695b38d2aa2b'}).Count -ne 1){
   throw '此恢复入口只适用于已核对的神兽与宿主合并v3包，未修改客户端。'
  }
 }
 # Snapshot every file that this mod operation can modify, including absent files.
 $backupRoot='D:\DFO\115US\temp'
 $snapshot=Join-Path $backupRoot ('backups_'+(Get-Date -Format yyyyMMdd_HHmmss)+'_beast_'+[Guid]::NewGuid().ToString('N').Substring(0,8))
 New-Item -ItemType Directory -Path $snapshot | Out-Null
 $targets=@('dinput8.dll',$asset,"$state/registry.json","$state/audit.jsonl","$state/backups/$modId/dinput8.dll")
 $saved=@()
 foreach($relative in $targets){
  $path=Join-Path $ClientPath $relative
  $exists=Test-Path -LiteralPath $path -PathType Leaf
  $saved+=@{path=$relative;exists=$exists;sha256=(Hash $path)}
  if($exists){
   $dest=Join-Path $snapshot $relative
   New-Item -ItemType Directory -Force (Split-Path -Parent $dest) | Out-Null
   Copy-Item -LiteralPath $path -Destination $dest
   if((Hash $dest) -ne (Hash $path)){throw '备份校验失败，未修改客户端。'}
  }
 }
 @{client=$ClientPath;files=$saved;action=$Action;repairKnownHostUpdate=$repair} | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 (Join-Path $snapshot 'snapshot.json')
 CheckClosed
 foreach($item in $saved){if((Hash (Join-Path $ClientPath $item.path)) -ne $item.sha256){throw '备份期间文件发生变化，未修改客户端。'}}
 $mutated=$true
 if($repair){
  Write-Host '已备份已知宿主修复版本，恢复旧mod登记基线后升级到包含宿主修复的组合版本。'
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'repair/v1-dinput8.bin') -Destination (Join-Path $ClientPath 'dinput8.dll')
 }
 $launcherRoot=Split-Path -Parent $ClientPath
 if($Action -eq 'install'){
  & $tool install --client $ClientPath --mod $package --root $launcherRoot
 }else{
  & $tool uninstall --client $ClientPath --id $modId --root $launcherRoot
 }
 if($LASTEXITCODE -ne 0){throw 'modkit操作失败，详见上方原始错误。'}
 if($Action -eq 'install'){
  $newReg=Get-Content -Raw -Encoding UTF8 -LiteralPath $registry | ConvertFrom-Json
  $newRecord=@($newReg.mods | Where-Object {$_.id -eq $modId})
  if($newRecord.Count -ne 1 -or $newRecord[0].version -ne $manifest.version){throw '安装记录校验失败。'}
  foreach($op in $manifest.layers.client.ops){
   if((Hash (Join-Path $ClientPath $op.target)) -ne $op.sha256){throw ('安装结果校验失败：'+$op.target)}
   $e=@($newRecord[0].entries | Where-Object {$_.target -eq $op.target})
   if($e.Count -ne 1 -or $e[0].installedSHA256 -ne $op.sha256){throw '安装摘要与记录不一致。'}
  }
 }
 $mutated=$false
 'complete' | Set-Content -Encoding UTF8 (Join-Path $snapshot 'result.txt')
 Write-Host ('操作完成；备份：'+$snapshot)
 Write-Host '请手动进入游戏验证按钮图片、脱下任一龙袍后的资格及中文插件加载。'
}catch{
 $failure=$_
 if($mutated){
  try{
   CheckClosed
   foreach($item in $saved){
    $path=Join-Path $ClientPath $item.path
    if((Hash $path) -eq $item.sha256){continue}
    if($item.exists){
     New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
     Copy-Item -LiteralPath (Join-Path $snapshot $item.path) -Destination $path
    }elseif(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path}
    if((Hash $path) -ne $item.sha256){throw ('回退校验失败：'+$item.path)}
   }
   Write-Host '本次操作未完成，已恢复操作前文件和安装记录。'
  }catch{Write-Host ('自动回退未完成，请保留备份：'+$snapshot+'；'+$_) -ForegroundColor Red}
 }
 Write-Host $failure -ForegroundColor Red
 exit 1
}finally{
 if($locked){$mutex.ReleaseMutex()}
 if($mutex){$mutex.Dispose()}
}
