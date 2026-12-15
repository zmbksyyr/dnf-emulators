param(
    [string]$OutDir,
    [string]$Hosts = "127.0.0.2,127.0.1.9,127.0.1.33",
    [string]$Ports = "7001,10018,10019",
    [string]$RedactPorts = "7000",
    [double]$Seconds = 0
)

$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    throw "Passive capture needs an Administrator PowerShell (raw socket SIO_RCVALL)."
}

if (-not $OutDir) {
    $OutDir = Join-Path $PSScriptRoot ("captures\passive-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
}

$sniff = Join-Path $PSScriptRoot "tools\loopback_sniff.py"
if (-not (Test-Path -LiteralPath $sniff)) {
    throw "Missing sniffer: $sniff"
}

$pyArgs = @("-I", $sniff, "--out", $OutDir, "--hosts", $Hosts, "--ports", $Ports, "--redact-ports", $RedactPorts)
if ($Seconds -gt 0) {
    $pyArgs += @("--seconds", "$Seconds")
}

Write-Host "Capture dir: $OutDir"
Write-Host "Start the game client AFTER this window is running. Stop with Ctrl+C or a STOP file in the capture dir."
& py @pyArgs
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
