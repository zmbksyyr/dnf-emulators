[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Bin,
    [Parameter(Mandatory = $true)][string]$State,
    [Parameter(Mandatory = $true)][string]$Pvf
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$service = (Resolve-Path -LiteralPath (Join-Path $Bin 'GMService.exe')).Path
$indexer = (Resolve-Path -LiteralPath (Join-Path $Bin 'gmindex.exe')).Path
$file = (Resolve-Path -LiteralPath $Pvf).Path
$dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($State)
$checksum = & $service -prepare -root $root -state $dir -pvf $file
if ($LASTEXITCODE -ne 0) { throw 'GM configuration preparation failed' }
& $indexer -pvf $file -sha256 $checksum -directory-index (Join-Path $dir 'index/catalog.pvfidx') -item-index (Join-Path $dir 'index/items.json')
if ($LASTEXITCODE -ne 0) { throw 'GM indexing failed' }
& $service -check -config (Join-Path $dir 'gmservice.json')
if ($LASTEXITCODE -ne 0) { throw 'GM offline check failed' }
Write-Output 'GM configuration and offline indexes verified.'
