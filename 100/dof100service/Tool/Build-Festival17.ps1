#requires -Version 7.5
# 用典藏 1.7 原配合并器，从接入前的 37.9.13 PVF 生成候选，校验完成前不覆盖运行文件。
param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$Client)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot -Parent
$work=Join-Path $root 'Work/MockBattlePvf'
$runtime=Join-Path $work Runtime
$project=Join-Path $root 'Tool/MockBattlePvf/MockBattlePvf.csproj'
$profile=Join-Path $root 'Server/Data/Pvf/Client100Profile.json'
$source=Join-Path $Client 'Script.pvf'
$first=Join-Path $Client 'Script.FestivalItems.pvf'
$output=Join-Path $Client 'Script.Festival17.pvf'
if((Get-FileHash -LiteralPath $Archive).Hash -ne 'F4F19D330B7280711108B1A700A3B7F5D996B7625E43F258C58B5C242F823F6B'){throw '需要本次分析的典藏 1.7 源码包'}
if((Get-FileHash -LiteralPath $source).Hash -ne '7AC73C9FE50AA5D80E50B4C52D39AAD457EC0E7C54CCFCD86E5C7493D6FBF671'){throw '请使用接入活动前的对应客户端，不要重复合并'}
if((Test-Path -LiteralPath $first) -or (Test-Path -LiteralPath $output)){throw '候选路径已被占用'}
$pack=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
try {
    $sdk=$pack.Entries.Where({$_.FullName.EndsWith('/构建支持/内嵌资源/CN100.ModRuntime.zip')})
    if($sdk.Count -ne 1){throw '缺少唯一的原配合并器'}
    [void][IO.Directory]::CreateDirectory($runtime)
    $inputZip=$sdk[0].Open()
    try {[IO.Compression.ZipFile]::ExtractToDirectory($inputZip,$runtime,$true)}
    finally {$inputZip.Dispose()}
} finally {$pack.Dispose()}
if((Get-FileHash (Join-Path $runtime 'PvfCode.Services.dll')).Hash -ne '6DCDA272B1404F1A69EBA61013AAA1773BA93B8F90C9A77B733E02F3C494E3E4'){throw '合并器版本不匹配'}
# MockBattlePvf 引用 Host 的 Release 输出。新检出的源码也要先生成这两份依赖。
dotnet build (Join-Path $root 'Server/src/Serve100.Host/Serve100.Host.csproj') -c Release -p:NuGetAudit=false -p:DebugType=none
dotnet run --project $project -c Release -- $work $source $first $profile --festival17-items $Archive
dotnet run --project $project -c Release --no-build -- $work $first $output $profile --festival17 $Archive
Get-FileHash -LiteralPath $output
