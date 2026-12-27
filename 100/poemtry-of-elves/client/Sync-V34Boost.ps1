# Run after deploying local client changes. Keep the launcher's version checks.
[CmdletBinding()]
param([switch]$Refresh)
$ErrorActionPreference = 'Stop'
$client = Join-Path $PSScriptRoot 'DNF_SEASON4_OB_V34.1.6.0'
$launcher = Join-Path $client '2.0登录器'
$boost = Join-Path $launcher 'V34Boost'
$index = Join-Path $client 'ImagePacks2/NpkIndex.etc'
$stamp = Join-Path $boost 'installed.sha256'
$bridge = Join-Path $launcher 'DnfBridge.dll'
$payload = Join-Path $boost 'Bridge.bin'
if ((Get-FileHash $bridge).Hash -ne (Get-FileHash $payload).Hash) {throw 'Bridge.bin 与当前登录组件版本不一致'}
$exeHash = (Get-FileHash (Join-Path $client 'DNF.exe')).Hash
$bytes = [System.IO.File]::ReadAllBytes($bridge)
$known = $false
foreach ($offset in 0,1) {
    if ([Text.Encoding]::Unicode.GetString($bytes,$offset,$bytes.Length-$offset).Contains($exeHash)) { $known=$true;break }
}
if (!$known) { throw '当前 DNF.exe 与 V34Boost 版本清单不匹配。先核对本次补丁差异并同步版本清单，再用 -Refresh 复检。' }
function Test-LocalV34Index {
    (Test-Path -LiteralPath $index) -and (Test-Path -LiteralPath $stamp) -and
    ((Get-FileHash $index).Hash -eq 'A3EDC98AC5A4DA31A40C887240DB05F93DADE2805B935476797CD05DB8BDA3BB') -and
    ((Get-Content -LiteralPath $stamp -Raw).Trim() -match '^[a-fA-F0-9]{64}$')
}
Push-Location $launcher
try {
    if ($Refresh -or !(Test-LocalV34Index)) {
        if (Get-Process -Name DNF -ErrorAction SilentlyContinue) { throw '游戏运行中，未改动索引。退出游戏后重试。' }
        & ./DnfBridge.exe --install-index
        if ($LASTEXITCODE -ne 0) { throw '索引安装失败，请检查资源包和版本清单。' }
    }
    & ./DnfBridge.exe --check-index
    if ($LASTEXITCODE -ne 0 -or !(Test-LocalV34Index)) { throw '快速加载索引复检未通过。' }
    Write-Output 'PASS V34Boost'
} finally { Pop-Location }
