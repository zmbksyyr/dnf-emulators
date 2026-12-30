[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'),
    [string]$ArtifactsDirectory,
    [string]$DotNet,
    [string]$NuGetConfig,
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$assist = @{ OutputDirectory = $stage; RunTests = $RunTests }
if ($DotNet) { $assist.DotNet = $DotNet }
if ($ArtifactsDirectory) { $assist.ArtifactsDirectory = $ArtifactsDirectory }
if ($NuGetConfig) { $assist.NuGetConfig = $NuGetConfig }
& (Join-Path $PSScriptRoot 'assist/Build.ps1') @assist
