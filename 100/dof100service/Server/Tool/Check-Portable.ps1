[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($Root)
$taskShell = if ($env:OS -eq 'Windows_NT') {
    Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
} else { Join-Path $PSHOME 'pwsh' }
$taskExit = 1
Push-Location -LiteralPath $taskRoot
try {
    & $taskShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $taskRoot 'BUILD.ps1') -Root $taskRoot -Configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Framework build failed (exit=$LASTEXITCODE)." }
    $taskTests = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$Configuration.ToLowerInvariant()+'/Serve100.Tests.dll')
    & dotnet $taskTests --root $taskRoot --suite portable
    $taskExit = $LASTEXITCODE
} catch { [Console]::Error.WriteLine($_.Exception.Message) }
finally { Pop-Location }
exit $taskExit
