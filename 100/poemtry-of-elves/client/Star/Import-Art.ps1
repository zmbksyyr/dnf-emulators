param([Parameter(Mandatory=$true)][string]$Source)
$ErrorActionPreference = "Stop"
$files = Get-Content (Join-Path $PSScriptRoot 'artwork.json') -Raw | ConvertFrom-Json
foreach ($f in $files) {
    $path = Join-Path $Source $f.name
    $dest = Join-Path $PSScriptRoot $f.name
    if ((Get-FileHash -LiteralPath $path).Hash -ne $f.sha256) {throw "Artwork mismatch $path"}
    if (Test-Path -LiteralPath $dest) {
        if ((Get-FileHash -LiteralPath $dest).Hash -ne $f.sha256) {throw "Existing artwork differs $dest"}
        continue
    }
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Copy-Item -LiteralPath $path -Destination $dest
}
