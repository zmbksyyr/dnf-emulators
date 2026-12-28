# build-server.ps1 — 用同一份服务端源码编译两条发布线
# 用法：powershell -ExecutionPolicy Bypass -File tools/build-server.ps1
# 前置：安装 .NET 10 SDK（或把 $Dotnet 指向 dotnet.exe）

$ErrorActionPreference = 'Stop'
$Dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $Dotnet) { $Dotnet = 'D:\dotnet10\dotnet.exe' }
if (-not (Test-Path $Dotnet)) { throw "未找到 dotnet，请安装 .NET SDK 或修改 `$Dotnet" }

$Root  = Split-Path -Parent $PSScriptRoot
$Proj  = Join-Path $Root 'src\server\Citris60.Server\Citris60.Server.csproj'
$OutV  = Join-Path $Root 'out\vanilla'
$OutM  = Join-Path $Root 'out\mod'

Write-Host "== 编译 V 版（原版净化版，-p:VanillaEdition=true）==" -ForegroundColor Cyan
& $Dotnet publish $Proj -c Release -r win-x64 --self-contained true -p:VanillaEdition=true -o $OutV
if ($LASTEXITCODE -ne 0) { throw 'V 版编译失败' }
Write-Host "  V 版产物：$OutV\60ACT8.Server.exe" -ForegroundColor Green

Write-Host "== 编译 V1.0 版（自研扩展版，Full）==" -ForegroundColor Cyan
& $Dotnet publish $Proj -c Release -r win-x64 --self-contained true -o $OutM
if ($LASTEXITCODE -ne 0) { throw 'V1.0 版编译失败' }
Write-Host "  V1.0 版产物：$OutM\60ACT8.Server.exe" -ForegroundColor Green

Write-Host "`n完成。两版产物分别位于 out\vanilla 与 out\mod。" -ForegroundColor Green
