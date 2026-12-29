#Requires -Version 7.2
# 离线生成免签名自动更新包（格式 3）。不需要更新签名键，可在任意协作者电脑运行。
# 固定打包七个程序文件：控制台、玩家登录器模板和五个服务端 DLL。
# 输出目录必须不存在或为空；先上传分卷，确认后再把 latest.json 放到七牛 updates/unsigned/。
using namespace System.IO
using namespace System.IO.Compression
using namespace System.Security.Cryptography
using namespace System.Text

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$ZipVersion
)
$ErrorActionPreference = 'Stop'
if ($ZipVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or ([version]$ZipVersion).ToString(3) -cne $ZipVersion -or
    [version]$ZipVersion -lt [version]'1.0.8') {
    throw '更新版本须为不低于 1.0.8 的三段版本号。'
}
$entries = @(
    'Server/DNF115CN.Game.dll', 'Server/DNF115CN.Persistence.dll',
    'Server/DNF115CN.Protocol.dll', 'Server/DNF115CN.Pvf.dll',
    'Server/DNF115CN.Server.dll', 'Console/登录器模板/DNF115登录器.exe',
    'DNF115控制台.exe'
)
$root = (Resolve-Path -LiteralPath $Source).ProviderPath
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$total = 0L
$launcherVersion = $null
foreach ($entry in $entries) {
    $item = Get-Item -LiteralPath (Join-Path $root $entry)
    if ($item.PSIsContainer -or $item.LinkType -or $item.Length -le 0) { throw "成品文件无效：$entry" }
    $total += $item.Length
    if ($entry.EndsWith('.exe')) {
        $value = $item.VersionInfo.FileVersion
        if ($value -notmatch '^([0-9]+\.[0-9]+\.[0-9]+)(?:\.0)?$') { throw "文件版本无效：$entry" }
        $current = ([version]$Matches[1]).ToString(3)
        if ($launcherVersion -and $launcherVersion -ne $current) { throw '控制台与登录器文件版本不一致。' }
        if ([version]$current -lt [version]'1.0.8' -or [version]$current -gt [version]$ZipVersion) {
            throw '控制台和登录器文件版本须不低于 1.0.8 且不高于更新版本。'
        }
        $launcherVersion = $current
    }
}
if ($total -gt 192MB) { throw '解压后超过 192 MiB。' }
[Directory]::CreateDirectory($dest) | Out-Null
if ([Directory]::GetFileSystemEntries($dest).Length) { throw '输出目录非空，请另选空目录或新目录。' }
$package = Join-Path $dest "DNF115-$ZipVersion.zip"
$zip = [ZipFile]::Open($package, [ZipArchiveMode]::Create, [Encoding]::UTF8)
try {
    foreach ($entry in $entries) {
        [ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $root $entry), $entry, [CompressionLevel]::Optimal) | Out-Null
    }
} finally { $zip.Dispose() }
$stream = [File]::OpenRead($package)
try {
    $size = $stream.Length
    if ($size -gt 128MB) { throw '更新包超过 128 MiB。' }
    $digest = [Convert]::ToHexString([SHA256]::HashData($stream))
} finally { $stream.Dispose() }
# 不写 Signature。更新器只接受这份清单的大小和 SHA-256，不再验证发布者签名。
$manifest = [ordered]@{ Version=$ZipVersion; Size=$size; Sha256=$digest; Format=3 }
$json = [Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
$file = [File]::Open((Join-Path $dest 'latest.json'), [FileMode]::CreateNew)
try { $file.Write($json, 0, $json.Length) } finally { $file.Dispose() }
Write-Output "已离线打包免签名更新：$package 和 latest.json"
