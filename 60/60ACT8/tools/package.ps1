# package.ps1 — 生成「基础包 + 覆盖包」分发物 + SHA256 校验清单
# 用法：先手动把两个发布版的 Client 完整资源目录准备好，再运行：
#   powershell -ExecutionPolicy Bypass -File tools/package.ps1 -SevenZip "C:\Program Files\7-Zip\7z.exe"
# 前置：7-Zip（7z.exe）；两个发布目录结构见 README「目录结构」。

param(
  [string]$SevenZip = '7z.exe',
  [string]$VPath    = '',   # 1227ACT8开源（发布版V）目录
  [string]$V10Path  = ''    # 1227ACT8开源(发布版V1.0) 目录
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
if (-not $VPath)   { $VPath   = Join-Path $Root '..\1227ACT8开源（发布版V）' }
if (-not $V10Path) { $V10Path = Join-Path $Root '..\1227ACT8开源(发布版V1.0)' }

$Out = Join-Path $Root 'dist'
New-Item -ItemType Directory -Force -Path $Out | Out-Null

# 两版客户端基础资源（共同部分，只打一份）
$BaseDirs = 'ImagePacks2','ImagePacks4','SoundPacks','Music','Video','fonts'
$VClient  = Join-Path $VPath  'Client'
$V10Client= Join-Path $V10Path 'Client'

Write-Host "== 1/3 基础包（两版共用客户端资源）==" -ForegroundColor Cyan
$baseArgs = @('a', '-t7z', '-mx=9', '-m0=lzma2', '-v2000m', (Join-Path $Out 'Client-Base.7z'))
foreach ($d in $BaseDirs) { $baseArgs += (Join-Path $VClient $d) }
& $SevenZip @baseArgs
if ($LASTEXITCODE -ne 0) { throw '基础包打包失败' }

Write-Host "== 2/3 V 版覆盖包 ==" -ForegroundColor Cyan
$vOver = @('a', '-t7z', '-mx=9', (Join-Path $Out 'V-Overlay.7z'),
  (Join-Path $VClient 'DNF.exe'),
  (Join-Path $VClient 'Script.pvf'),
  (Join-Path $VClient 'version.dll'),
  (Join-Path $VClient 'd3d8.dll'))
& $SevenZip @vOver
if ($LASTEXITCODE -ne 0) { throw 'V 覆盖包打包失败' }

Write-Host "== 3/3 V1.0 版覆盖包 ==" -ForegroundColor Cyan
$mOver = @('a', '-t7z', '-mx=9', (Join-Path $Out 'V1.0-Overlay.7z'),
  (Join-Path $V10Client 'DNF.exe'),
  (Join-Path $V10Client 'Script.pvf'),
  (Join-Path $V10Client 'version.dll'),
  (Join-Path $V10Client 'd3d8.dll'),
  (Join-Path $V10Client 'act8qol.dll'),
  (Join-Path $V10Client 'qol.ini'),
  (Join-Path $V10Client 'qol_db.txt'),
  (Join-Path $V10Client 'qol_bg.bmp'),
  (Join-Path $V10Client 'qol_abyss.bmp'),
  (Join-Path $V10Client 'evt_art'))
& $SevenZip @mOver
if ($LASTEXITCODE -ne 0) { throw 'V1.0 覆盖包打包失败' }

Write-Host "== 生成 SHA256SUMS.txt ==" -ForegroundColor Cyan
$sums = Get-ChildItem -Path $Out -File | Sort-Object Name | ForEach-Object {
  $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLower()
  "{0}  {1}" -f $h, $_.Name
}
$sums | Set-Content -Path (Join-Path $Out 'SHA256SUMS.txt') -Encoding utf8
Write-Host "`n打包完成，产物位于：$Out" -ForegroundColor Green
Write-Host "分发物：Client-Base.7z（分卷）、V-Overlay.7z、V1.0-Overlay.7z、SHA256SUMS.txt" -ForegroundColor Green
