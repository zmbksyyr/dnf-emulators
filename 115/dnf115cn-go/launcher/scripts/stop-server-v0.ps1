[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutDir
)
$ErrorActionPreference = 'Stop'
$launcherRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$OutDir = [IO.Path]::GetFullPath($OutDir)
if (-not $OutDir.StartsWith($launcherRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "OutDir must stay inside the launcher directory ($launcherRoot): $OutDir"
}
$pidFile = Join-Path $OutDir 'server.pid'
if (-not (Test-Path -LiteralPath $pidFile)) { throw "server.pid not found in $OutDir" }
$serverPid = [int](Get-Content -LiteralPath $pidFile -Encoding ASCII | Select-Object -First 1).Trim()
$proc = Get-Process -Id $serverPid -ErrorAction SilentlyContinue
if (-not $proc) { Write-Output "server pid $serverPid is already not running"; exit 0 }
$cim = Get-CimInstance Win32_Process -Filter "ProcessId=$serverPid" -ErrorAction SilentlyContinue
if (-not $cim -or $cim.CommandLine -notlike "*$OutDir*") {
    throw "refusing to stop pid ${serverPid}: command line does not reference $OutDir"
}
Stop-Process -Id $serverPid -Force
$deadline = (Get-Date).AddSeconds(10)
while ((Get-Date) -lt $deadline) {
    if (-not (Get-Process -Id $serverPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 100
}
Write-Output "stopped own server pid $serverPid for $OutDir"