# [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
# DFOplayer 客户端登录器（clientlogin）构建脚本
# 与 build.ps1 同一套约定：goversioninfo 嵌图标/版本信息/manifest，GUI 子系统， stripped。
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File build\build-clientlogin.ps1 [-KeepCache]
param([switch]$KeepCache, [switch]$SkipTidy)
$ErrorActionPreference = 'Stop'

$projRoot = Split-Path -Parent $PSScriptRoot            # ...\115us-dfolauncher-master
$repoRoot = Split-Path -Parent $projRoot
$binDir   = Join-Path $projRoot 'bin'
$outExe   = Join-Path $binDir 'DFO启动器.exe'

# --- toolchain discovery（与 build.ps1 相同；缓存落到包内，不写用户目录） ---
if (-not $env:GOPATH) {
    $env:GOPATH = Join-Path $repoRoot 'tools\gopath'
    New-Item -ItemType Directory -Force -Path $env:GOPATH | Out-Null
}
if (-not $env:GOCACHE) {
    $env:GOCACHE = Join-Path $repoRoot 'tools\gopath\gocache'
    New-Item -ItemType Directory -Force -Path $env:GOCACHE | Out-Null
}
if (-not $env:GOPROXY) { $env:GOPROXY = 'https://goproxy.cn,direct' }

$go = $env:DFO_GO
if (-not $go) {
    $cmd = Get-Command go -ErrorAction SilentlyContinue
    if ($cmd) { $go = $cmd.Source }
}
if (-not $go) {
    $cands = @(
        (Join-Path $repoRoot 'tools\go\bin\go.exe'),
        (Join-Path $repoRoot '115us\tools\go\bin\go.exe'),
        (Join-Path $projRoot '..\115us\tools\go\bin\go.exe'),
        'D:\115us\tools\go\bin\go.exe')
    foreach ($cand in $cands) {
        if ($cand -and (Test-Path $cand)) { $go = $cand; break }
    }
}
if (-not $go) { throw 'Go toolchain not found (set DFO_GO or add go to PATH).' }

# 原生 go 把下载/编译进度写 stderr；本脚本 $ErrorActionPreference='Stop' 会把
# 任何 stderr 输出当致命错误，统一包一层（同 build.ps1）。
function Invoke-Go {
    $eap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $go @args } finally { $ErrorActionPreference = $eap }
}

Write-Host "[build-clientlogin] go     = $go"
Write-Host "[build-clientlogin] GOPATH = $env:GOPATH"

Push-Location $projRoot
try {
    if (-not $SkipTidy) {
        Invoke-Go mod tidy
        if ($LASTEXITCODE -ne 0) { throw 'go mod tidy failed' }
    }

    # WebView2 失败判据的补丁住在 third_party\go-webview2（go.mod 用 replace 指过去）。
    # 这里只守一条：fork 里那句判据必须还是修好的那条。要哪天它被回退成上游原件，
    # 症状就是玩家双击"闪退"，不该让构建无声放过。
    $wv2ForkGo = Join-Path $projRoot 'third_party\go-webview2\pkg\edge\chromium.go'
    if (-not (Test-Path $wv2ForkGo)) {
        throw "缺少 go-webview2 fork：$wv2ForkGo（来龙去脉见 third_party\README-go-webview2.md）"
    }
    if (-not (Select-String -Path $wv2ForkGo -Pattern 'int32\(res\) < 0 \|\| ' -Quiet)) {
        throw 'go-webview2 fork 里的 HRESULT 判据不是修正版，构建中止（见 third_party\README-go-webview2.md）'
    }

    # --- goversioninfo: 版本信息 + 图标 + manifest 一次嵌入 .syso ---
    $gvi = Join-Path $env:GOPATH 'bin\goversioninfo.exe'
    if (-not (Test-Path $gvi)) {
        Write-Host '[build-clientlogin] installing goversioninfo ...'
        Invoke-Go install github.com/josephspurrier/goversioninfo/cmd/goversioninfo@latest
        if ($LASTEXITCODE -ne 0) { throw 'go install goversioninfo failed' }
    }
    if (-not (Test-Path $gvi)) { throw "goversioninfo not found at $gvi" }

    # 版本号唯一来源：cmd\clientlogin\main.go 的 version 常量
    $mainGo = Join-Path $projRoot 'cmd\clientlogin\main.go'
    $verMatch = Select-String -Path $mainGo -Pattern 'const version\s*=\s*"([^"]+)"' | Select-Object -First 1
    if (-not $verMatch) { throw 'version not found in cmd\clientlogin\main.go' }
    $appVer = $verMatch.Matches[0].Groups[1].Value

    $syso = Join-Path $projRoot 'cmd\clientlogin\rsrc.syso'
    & $gvi -icon (Join-Path $PSScriptRoot 'icon.ico') `
           -manifest (Join-Path $PSScriptRoot 'app.clientlogin.manifest') `
           -file-version "$appVer.0" `
           -product-version "$appVer.0" `
           -propagate-ver-strings `
           -o $syso `
           (Join-Path $PSScriptRoot 'versioninfo.clientlogin.json')
    if ($LASTEXITCODE -ne 0) { throw 'goversioninfo failed' }

    # --- build / vet; automatic tests remain a separate authorized step ---
    Invoke-Go build -buildvcs=false -mod=readonly ./...
    if ($LASTEXITCODE -ne 0) { throw 'module go build failed' }
    Invoke-Go vet ./...
    if ($LASTEXITCODE -ne 0) { throw 'go vet failed' }

    # --- build (GUI subsystem, stripped) ---
    New-Item -ItemType Directory -Force -Path $binDir | Out-Null
    Invoke-Go build -trimpath -buildvcs=false -ldflags '-H windowsgui -s -w' -o $outExe ./cmd/clientlogin
    if ($LASTEXITCODE -ne 0) { throw 'go build failed' }

    # 时装工坊必需的只读资源组件，与登录器一起交付；不启动组件。
    $wardrobeDir = Join-Path $binDir 'cloud-wardrobe'
    New-Item -ItemType Directory -Force -Path (Join-Path $wardrobeDir 'configs') | Out-Null
    Push-Location (Join-Path $projRoot 'gm')
    try {
        Invoke-Go build -buildvcs=false -mod=readonly ./...
        if ($LASTEXITCODE -ne 0) { throw 'resource module build failed' }
        Invoke-Go vet -mod=readonly ./...
        if ($LASTEXITCODE -ne 0) { throw 'resource module vet failed' }
        Invoke-Go build -mod=readonly -trimpath -buildvcs=false -ldflags '-s -w' -o (Join-Path $wardrobeDir 'gmresources.exe') ./cmd/gmtool
        if ($LASTEXITCODE -ne 0) { throw 'wardrobe resources build failed' }
        foreach ($seed in @('avatar.names.zh.json','item.names.zh.json','item.appendage.json')) {
            Copy-Item -LiteralPath (Join-Path 'configs' $seed) -Destination (Join-Path $wardrobeDir ('configs\' + $seed)) -Force
        }
    } finally { Pop-Location }

    Write-Host "[build-clientlogin] OK -> $outExe"
    Get-Item $outExe | Select-Object Length, LastWriteTime, FullName | Format-List

    # 构建后清缓存（用户规则 2026-10-04）；留 pkg/mod 下载缓存
    if (-not $KeepCache) {
        $cache = $env:GOCACHE
        if ($cache -and (Test-Path $cache)) {
            $mb = [math]::Round(((Get-ChildItem $cache -Recurse -File -Force -ErrorAction SilentlyContinue |
                    Measure-Object -Property Length -Sum).Sum / 1MB), 1)
            Remove-Item $cache -Recurse -Force -ErrorAction SilentlyContinue
            if ($mb -gt 0) { Write-Host "[build-clientlogin] cleaned build cache: $mb MB" }
        }
    }
}
finally { Pop-Location }
