param(
    [Parameter(Mandatory = $true)][string]$Source,
    [string]$Dest,
    [string]$ProxyDll
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dest) { $Dest = Join-Path $root 'client-copy' }
if (-not $ProxyDll) { $ProxyDll = Join-Path $root 'proxydll\bin\glauncher_sdk.dll' }
if (-not (Test-Path -LiteralPath (Join-Path $Source 'DNF.exe'))) { throw "source client missing: $Source" }
if (-not (Test-Path -LiteralPath $ProxyDll)) { throw "proxy DLL missing: $ProxyDll" }
$Dest = [IO.Path]::GetFullPath($Dest)
New-Item -ItemType Directory -Force -Path $Dest | Out-Null

# Big read-only asset directories stay referenced through directory junctions
# (junction creation does not require elevation; source stays unmodified).
$linkDirs = @('ImagePacks2', 'SoundPacks', 'Music', 'Video', 'Fonts')
$xd = $linkDirs | ForEach-Object { Join-Path $Source $_ }

$roboArgs = @($Source, $Dest, '/E', '/XD') + $xd + @('/XF', 'glauncher_sdk.dll', '/R:1', '/W:1', '/MT:16', '/NFL', '/NDL', '/NP', '/NJH', '/NJS')
& robocopy @roboArgs | Out-Null
$rc = $LASTEXITCODE
if ($rc -gt 7) { throw "robocopy failed with exit code $rc" }

foreach ($name in $linkDirs) {
    $srcDir = Join-Path $Source $name
    if (-not (Test-Path -LiteralPath $srcDir)) { continue }
    $dstDir = Join-Path $Dest $name
    if (Test-Path -LiteralPath $dstDir) {
        $existing = Get-Item -LiteralPath $dstDir -Force
        if (-not ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "destination already has real directory $dstDir; refusing to replace"
        }
    } else {
        New-Item -ItemType Junction -Path $dstDir -Target $srcDir | Out-Null
    }
}

$origCopy = Join-Path $Dest 'glauncher_sdk_orig.dll'
Copy-Item -LiteralPath (Join-Path $Source 'glauncher_sdk.dll') -Destination $origCopy -Force
Copy-Item -LiteralPath $ProxyDll -Destination (Join-Path $Dest 'glauncher_sdk.dll') -Force

$srcHash = (Get-FileHash -LiteralPath (Join-Path $Source 'glauncher_sdk.dll') -Algorithm SHA256).Hash
$origHash = (Get-FileHash -LiteralPath $origCopy -Algorithm SHA256).Hash
if ($srcHash -ne $origHash) { throw 'glauncher_sdk_orig.dll hash mismatch' }

[pscustomobject]@{
    Dest = $Dest
    RobocopyExit = $rc
    ExeBytes = (Get-Item -LiteralPath (Join-Path $Dest 'DNF.exe')).Length
    OrigDllSha256 = $origHash
    ProxyDllSha256 = (Get-FileHash -LiteralPath (Join-Path $Dest 'glauncher_sdk.dll') -Algorithm SHA256).Hash
    Junctions = ($linkDirs | Where-Object { Test-Path -LiteralPath (Join-Path $Dest $_) } | ForEach-Object { $_ }) -join ','
}