# 编译客户端插件并打成 Work\plugins\plugins.zip，控制台和玩家登录器编译时把它嵌进程序。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    # 成品服的宽屏增强模块（只有编译好的 DLL，不在仓库里）
    [string]$Enhancement
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$Root=(Resolve-Path -LiteralPath $Root).Path
$enhancementSha='484F14925504A86DB0AC1D64A9D97DB06A274DBE0FA8BB02CC1E718C3DE7686B'
$out=Join-Path $Root 'Work\plugins'
$zipPath=Join-Path $out 'plugins.zip'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$plugins=[ordered]@{ DnfDebug=@('DnfAssist.dll','DnfDebug.dll','RapidInputHelper.exe'); DnfIme=@('DnfIme.dll'); DnfDuel=@('DnfDuel.dll') }
$files=[ordered]@{}
foreach($name in $plugins.Keys){
    $dir=Join-Path $Root "Plugins\$name"
    $built=@($plugins[$name] | ForEach-Object { Join-Path $dir "out\$_" })
    $newest=(Get-ChildItem -LiteralPath $dir -File | Measure-Object LastWriteTimeUtc -Maximum).Maximum
    # 源码没变就用上次的产物
    if(@($built | Where-Object { !(Test-Path -LiteralPath $_) -or (Get-Item -LiteralPath $_).LastWriteTimeUtc -lt $newest }).Count -gt 0){
        $log=Join-Path $out "$name.log"
        & cmd.exe /d /s /c "`"`"$dir\BUILD.bat`" > `"$log`" 2>&1`""
        if($LASTEXITCODE -ne 0){ throw "插件 $name 编译失败，请确认 Visual Studio 已安装「使用 C++ 的桌面开发」（MSVC x64 和 Windows SDK）。详见 $log" }
    }
    foreach($file in $built){ $files['DnfDebug/'+(Split-Path $file -Leaf)]=$file }
}

if(!$Enhancement){
    $base=Split-Path -Parent (Split-Path -Parent $Root)
    $Enhancement=@(Join-Path $base '100cn\ClientEnhancement'; Join-Path $Root 'ClientEnhancement'; Join-Path (Split-Path -Parent $Root) 'service100\ClientEnhancement') | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'DNF100CN.ClientEnhancement.dll') } | Select-Object -First 1
}
$dll=if($Enhancement){ Join-Path $Enhancement 'DNF100CN.ClientEnhancement.dll' }
if($dll -and (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -eq $enhancementSha){
    $files['ClientEnhancement/DNF100CN.ClientEnhancement.dll']=$dll
    Get-ChildItem -LiteralPath (Join-Path $Enhancement 'Shaders') -Filter *.fxo | ForEach-Object { $files['ClientEnhancement/Shaders/'+$_.Name]=$_.FullName }
}else{ Write-Warning '没有找到宽屏增强模块，这次的成品不附带宽屏。' }

Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
if(Test-Path -LiteralPath $zipPath){ Remove-Item -LiteralPath $zipPath -Force }
$zip=[IO.Compression.ZipFile]::Open($zipPath,'Create')
try{ foreach($name in $files.Keys){ [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$name],$name,'Optimal') } }finally{ $zip.Dispose() }
Write-Host ("  插件包 {0:N1} MB：{1}" -f ((Get-Item -LiteralPath $zipPath).Length/1MB),($files.Keys -join '、'))
