[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'),
    [string]$ArtifactsDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('ink90-assist-' + [guid]::NewGuid().ToString('N'))),
    [string]$DotNet = 'dotnet',
    [string]$NuGetConfig,
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$artifacts = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDirectory)
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$destination = Join-Path $stage 'xkr32'
$common = @('-c', 'Release', '-p:UseSharedCompilation=false', '--artifacts-path', $artifacts)
if ($NuGetConfig) {
    $common += @('--configfile', (Get-Item -LiteralPath $NuGetConfig).FullName, '-p:NuGetAudit=false')
}
if ($RunTests) {
    $testOutput = Join-Path $artifacts 'test-run'
    & $DotNet build (Join-Path $PSScriptRoot 'tests/ProtocolTests.csproj') @common --output $testOutput
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile protocol tests.' }
    & $DotNet (Join-Path $testOutput 'ProtocolTests.dll')
    if ($LASTEXITCODE -ne 0) { throw 'Protocol tests failed.' }
}
& $DotNet publish (Join-Path $PSScriptRoot 'xkr32.csproj') @common -r win-x64 --self-contained false @(
    '-p:UseAppHost=true', '-p:PublishSingleFile=false', '--output', $destination
)
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $destination 'xkr32.exe') -PathType Leaf)) {
    throw 'Failed to publish xkr32.exe.'
}
Write-Output $destination
