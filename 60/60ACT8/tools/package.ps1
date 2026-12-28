# package.ps1 — 生成「一份基础包 + 两版覆盖包」分发物 + SHA256 校验清单
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/package.ps1
#   可选参数：-SevenZip "C:\Program Files\7-Zip\7z.exe" -VPath "..\1228ACT8开源（发布版V）" -V10Path "..\1228ACT8开源(发布版V1.0)"
#
# 打包口径（按两版 Client 逐文件 SHA-256 自动分类，保证还原后与完整发布包完全一致）：
#   Client-Base.7z.* : 两版字节完全一致的公共文件（Client/ 相对路径，含根目录运行库与 start/、fonts/ 等）
#   V-Overlay.7z     : V 版差异文件（DNF.exe、Script.pvf、version.dll 与差异 NPK）
#   V1.0-Overlay.7z  : V1.0 差异文件（同上的 V1.0 版本 + 105度游戏管家 / evt_art 等 QoL 素材）
# 基础包按 480 MB 分卷（远小于 GitHub Release 单附件 2 GiB 上限，也便于断点重下）；解压 .001 即可自动拼接后续分卷。

param(
  [string]$SevenZip = 'C:\Program Files\7-Zip\7z.exe',
  [string]$VPath    = '',
  [string]$V10Path  = '',
  [string]$Out      = ''
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
if (-not $VPath)   { $VPath   = Join-Path $Root '..\1228ACT8开源（发布版V）' }
if (-not $V10Path) { $V10Path = Join-Path $Root '..\1228ACT8开源(发布版V1.0)' }
if (-not $Out)     { $Out     = Join-Path $Root 'dist' }
$VPath   = [IO.Path]::GetFullPath($VPath)
$V10Path = [IO.Path]::GetFullPath($V10Path)
$Out     = [IO.Path]::GetFullPath($Out)

if (-not (Test-Path -LiteralPath $SevenZip)) { throw "找不到 7-Zip：$SevenZip" }
$VClient   = Join-Path $VPath   'Client'
$V10Client = Join-Path $V10Path 'Client'
if (-not (Test-Path -LiteralPath $VClient))   { throw "找不到 V 版 Client：$VClient" }
if (-not (Test-Path -LiteralPath $V10Client)) { throw "找不到 V1.0 版 Client：$V10Client" }

New-Item -ItemType Directory -Force -Path $Out | Out-Null
$StageBase = Join-Path $Out '.stage-base'
$StageV    = Join-Path $Out '.stage-v'
$StageV10  = Join-Path $Out '.stage-v10'
foreach ($s in @($StageBase, $StageV, $StageV10)) {
  if (Test-Path -LiteralPath $s) { Remove-Item -LiteralPath $s -Recurse -Force }
  New-Item -ItemType Directory -Force -Path $s | Out-Null
}

function Get-RelativeMap([string]$root) {
  $map = @{}
  $prefix = $root.TrimEnd('\') + '\'
  Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
    $map[$_.FullName.Substring($prefix.Length)] = $_
  }
  return $map
}

function Add-StagedFile([string]$stageRoot, [string]$rel, [string]$source) {
  $dest = Join-Path $stageRoot ('Client\' + $rel)
  $dir  = Split-Path -Parent $dest
  if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
  try {
    New-Item -ItemType HardLink -Path $dest -Target $source -ErrorAction Stop | Out-Null
  } catch {
    Copy-Item -LiteralPath $source -Destination $dest -Force
  }
}

Write-Host '== 1/4 逐文件比对两版 Client（SHA-256）==' -ForegroundColor Cyan
$vMap = Get-RelativeMap $VClient
$mMap = Get-RelativeMap $V10Client
$all = @($vMap.Keys + $mMap.Keys) | Sort-Object -Unique
$baseFiles = New-Object System.Collections.Generic.List[string]
$vOverlayFiles = New-Object System.Collections.Generic.List[string]
$v10OverlayFiles = New-Object System.Collections.Generic.List[string]

foreach ($rel in $all) {
  $inV = $vMap.ContainsKey($rel)
  $inM = $mMap.ContainsKey($rel)
  if ($inV -and $inM) {
    $fv = $vMap[$rel]
    $fm = $mMap[$rel]
    $identical = $false
    if ($fv.Length -eq $fm.Length) {
      $hv = (Get-FileHash -Algorithm SHA256 -LiteralPath $fv.FullName).Hash
      $hm = (Get-FileHash -Algorithm SHA256 -LiteralPath $fm.FullName).Hash
      $identical = ($hv -eq $hm)
    }
    if ($identical) {
      $baseFiles.Add($rel)
    } else {
      $vOverlayFiles.Add($rel)
      $v10OverlayFiles.Add($rel)
    }
  } elseif ($inV) {
    $vOverlayFiles.Add($rel)
  } else {
    $v10OverlayFiles.Add($rel)
  }
}

Write-Host ("   公共文件 {0} 个 / V 差异 {1} 个 / V1.0 差异 {2} 个" -f $baseFiles.Count, $vOverlayFiles.Count, $v10OverlayFiles.Count)

# 保留两版共有的空目录（如 ImagePacks3 / Radio / ScreenShot）
$vDirs = @{}; Get-ChildItem -LiteralPath $VClient -Recurse -Directory -Force | ForEach-Object { $vDirs[$_.FullName.Substring($VClient.Length + 1)] = $_ }
$mDirs = @{}; Get-ChildItem -LiteralPath $V10Client -Recurse -Directory -Force | ForEach-Object { $mDirs[$_.FullName.Substring($V10Client.Length + 1)] = $_ }
foreach ($d in $vDirs.Keys) {
  if ($mDirs.ContainsKey($d)) {
    $target = Join-Path $StageBase ('Client\' + $d)
    if (-not (Test-Path -LiteralPath $target)) { New-Item -ItemType Directory -Force -Path $target | Out-Null }
  }
}

foreach ($rel in $baseFiles)       { Add-StagedFile $StageBase $rel $vMap[$rel].FullName }
foreach ($rel in $vOverlayFiles)   { Add-StagedFile $StageV    $rel $vMap[$rel].FullName }
foreach ($rel in $v10OverlayFiles) { Add-StagedFile $StageV10  $rel $mMap[$rel].FullName }
# V1.0 独有目录（evt_art）以及 V1.0 差异目录的父目录已由 Add-StagedFile 自动建立

# 清掉旧产物，避免旧分卷混入 SHA256SUMS
Get-ChildItem -LiteralPath $Out -File -ErrorAction SilentlyContinue |
  Where-Object { $_.Name -match '^(Client-Base\.7z\.\d+|V-Overlay\.7z|V1\.0-Overlay\.7z|SHA256SUMS\.txt)$' } |
  Remove-Item -Force

function Invoke-7z([string]$workDir, [string[]]$arguments) {
  Push-Location -LiteralPath $workDir
  try {
    & $SevenZip @arguments
    if ($LASTEXITCODE -ne 0) { throw "7z 失败（exit=$LASTEXITCODE）：$($arguments -join ' ')" }
  } finally {
    Pop-Location
  }
}

Write-Host '== 2/4 基础包 Client-Base.7z（480 MB 分卷）==' -ForegroundColor Cyan
Invoke-7z $StageBase @('a', '-t7z', '-mx=9', '-m0=lzma2', '-mmt=on', '-v480m', (Join-Path $Out 'Client-Base.7z'), 'Client')

Write-Host '== 3/4 两版覆盖包 ==' -ForegroundColor Cyan
Invoke-7z $StageV   @('a', '-t7z', '-mx=9', '-m0=lzma2', '-mmt=on', (Join-Path $Out 'V-Overlay.7z'), 'Client')
Invoke-7z $StageV10 @('a', '-t7z', '-mx=9', '-m0=lzma2', '-mmt=on', (Join-Path $Out 'V1.0-Overlay.7z'), 'Client')

Write-Host '== 4/4 生成 SHA256SUMS.txt ==' -ForegroundColor Cyan
$sums = Get-ChildItem -LiteralPath $Out -File |
  Where-Object { $_.Name -match '^(Client-Base\.7z\.\d+|V-Overlay\.7z|V1\.0-Overlay\.7z)$' } |
  Sort-Object Name |
  ForEach-Object {
    $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLower()
    "{0}  {1}" -f $h, $_.Name
  }
$sums | Set-Content -LiteralPath (Join-Path $Out 'SHA256SUMS.txt') -Encoding utf8

# 清理暂存（硬链接目录，仅删链接不删源文件）
foreach ($s in @($StageBase, $StageV, $StageV10)) {
  if (Test-Path -LiteralPath $s) { Remove-Item -LiteralPath $s -Recurse -Force }
}

Write-Host "`n打包完成，产物位于：$Out" -ForegroundColor Green
Get-ChildItem -LiteralPath $Out -File | Sort-Object Name | Select-Object Name, Length | Format-Table -AutoSize