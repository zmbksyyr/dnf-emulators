param(
    [Parameter(Mandatory = $true)]
    [string]$Capture,
    [string]$Out
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $Capture)) {
    throw "Capture file not found: $Capture"
}
if (-not $Out) {
    $Out = [System.IO.Path]::ChangeExtension($Capture, ".jsonl")
}

$exe = Join-Path $PSScriptRoot "tools\prebuilt\capjson\capjson.exe"
if (-not (Test-Path -LiteralPath $exe)) {
    throw "Missing decoder: $exe"
}

& $exe $Capture $Out
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
Write-Host "Decoded: $Out"
