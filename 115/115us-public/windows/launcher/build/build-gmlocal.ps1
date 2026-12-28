# 本地 GM 独立构建：只编译和静态检查；不运行游戏或自动测试。
param([switch]$KeepCache)
$ErrorActionPreference = 'Stop'
$projRoot = Split-Path -Parent $PSScriptRoot
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $projRoot '..\..\..\..'))
$toolsRoot = Join-Path $workspaceRoot '开发资料\tools'
$go = Join-Path $toolsRoot 'go\bin\go.exe'
$env:GOPATH = Join-Path $toolsRoot 'gopath'
$env:GOCACHE = Join-Path $toolsRoot 'gocache'
$env:GOTOOLCHAIN = 'local'
$env:GOPROXY = 'off'
$gvi = Join-Path $env:GOPATH 'bin\goversioninfo.exe'
foreach ($required in @($go,$gvi)) {if (-not (Test-Path -LiteralPath $required)) {throw "Missing registered build dependency: $required"}}
$gmRoot = Join-Path $projRoot 'gm'
$outExe = Join-Path $projRoot 'bin\gmlocal.exe'
$mainGo = Join-Path $gmRoot 'cmd\gmlocal\main.go'
$match = Select-String -LiteralPath $mainGo -Pattern 'const version\s*=\s*"([^"]+)"' | Select-Object -First 1
if (-not $match) {throw 'Missing gmlocal version constant'}
$appVer = $match.Matches[0].Groups[1].Value
Push-Location $gmRoot
try {
    & $gvi -icon (Join-Path $PSScriptRoot 'icon.ico') `
        -manifest (Join-Path $PSScriptRoot 'app.clientlogin.manifest') `
        -file-version "$appVer.0" -product-version "$appVer.0" -propagate-ver-strings `
        -o (Join-Path $gmRoot 'cmd\gmlocal\rsrc.syso') (Join-Path $PSScriptRoot 'versioninfo.gmlocal.json')
    if ($LASTEXITCODE -ne 0) {throw 'goversioninfo failed'}
    & $go build -mod=readonly ./...
    if ($LASTEXITCODE -ne 0) {throw 'module build failed'}
    & $go vet -mod=readonly ./...
    if ($LASTEXITCODE -ne 0) {throw 'module vet failed'}
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outExe) | Out-Null
    & $go build -mod=readonly -trimpath -buildvcs=false -ldflags '-H windowsgui -s -w' -o $outExe ./cmd/gmlocal
    if ($LASTEXITCODE -ne 0) {throw 'gmlocal build failed'}
    $cloudExe = Join-Path $projRoot 'bin\gmbridge.exe'
    & $go build -mod=readonly -trimpath -buildvcs=false -ldflags '-s -w' -o $cloudExe ./cmd/gmtool
    if ($LASTEXITCODE -ne 0) {throw 'gmbridge build failed'}
    $fullDir = Join-Path $projRoot 'bin\full'
    New-Item -ItemType Directory -Force -Path (Join-Path $fullDir 'configs') | Out-Null
    Copy-Item -LiteralPath $cloudExe -Destination (Join-Path $fullDir 'gmresources.exe') -Force
    foreach ($seed in @('avatar.names.zh.json','item.names.zh.json','item.appendage.json')) {
        Copy-Item -LiteralPath (Join-Path $gmRoot ('configs\' + $seed)) -Destination (Join-Path $fullDir ('configs\' + $seed)) -Force
    }
    Get-Item -LiteralPath $outExe | Select-Object FullName,Length
    Get-FileHash -LiteralPath $outExe -Algorithm SHA256
    # KeepCache 参数保留兼容；共享缓存始终保留，不删除其他会话的构建缓存。
} finally { Pop-Location }
