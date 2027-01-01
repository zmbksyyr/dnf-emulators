[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [string]$DotNet = 'dotnet',
    [string]$NuGetConfig,
    [string]$Flutter,
    [string]$CMake,
    [string]$ProfilePath,
    [string]$Npm = 'npm.cmd',
    [ValidateSet('all', 'client', 'gm')][string]$Part = 'all',
    [string]$GameDirectory
)
$ErrorActionPreference = 'Stop'
if ($Part -in 'all', 'client') {
    if ([string]::IsNullOrWhiteSpace($GameDirectory)) {
        throw '构建客户端时请用 -GameDirectory 指定含 DNF.exe 的配套游戏根目录。'
    }
    $GameDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($GameDirectory)
}
$root = [IO.Path]::GetFullPath($PSScriptRoot)
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if ($out -eq $root -or $out.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '请使用源码外的独立输出目录。'
}
if ((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force | Select-Object -First 1)) {
    throw '请选择新的独立输出目录。'
}
New-Item -ItemType Directory -Force -Path $out | Out-Null
$build = Join-Path ([IO.Path]::GetTempPath()) ('mo90-build-' + [guid]::NewGuid().ToString('N'))
$nugetArgs = @()
if ($NuGetConfig) {
    $NuGetConfig = (Get-Item -LiteralPath $NuGetConfig).FullName
    $nugetArgs = @('--configfile', $NuGetConfig, '-p:NuGetAudit=false')
}
if ($Part -in 'all', 'client') {
    $clientOut = Join-Path $out 'client'
    $assist = @{
        OutputDirectory = $clientOut
        ArtifactsDirectory = Join-Path $build 'assist'
        DotNet = $DotNet
        NuGetConfig = $NuGetConfig
    }
    & (Join-Path $root 'client/plugins/Build.ps1') @assist
    $launcher = @{
        OutputDirectory = $clientOut
        GameDirectory = $GameDirectory
        AssistDirectory = $clientOut
        ArtifactsDirectory = Join-Path $build 'launcher'
        DotNet = $DotNet
        NuGetConfig = $NuGetConfig
        Flutter = $Flutter
        CMake = $CMake
        ProfilePath = $ProfilePath
    }
    & (Join-Path $root 'client/launcher/Build.ps1') @launcher
}
if ($Part -in 'all', 'gm') {
    & $DotNet publish (Join-Path $root 'gm/desktop/MokeGM.csproj') -c Release -r win-x64 --no-self-contained @nugetArgs @(
        '-p:DebugType=None', '-p:DebugSymbols=false', '-p:UseSharedCompilation=false',
        '--artifacts-path', (Join-Path $build 'desktop'), '-o', (Join-Path $out 'gm/desktop')
    )
    if ($LASTEXITCODE) { throw 'MokeGM 编译失败' }

    # 在暂存目录安装依赖，交付目录只保留网页和许可文件。
    $ui = Join-Path $build 'gm-web'
    $webOut = Join-Path $out 'gm/web'
    New-Item -ItemType Directory -Force -Path $ui, $webOut | Out-Null
    foreach ($name in 'package.json', 'package-lock.json', 'index.html', 'tsconfig.json', 'vite.config.mjs', 'src', 'public') {
        Copy-Item -LiteralPath (Join-Path $root ('gm/web/' + $name)) -Destination $ui -Recurse
    }
    Push-Location -LiteralPath $ui
    try {
        & $Npm ci --no-fund --no-audit
        if ($LASTEXITCODE) { throw 'GM 前端依赖安装失败' }
        & $Npm run build
        if ($LASTEXITCODE) { throw 'GM 前端构建失败' }
        Copy-Item -LiteralPath (Join-Path $ui 'dist') -Destination $webOut -Recurse
    } finally {
        Pop-Location
    }
    foreach ($name in 'THIRD_PARTY_NOTICES.md', 'LICENSE', 'licenses') {
        Copy-Item -LiteralPath (Join-Path $root ('gm/web/' + $name)) -Destination $webOut -Recurse
    }
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSES') -Destination $out -Recurse
Copy-Item -LiteralPath (Join-Path $root 'NOTICE.md') -Destination $out
Write-Output $out
