[CmdletBinding()]
param([ValidateSet('Menu','Build','Test','Start','Stop','Client','Capture','Check','Publish','Docs','Config')][string]$Action='Menu')
$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
function Invoke-Choice([string]$Choice) {
    $taskNames=@{Build='BUILD.bat';Test='TEST.bat';Stop='STOP_SERVER.bat';Capture='CAPTURE.bat';Check='CHECK.bat';Publish='PUBLISH.bat';Config='INIT_CONFIG.bat'}
    if($Choice -eq 'Docs') {Write-Host ('README: '+(Join-Path $taskRoot 'README.md'));Write-Host ('Repair: '+(Join-Path $taskRoot 'Docs/RepairGuide.md'));return 0}
    if($Choice -eq 'Client') {Write-Host ('Client startup: '+(Join-Path $taskRoot 'ClientTools/README.md'));Write-Host 'Copy the client tools beside DNF.exe and start the client there after the server is ready.';return 0}
    if($Choice -eq 'Start') {
        Start-Process -FilePath (Join-Path $env:SystemRoot 'System32/cmd.exe') -ArgumentList @('/d','/k',('""'+(Join-Path $taskRoot 'START_SERVER.bat')+'""')) -WorkingDirectory $taskRoot -WindowStyle Normal
        return 0
    }
    & (Join-Path $taskRoot $taskNames[$Choice]) | Out-Host
    return $LASTEXITCODE
}
try {
    if($Action -ne 'Menu'){exit (Invoke-Choice $Action)}
    $taskChoices=@{'1'='Build';'2'='Test';'3'='Start';'4'='Stop';'5'='Client';'6'='Capture';'7'='Check';'8'='Publish';'9'='Docs';'10'='Config'}
    while($true){
        Write-Host "`nServer100: 1 Build  2 Basic test  3 Server  4 Stop  5 Client instructions"
        Write-Host '6 Capture  7 Check  8 Publish  9 Documents  10 Create local config  0 Exit'
        $taskChoice=Read-Host 'Choose'
        if($taskChoice -eq '0'){exit 0}
        if(!$taskChoices.ContainsKey($taskChoice)){Write-Host 'Unknown choice';continue}
        $taskExit=Invoke-Choice $taskChoices[$taskChoice];Write-Host "Exit=$taskExit"
        [void](Read-Host 'Enter to return')
    }
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}
