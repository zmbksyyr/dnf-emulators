param([switch]$Check)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$store=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\state\store.json')).ToUpperInvariant()
$sha=[Security.Cryptography.SHA256]::Create()
$hash=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($store))).Replace('-','')
$script:pipeName='DNF100-GM-'+$hash.Substring(0,24)
function Read-Exact($reader,[int]$count) {
 $data=$reader.ReadBytes($count)
 if($data.Length -ne $count){throw '服务端连接中断'}
 return ,$data
}
function Invoke-Gm([string]$operation,$payload) {
 $pipe=New-Object IO.Pipes.NamedPipeClientStream('.', $script:pipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::None)
 try {
  $pipe.Connect(2000)
  $reader=New-Object IO.BinaryReader($pipe)
  $writer=New-Object IO.BinaryWriter($pipe)
  $bytes=[Text.Encoding]::UTF8.GetBytes((@{operation=$operation;payload=$payload}|ConvertTo-Json -Compress))
  $writer.Write([int]$bytes.Length);$writer.Write($bytes);$writer.Flush()
  $length=$reader.ReadInt32()
  if($length -le 0 -or $length -gt 8388608){throw '回复长度无效'}
  $reply=[Text.Encoding]::UTF8.GetString((Read-Exact $reader $length))|ConvertFrom-Json
  if(!$reply.success){throw $reply.error}
  return $reply.data
 } catch [TimeoutException] {throw '连接不到本机服务端，请检查 服务端 是否已启动。'}
 finally {$pipe.Dispose()}
}
if($Check){
 $online=@(Invoke-Gm 'characters' @{} | Where-Object {$_.online})
 Write-Output "服务端连接正常，在线角色 $($online.Count) 个。"
 $online | Select-Object characterId,name,level
 return
}
$form=New-Object Windows.Forms.Form
$form.Text='副本流程测试'
$form.Font=New-Object Drawing.Font('Microsoft YaHei UI',9)
$form.ClientSize=New-Object Drawing.Size(520,644)
$form.StartPosition='CenterScreen';$form.FormBorderStyle='FixedDialog';$form.MaximizeBox=$false
function New-TestControl($parent,$kind,$caption,$x,$y,$w,$h){
 $control=New-Object "Windows.Forms.$kind"
 $control.Text=$caption
 $control.SetBounds($x,$y,$w,$h)
 $parent.Controls.Add($control)
 return $control
}
$combo=New-TestControl $form ComboBox '' 16 18 368 30
$combo.DropDownStyle='DropDownList'
$refresh=New-TestControl $form Button '刷新角色' 394 14 110 32
$panel=New-TestControl $form GroupBox '个人测试  ·  仅对选中角色的副本生效' 16 60 488 155
$protect=New-TestControl $panel CheckBox '生存保护  ·  高血量、自动复活' 16 25 300 30
$reset=New-TestControl $panel Button '关闭个人' 361 24 110 32
$boost=New-TestControl $panel CheckBox '超级增伤' 16 61 110 30
$null=New-TestControl $panel Label '基础力量、智力 ×' 142 67 126 24
$power=New-TestControl $panel ComboBox '' 270 63 90 28
$power.DropDownStyle='DropDownList'
$power.Items.AddRange(@('10','50','100','200'));$power.SelectedIndex=2
$null=New-TestControl $panel Label '仍可能受到伤害。力智加成受穿戴装备限制，实际伤害因技能而异。' 16 101 465 22
$null=New-TestControl $panel Label '换角色或断线后重置。关闭工具会保留本次登录的设置。' 16 124 465 22
$null=New-TestControl $form Label '小队操作  ·  等所有队员加载完当前房间再点击' 16 447 490 24
$clear=New-TestControl $form Button '一键清当前房间' 16 474 306 44
$skip=New-TestControl $form Button '跳过魔力炮' 334 474 170 44
$status=New-TestControl $form Label '' 16 582 488 55
$wave=New-TestControl $form Button '炮房清小怪' 16 525 156 40
$null=New-TestControl $form Label '范围技能键' 183 535 83 25
$waveKey=New-TestControl $form ComboBox '' 268 532 66 27
$waveKey.DropDownStyle='DropDownList'
foreach($k in 'ASDFGHQWERTY'.ToCharArray()){[void]$waveKey.Items.Add([string]$k)}
$null=New-TestControl $form Label '临时增伤 4 秒，保留机关' 343 536 167 26
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class CannonWindow {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
}
"@
$wave.Add_Click({
 if($combo.SelectedIndex -lt 0){$status.Text='请选择角色。';return}
 if($waveKey.SelectedIndex -lt 0){$status.Text='选择已装备且冷却完成的范围技能键，关闭游戏聊天框后再点击。';return}
 $wave.Enabled=$false
 try{
  $id=[int]$script:characters[$combo.SelectedIndex].characterId
  $r=Invoke-Gm 'test-cannon-wave' @{charId=$id;boost=$false;token=''}
  if($r.charId -ne $id -or !$r.port){throw '无法识别本机角色连接。'}
  $tcp=@(Get-NetTCPConnection -State Established -LocalPort $r.port -RemotePort $r.gamePort -ErrorAction SilentlyContinue | Where-Object {$_.LocalAddress -eq $r.host})
  if($tcp.Count -ne 1){throw '请在游戏所在电脑使用，未找到该角色的唯一连接。'}
  $game=Get-Process -Id $tcp[0].OwningProcess
  $hwnd=$game.MainWindowHandle
  if($game.ProcessName -ne 'DNF' -or $hwnd -eq [IntPtr]::Zero){throw '未找到对应的 DNF 窗口，请先恢复游戏窗口。'}
  $null=[CannonWindow]::SetForegroundWindow($hwnd)
  Start-Sleep -Milliseconds 160
  if([CannonWindow]::GetForegroundWindow() -ne $hwnd){throw '无法切换到指定游戏窗口，未发送技能。'}
  $null=Invoke-Gm 'test-cannon-wave' @{charId=$id;boost=$true;token=$r.token}
  Start-Sleep -Milliseconds 230
  if($game.HasExited -or [CannonWindow]::GetForegroundWindow() -ne $hwnd){throw '焦点已改变，未发送技能。'}
  $key=[string]$waveKey.SelectedItem
  [Windows.Forms.SendKeys]::SendWait($key.ToLowerInvariant())
  $status.Text="已按 $key，增伤 4 秒。能量由小怪正常死亡产生，请看炮房蓄力条。"
 }catch{$status.Text=$_.Exception.Message}
 finally{$wave.Enabled=$true}
})
$status.ForeColor=[Drawing.Color]::MidnightBlue
$panel.Enabled=$false
$raidPanel=New-TestControl $form GroupBox '攻坚队  ·  开团后设置，仅本次攻坚有效' 16 223 488 212
$fill=New-TestControl $raidPanel CheckBox '模拟队伍补位' 16 23 142 27
$raidHint=New-TestControl $raidPanel Label '未开启' 156 28 207 24
$formation=New-TestControl $raidPanel Label '' 16 56 461 24
$syncMap=New-TestControl $raidPanel Button '同步攻坚图' 363 20 109 31
$syncMap.Enabled=$false
$raidStatus=New-TestControl $raidPanel Label '请选择在线角色。' 16 87 460 119
$raidStatus.ForeColor=[Drawing.Color]::MidnightBlue
$fill.Enabled=$false
$script:raidInstance=''
$doorButtons=@()
foreach($n in 1..4){
 $btn=New-TestControl $raidPanel Button "击杀 $n 号" (16+116*($n-1)) 143 109 56
 $btn.Tag=$n
 $btn.Visible=$false
 $btn.Add_Click({param($sender,$eventArgs) Sync-TestRaid -Door ([int]$sender.Tag)})
 $doorButtons+=$btn
}
function Sync-TestRaid([switch]$Apply,[switch]$Sync,[int]$Door=0){

 if($combo.SelectedIndex -lt 0){
  $fill.Enabled=$false;$fill.Checked=$false;$script:raidInstance=''
  $syncMap.Enabled=$false;$formation.Text='';$raidHint.Text='未连接';$raidHint.ForeColor=[Drawing.Color]::DimGray
  foreach($btn in $doorButtons){$btn.Visible=$false};$raidStatus.Height=119
  $raidStatus.Text='请选择在线角色。';return
 }
 $c=$script:characters[$combo.SelectedIndex]
 $id=[int]$c.characterId
 try{
  if($Door){
   $res=Invoke-Gm 'test-raid-door' @{charId=$id;instance=$script:raidInstance;door=$Door}
   $status.Text="已提交 $Door 号门击杀。四门按序完成后统一结算。"
  }elseif($Sync){
   $res=Invoke-Gm 'test-raid-sync' @{charId=$id;instance=$script:raidInstance}
   $status.Text='已向本团在线角色重发攻坚队名单、计时和地图。'
  }elseif($Apply){
   $res=Invoke-Gm 'test-raid-set' @{charId=$id;instance=$script:raidInstance;enabled=[bool]$fill.Checked}
  }else{$res=Invoke-Gm 'test-raid-get' @{charId=$id}}
  if($res.charId -ne $id -or $null -eq $res.enabled){throw '请刷新攻坚队状态。'}
  $script:raidInstance=[string]$res.instance
  $fill.Enabled=[bool]$res.available
  $fill.Checked=[bool]$res.enabled
  $syncMap.Enabled=($script:raidInstance -ne '')
  if($fill.Checked){
   $raidHint.Text="已开启  ·  模拟 $($res.simulated) 人"
   $raidHint.ForeColor=[Drawing.Color]::DarkGreen
   $formation.Text="$($res.capacity)/$($res.capacity) 人    $($res.formation)"
  }else{
   $raidHint.Text=if($syncMap.Enabled){'未开启'}else{'未开团'}
   $raidHint.ForeColor=[Drawing.Color]::DimGray
   $formation.Text='勾选后补满攻坚队名单，真人负责本队机制。'
  }
  $raidStatus.Text=[string]$res.status
  if(@($res.doors).Count -eq 4){
   $raidStatus.Height=54
   foreach($item in $res.doors){
    $btn=$doorButtons[([int]$item.number-1)]
    $btn.Visible=$true
    $btn.Enabled=[bool]$item.canKill
    $label=if($item.done){'已完成'}elseif($item.mine){'本队清房'}elseif($item.occupied){'真人队'}else{"击杀 $($item.number) 号"}
    $btn.Text="$label`n$($item.number)号门 · $($item.balls)球"
    $btn.BackColor=if($item.done){[Drawing.Color]::Honeydew}elseif($item.next){[Drawing.Color]::Gold}else{[Drawing.Color]::WhiteSmoke}
   }
  }else{
   foreach($btn in $doorButtons){$btn.Visible=$false}
   $raidStatus.Height=119
  }
  if(!$res.doors -and $res.assisted){$raidStatus.Text+="`n已代打 " +(($res.assisted | ForEach-Object { '{0:000}' -f ([int]$_ % 1000) }) -join '、')}
  if($Apply){$status.Text=if($fill.Checked){'本次攻坚已开启补位。'}else{'本次攻坚已关闭补位。'}}
 }catch{
  $fill.Enabled=$false;$fill.Checked=$false;$script:raidInstance=''
  $syncMap.Enabled=$false;$formation.Text='';$raidHint.Text='未连接';$raidHint.ForeColor=[Drawing.Color]::DimGray
  if($Door){$status.Text=$_.Exception.Message;Sync-TestRaid;return}
  foreach($btn in $doorButtons){$btn.Visible=$false}
  $raidStatus.Height=119
  $raidStatus.Text=$_.Exception.Message
  if($Apply){$status.Text=$_.Exception.Message}
 }
}
$fill.Add_Click({Sync-TestRaid -Apply})
$syncMap.Add_Click({Sync-TestRaid -Sync})
$poll=New-Object Windows.Forms.Timer
$poll.Interval=2500
$poll.Add_Tick({if($combo.SelectedIndex -ge 0){Sync-TestRaid}})
$form.Add_FormClosed({$poll.Stop();$poll.Dispose()})

function Sync-TestCombat([switch]$Apply){
 $panel.Enabled=$false
 if($combo.SelectedIndex -lt 0){return}
 $hero=$script:characters[$combo.SelectedIndex]
 $request=@{charId=[int]$hero.characterId}
 try{
  if($Apply){
   $request.protect=[bool]$protect.Checked
   $request.power=if($boost.Checked){[int]$power.SelectedItem}else{1}
   $result=Invoke-Gm 'test-combat-set' $request
  }else{
   $result=Invoke-Gm 'test-combat-get' $request
  }
  if($result.charId -ne $hero.characterId -or $null -eq $result.protect -or $result.power -notin @(1,10,50,100,200)){throw '状态异常，请刷新角色。'}
  $protect.Checked=[bool]$result.protect
  $boost.Checked=$result.power -gt 1
  if($boost.Checked){$power.SelectedItem=[string]$result.power}
  elseif(!$Apply){$power.SelectedIndex=2}
  $message=if(!$protect.Checked -and !$boost.Checked){'个人测试已关闭'}
           elseif($result.active){'已向副本下发属性'}
           else{'已设置，下次进图生效'}
  $status.Text="$($hero.name)  ·  $message"
  $panel.Enabled=$true
 }catch{
  $reason=$_.Exception.Message
  if($Apply){Sync-TestCombat}
  else{$protect.Checked=$false;$boost.Checked=$false}
  $status.Text="$($hero.name)  ·  $reason"
 }
}
$combo.Add_SelectedIndexChanged({Sync-TestCombat;Sync-TestRaid})
$protect.Add_Click({Sync-TestCombat -Apply})
$boost.Add_Click({Sync-TestCombat -Apply})
$power.Add_SelectionChangeCommitted({if($boost.Checked){Sync-TestCombat -Apply}})
$reset.Add_Click({$protect.Checked=$false;$boost.Checked=$false;Sync-TestCombat -Apply})
$refresh.Add_Click({
 try{
  $old=if($combo.SelectedIndex -ge 0){$script:characters[$combo.SelectedIndex].characterId}
  $panel.Enabled=$false;$protect.Checked=$false;$boost.Checked=$false
  $combo.Items.Clear();Sync-TestRaid
  $script:characters=@(Invoke-Gm 'characters' @{} | Where-Object {$_.online})
  $pick=0
  foreach($c in $script:characters){
   if($old -eq $c.characterId){$pick=$combo.Items.Count}
   [void]$combo.Items.Add("$($c.name)  Lv.$($c.level)  ID:$($c.characterId)")
  }
  if($combo.Items.Count -gt 0){$combo.SelectedIndex=$pick}else{$status.Text='没有在线角色，请先进入游戏。'}
 }catch{$status.Text=$_.Exception.Message}
})
$skip.Add_Click({
 if($combo.SelectedIndex -lt 0){$status.Text='请先选择在线角色。';return}
 try {
  $c=$script:characters[$combo.SelectedIndex]
  $r=Invoke-Gm 'test-skip-sirocco-cannon' @{charId=[int]$c.characterId}
  $status.Text="已跳过魔力炮，$($r.members) 人进入房间 $($r.mapId)，未发放击杀奖励。"
 }catch{$status.Text=$_.Exception.Message}
})
$clear.Add_Click({
 if($combo.SelectedIndex -lt 0){$status.Text='请先刷新并选择在线角色。';return}
 $clear.Enabled=$false;$refresh.Enabled=$false
 try {
  $c=$script:characters[$combo.SelectedIndex]
  $r=Invoke-Gm 'test-clear-room-now' @{charId=[int]$c.characterId}
  if($r.door){$status.Text='本队已提交击杀。四门按序完成后统一结算。';Sync-TestRaid;return}
  $status.Text="角色：$($c.name)，已同步 $($r.members) 人，确认击杀 $($r.killed) 个，房间 $($r.mapId)。"
 }catch{$status.Text=$_.Exception.Message}
 finally{$clear.Enabled=$true;$refresh.Enabled=$true}
})
$form.Add_Shown({$refresh.PerformClick();$poll.Start()})
[void]$form.ShowDialog()
