#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Reference,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Client,
    [string]$Revision='f1a95c5ee4787c09cfabbfff4e4ba9382382cd46'
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot -Parent
$work=Join-Path $root 'Work/MockBattlePvf'
$runtime=Join-Path $work 'Runtime'
$fresh=Join-Path $work 'Companions/FreshRoot'
$source=(Get-Item -LiteralPath (Join-Path $Client 'Script.pvf')).FullName
$output=Join-Path (Split-Path $source -Parent) 'Script.Companions.pvf'
$zip=(Get-Item -LiteralPath $Archive).FullName
if(Test-Path -LiteralPath $output){throw "请先处理现有候选 $output"}
if(!(Test-Path -LiteralPath (Join-Path $root 'Server/artifacts/bin/Serve100.Host/release/Serve100.Infrastructure.dll'))){throw '需先构建 Release 服务端'}
New-Item -ItemType Directory -Path $runtime,$fresh -Force | Out-Null
$sdk=Join-Path $work 'CN100.ModRuntime.zip'
git -C $Reference show "${Revision}:构建支持/内嵌资源/CN100.ModRuntime.zip" > $sdk
[IO.Compression.ZipFile]::ExtractToDirectory($sdk,$runtime,$true)
foreach($name in 'CompanionMaps.cs','ozma-raid-rooms.json','prey-fiendwar-rooms.json','sirocco-raid-rooms.json'){
    $target=Join-Path $fresh $name
    git -C $Reference show "${Revision}:02-开发源码/精灵的诗歌/src/FreshRoot/$name" > $target
}
$project=Join-Path $PSScriptRoot 'MockBattlePvf/MockBattlePvf.csproj'
$profile=Join-Path $root 'Server/Data/Pvf/Client100Profile.json'
dotnet run --project $project -c Release -- $work $source $output $profile --companions $zip $fresh
Write-Host "候选客户端和服务端 PVF 位于 $output"
Write-Host "配套 CompanionMaps.json 和 CompanionMaps.json.sha256 位于 $work/Companions，请与 PVF 同步部署到服务端 Data/Pvf。"
