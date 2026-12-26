param(
    [string]$GoExe = 'go',
    [string]$GoCache = (Join-Path $env:TEMP 'dnf-launcher-gocache'),
    [string]$GoPath = (Join-Path $env:TEMP 'dnf-launcher-gopath')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tmp = Join-Path $root 'tmp'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $tmp, $bin | Out-Null
if (-not (Test-Path -LiteralPath $GoExe) -and -not (Get-Command $GoExe -ErrorAction SilentlyContinue)) { throw "go.exe not found: $GoExe (put go in PATH or pass -GoExe <full path>)" }
$env:GOCACHE = $GoCache
$env:GOPATH = $GoPath
$env:GOMODCACHE = Join-Path $GoPath 'pkg\mod'
$env:GOTOOLCHAIN = 'local'
$env:CGO_ENABLED = '0'
$env:GOTMPDIR = $tmp
$env:TEMP = $tmp
$env:TMP = $tmp
Push-Location $root
try {
    & $GoExe version
    if ($LASTEXITCODE -ne 0) { throw 'go version failed' }
    & $GoExe build -work -trimpath -ldflags '-s -w' -o 'bin\dnf-launcher-v0-console.exe' .\cmd\launcher
    if ($LASTEXITCODE -ne 0) { throw 'console build failed' }
    & $GoExe build -work -trimpath -ldflags '-s -w -H=windowsgui' -o 'bin\dnf-launcher-v0.exe' .\cmd\launcher
    if ($LASTEXITCODE -ne 0) { throw 'windowsgui build failed' }
    Get-ChildItem -LiteralPath $bin -Filter 'dnf-launcher-v0*.exe' | Select-Object Name,Length,LastWriteTime
} finally {
    Pop-Location
}