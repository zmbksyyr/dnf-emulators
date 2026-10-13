# Shared local startup configuration. Dot-source to load; never starts a process.
function Resolve-StartupPath([string]$Path,[string]$Base){
    if([string]::IsNullOrWhiteSpace($Path)){return ''}
    return [IO.Path]::GetFullPath($(if([IO.Path]::IsPathRooted($Path)){$Path}else{Join-Path $Base $Path}))
}
function Select-StartupFile([string]$Title,[string]$Name,[string]$InitialDirectory){
    if([Threading.Thread]::CurrentThread.GetApartmentState() -ne [Threading.ApartmentState]::STA){throw '文件选择需要 STA 模式，请使用一键启动.bat 或编译并启动.bat。'}
    Add-Type -AssemblyName System.Windows.Forms
    $dialog=New-Object Windows.Forms.OpenFileDialog
    try{
        $dialog.Title=$Title
        $dialog.Filter=$Name+'|'+$Name
        $dialog.FileName=$Name
        $dialog.CheckFileExists=$true
        $dialog.CheckPathExists=$true
        $dialog.Multiselect=$false
        $dialog.RestoreDirectory=$true
        if($InitialDirectory -and [IO.Directory]::Exists($InitialDirectory)){$dialog.InitialDirectory=$InitialDirectory}
        # Give the picker a foreground owner even when the entry console was hidden.
        $owner=New-Object Windows.Forms.Form
        try{
            $owner.ShowInTaskbar=$false;$owner.TopMost=$true;$owner.Opacity=0
            [void]$owner.Handle
            if($dialog.ShowDialog($owner) -ne [Windows.Forms.DialogResult]::OK){throw [OperationCanceledException]::new('已取消选择，未启动游戏。')}
            return $dialog.FileName
        }finally{$owner.Dispose()}
    }finally{$dialog.Dispose()}
}
function Get-StartupClientConfig{
    [CmdletBinding()]
    param(
        [Parameter(Mandatory=$true)][string]$Root,
        [string]$ClientDirectory='',
        [switch]$ServerOnly,
        [switch]$NonInteractive
    )
    $framework=Join-Path $Root 'Server'
    $localFile=Join-Path $framework 'config/local.json'
    if([IO.File]::Exists($localFile)){$config=[IO.File]::ReadAllText($localFile)|ConvertFrom-Json}
    else{$config=[IO.File]::ReadAllText((Join-Path $framework 'config/local.example.json'))|ConvertFrom-Json}
    if(!$config){throw '无法读取服务端本地配置。'}
    if($ServerOnly){
        if(![IO.File]::Exists($localFile)){[IO.File]::Copy((Join-Path $framework 'config/local.example.json'),$localFile,$false)}
        return
    }
    if(!$config.Gameplay){$config|Add-Member Gameplay ([pscustomobject]@{})}
    $previous=Resolve-StartupPath ([string]$config.Gameplay.ClientDirectory) $framework
    $client=if($ClientDirectory){Resolve-StartupPath $ClientDirectory $Root}elseif($previous){$previous}else{
        # Support both S9A1/ and S9A1/Repository/ without a machine-specific drive.
        $parent=Split-Path -Parent ([IO.Path]::GetFullPath($Root).TrimEnd('\','/'))
        $candidates=@((Join-Path $parent 'DNF100'))
        $grandparent=Split-Path -Parent $parent
        if($grandparent){$candidates+=(Join-Path $grandparent 'DNF100')}
        $found=@($candidates|Where-Object{[IO.File]::Exists((Join-Path $_ 'DNF.exe'))})
        if($found.Count){$found[0]}else{$candidates[0]}
    }
    while(![IO.File]::Exists((Join-Path $client 'DNF.exe'))){
        if($NonInteractive){throw '未找到 DNF.exe。非交互启动不弹窗；请指定有效的 -ClientDirectory，或双击一键启动重新选择。'}
        Write-Host ('未找到 DNF.exe：'+$client+'。请在弹出的窗口中选择客户端 DNF.exe。')
        $selected=Select-StartupFile '未找到客户端，请重新选择 DNF.exe' 'DNF.exe' $client
        if(![IO.File]::Exists($selected) -or ![string]::Equals([IO.Path]::GetFileName($selected),'DNF.exe',[StringComparison]::OrdinalIgnoreCase)){
            Write-Host '请选择客户端目录中的 DNF.exe。';continue
        }
        $client=[IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($selected))
    }
    . (Join-Path $Root 'ClientTools/Resource-Launcher.ps1')
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $client
    $launcher=if($sourcePackage){$sourcePackage.Launcher}else{Join-Path $client 'LocalTools/DNF100Launcher.exe'}
    $configured=Resolve-StartupPath ([string]$config.Gameplay.Launcher) $framework
    if(!$sourcePackage -and $configured -and [string]::Equals($client,$previous,[StringComparison]::OrdinalIgnoreCase)){$launcher=$configured}
    while(!(Test-ClientDelegateLauncher -ClientRoot $client -Launcher $launcher)){
        if($NonInteractive){throw '未找到匹配的 DNF100Launcher.exe；请先运行 Tool/Commands/BUILD_CLIENT_TOOLS.bat -ClientDirectory <客户端目录>，或配置 Gameplay.Launcher。'}
        Write-Host '配套启动器缺失或版本不匹配，请选择 DNF100Launcher.exe。'
        $launcher=Select-StartupFile '请选择配套的 DNF100Launcher.exe' 'DNF100Launcher.exe' $client
    }
    $config.Gameplay|Add-Member ClientDirectory ([IO.Path]::GetFullPath($client)) -Force
    $config.Gameplay|Add-Member Launcher ([IO.Path]::GetFullPath($launcher)) -Force
    # Commit both paths only after both files have been validated. Cancellation
    # leaves the original configuration byte-for-byte intact.
    $temporary=Join-Path $Root 'Work/LocalRun'
    [void][IO.Directory]::CreateDirectory($temporary)
    $token=[Guid]::NewGuid().ToString('N')
    $pending=Join-Path $temporary ('client-'+$token+'.pending')
    $backup=Join-Path $temporary ('client-'+$token+'.backup')
    try{
        [IO.File]::WriteAllText($pending,($config|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
        if([IO.File]::Exists($localFile)){[IO.File]::Replace($pending,$localFile,$backup)}else{[IO.File]::Move($pending,$localFile)}
    }finally{
        if([IO.File]::Exists($pending)){[IO.File]::Delete($pending)}
        if([IO.File]::Exists($backup)){[IO.File]::Delete($backup)}
    }
    return [pscustomobject]@{Client=$config.Gameplay.ClientDirectory;Launcher=$config.Gameplay.Launcher}
}
