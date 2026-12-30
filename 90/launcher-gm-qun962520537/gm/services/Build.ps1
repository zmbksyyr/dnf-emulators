[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [string]$GoCommand = 'go'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$bin = [System.IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$oldWork = $env:GOWORK
$oldToolchain = $env:GOTOOLCHAIN
Push-Location -LiteralPath (Join-Path $root 'gm/backend')
try {
    $env:GOWORK = 'off'
    $env:GOTOOLCHAIN = 'local'
    foreach ($name in @('gmindex', 'gmservice')) {
        & $GoCommand build -mod=readonly -trimpath -o (Join-Path $bin $(if ($name -eq 'gmservice') { 'GMService.exe' } else { 'gmindex.exe' })) "./cmd/$name"
        if ($LASTEXITCODE -ne 0) { throw "Failed to build $name" }
    }
} finally {
    Pop-Location
    $env:GOWORK = $oldWork
    $env:GOTOOLCHAIN = $oldToolchain
}
