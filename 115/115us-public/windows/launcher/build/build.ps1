# DFO-115US Launcher build script (M0)
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File launcher\build\build.ps1
#        -Dev  : 构建开发变体（asInvoker，供沙箱/无 UAC 环境冒烟测试）
param([switch]$Dev, [switch]$RebuildGM, [switch]$RebuildLocalization, [switch]$KeepCache)
$ErrorActionPreference = 'Stop'

$projRoot = Split-Path -Parent $PSScriptRoot            # ...\115us\launcher
$repoRoot = Split-Path -Parent $projRoot                # ...\115us
$binDir   = Join-Path $projRoot 'bin'
$outName  = if ($Dev) { 'DFO-115US单机一键启动器-dev.exe' } else { 'DFO-115US单机一键启动器.exe' }
$outExe   = Join-Path $binDir $outName

# --- toolchain discovery (portable environment first, then Go defaults) ---
# GOPATH 必须非空：后面 Join-Path $env:GOPATH 会直接使用（为空会在此处崩掉）。
# 缓存**无条件**落到包内（目录不存在就建出来）。
# 以前是"目录已存在才用，否则回落到用户目录"，于是第一次构建起就把缓存写进
# %USERPROFILE%\go 与 %LOCALAPPDATA%\go-build —— 实测在那累积了 13.9 GB，玩家/开发者
# 既看不见也不知道该删（2026-10-04 用户规则：构建后的缓存要能自动清掉、不留垃圾）。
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
    # 便携环境：整合包根的 tools\go（启动器可能在 <整合包>\launcher\，也可能是独立仓库）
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

# 原生命令（go）会把下载/编译进度写到 stderr，而本脚本开头是 $ErrorActionPreference='Stop'：
# 直接 `& $go …` 会被 PowerShell 当成致命错误中止构建（干净机器上第一次构建必踩：
# "go: downloading …" 就让脚本抛 NativeCommandError）。统一用它包一层。
# 注意：这里必须是**简单函数**（用 $args），不能写成带 [Parameter()] 的高级函数 ——
# 高级函数会引入 -OutVariable/-OutBuffer 等通用参数，`Invoke-Go build … -o $outExe`
# 里的 -o 就会变成"参数名有二义性"而报错。
function Invoke-Go {
    $eap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $go @args } finally { $ErrorActionPreference = $eap }
}

Write-Host "[build] go     = $go"
Write-Host "[build] GOPATH = $env:GOPATH"

Push-Location $projRoot
try {
    # 普通构建直接使用仓库内已封装的 GM 组件，不要求存在服务端源码。
    # 更新 GM 后端时传入 -RebuildGM，仅从启动器自己的 gm/ 工程重新构建组件。
    if ($RebuildGM) {
        & (Join-Path $PSScriptRoot 'pack-gm.ps1') -Go $go
    }
    foreach ($asset in @('bundle.zip', 'manifest.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $projRoot "internal/gmbridge/assets/$asset"))) {
            throw '缺少启动器内置 GM 发布资源，请先使用 -RebuildGM 构建 GM 组件'
        }
    }
    # 普通构建直接使用随仓库发布的汉化资产，不依赖客户端、汉化 PVF 或 C++ 环境。
    if ($RebuildLocalization) {
        $nativeDir = Join-Path $binDir 'localization'
        New-Item -ItemType Directory -Force -Path $nativeDir | Out-Null
        & (Join-Path $PSScriptRoot 'build-localization.cmd') $nativeDir
        if ($LASTEXITCODE -ne 0) { throw '编译汉化组件失败' }
        $python = $env:DFO_PYTHON
        if (-not $python) {
            $portablePython = Join-Path $repoRoot 'tools/python/python.exe'
            if (Test-Path -LiteralPath $portablePython) { $python = $portablePython }
            else { $python = (Get-Command python -ErrorAction Stop).Source }
        }
        & $python -X utf8 (Join-Path $projRoot 'tools/pack_localization.py') --native-dir $nativeDir
        if ($LASTEXITCODE -ne 0) { throw '封装汉化资源失败' }
    }
    $modAssets = Join-Path $projRoot 'internal/modtool/assets'
    foreach ($asset in @('bundle.zip', 'manifest.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $modAssets $asset))) {
            throw "源码仓库缺少内置汉化资源：$asset，请获取完整启动器源码"
        }
    }
    $modManifest = Get-Content -LiteralPath (Join-Path $modAssets 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($modManifest.schema -ne 1 -or -not $modManifest.inputs -or -not $modManifest.bundle_sha256) {
        throw '汉化资源清单无效'
    }
    foreach ($inputFile in @('native/localization/overrides.json', 'native/localization/localization.cpp', 'native/localization/host.cpp', 'native/localization/professions.json', 'tools/export_localization.py', 'tools/pack_localization_fonts.py', 'tools/font-OFL.txt', 'tools/pack_localization_images.py')) {
        $actual = (Get-FileHash -LiteralPath (Join-Path $projRoot $inputFile) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $modManifest.inputs.$inputFile) {
            throw "汉化资源未同步源码：$inputFile；译文修改后运行 tools/pack_localization.py，组件修改后使用 -RebuildLocalization"
        }
    }
    $modHash = (Get-FileHash -LiteralPath (Join-Path $modAssets 'bundle.zip') -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($modHash -ne $modManifest.bundle_sha256) { throw '汉化资源包校验失败，请重新获取完整源码' }
    # --- resolve module dependencies (no-op when cache is warm) ---
    Invoke-Go mod tidy
    if ($LASTEXITCODE -ne 0) { throw 'go mod tidy failed' }

    # --- goversioninfo: 版本信息 + 图标 + manifest 一次嵌入 .syso ---
    # rsrc 不支持 VERSIONINFO（右键属性里看不到产品名称/版本），故换成 goversioninfo
    $gvi = Join-Path $env:GOPATH 'bin\goversioninfo.exe'
    if (-not (Test-Path $gvi)) {
        Write-Host '[build] installing goversioninfo ...'
        # 必须吞掉输出：go 把下载进度写 stderr，而本脚本开头是 $ErrorActionPreference='Stop'，
        # 原生命令的任何 stderr 输出都会被 PowerShell 当成致命错误中止构建
        # （干净机器上第一次构建必踩，2026-10-04 实测）。
        Invoke-Go install github.com/josephspurrier/goversioninfo/cmd/goversioninfo@latest
        if ($LASTEXITCODE -ne 0) { throw 'go install goversioninfo failed' }
    }
    if (-not (Test-Path $gvi)) { throw "goversioninfo not found at $gvi" }

    # 版本号唯一来源：cmd\launcher\main.go 的 appVersion
    $mainGo = Join-Path $projRoot 'cmd\launcher\main.go'
    $verMatch = Select-String -Path $mainGo -Pattern 'appVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
    if (-not $verMatch) { throw 'appVersion not found in main.go' }
    $appVer = $verMatch.Matches[0].Groups[1].Value

    $syso = Join-Path $projRoot 'cmd\launcher\rsrc.syso'
    $manifestName = if ($Dev) { 'app.dev.manifest' } else { 'app.manifest' }
    # 静态文案在 build\versioninfo.json；版本号由这里的 flags 覆盖（保持 main.go 为唯一版本来源）
    $viJson = Join-Path $PSScriptRoot 'versioninfo.json'
    & $gvi -icon (Join-Path $PSScriptRoot 'icon.ico') `
           -manifest (Join-Path $PSScriptRoot $manifestName) `
           -file-version "$appVer.0" `
           -product-version "$appVer.0" `
           -propagate-ver-strings `
           -o $syso `
           $viJson
    if ($LASTEXITCODE -ne 0) { throw 'goversioninfo failed' }

    # --- vet ---
    Invoke-Go vet ./...
    if ($LASTEXITCODE -ne 0) { throw 'go vet failed' }

    # --- build (GUI subsystem, stripped) ---
    # -buildvcs=false：不让 Go 把 VCS 版本/脏标记编进二进制 —— 否则同一份源码只因"提交前后"
    # 就会编出不同的字节，仓库里那份 exe 每次重建都产生无意义的 diff（版本号本来就来自
    # cmd/launcher 的 appVersion 常量，不依赖 VCS 信息）。
    New-Item -ItemType Directory -Force -Path $binDir | Out-Null
    Invoke-Go build -trimpath -buildvcs=false -ldflags '-H windowsgui -s -w' -o $outExe ./cmd/launcher
    if ($LASTEXITCODE -ne 0) { throw 'go build failed' }

    # --- CLI health checker (console subsystem, dev/diagnostics tool) ---
    Invoke-Go build -trimpath -buildvcs=false -ldflags '-s -w' -o (Join-Path $binDir 'healthcheck.exe') ./cmd/healthcheck
    if ($LASTEXITCODE -ne 0) { throw 'go build healthcheck failed' }

    Write-Host "[build] OK -> $outExe"
    Get-Item $outExe | Select-Object Length, LastWriteTime, FullName | Format-List

    # --- 构建后清缓存（用户规则 2026-10-04：每次构建之后的缓存自动删除，不留垃圾占空间）---
    # 只清 gocache（纯构建缓存，可重建）；tools\gopath\pkg\mod 是依赖下载缓存，留着下次不必联网。
    # 想保留缓存换取更快的连续构建，加 -KeepCache。
    if (-not $KeepCache) {
        $cache = $env:GOCACHE
        if ($cache -and (Test-Path $cache)) {
            $mb = [math]::Round(((Get-ChildItem $cache -Recurse -File -Force -ErrorAction SilentlyContinue |
                    Measure-Object -Property Length -Sum).Sum / 1MB), 1)
            Remove-Item $cache -Recurse -Force -ErrorAction SilentlyContinue
            if ($mb -gt 0) { Write-Host "[build] cleaned build cache: $mb MB" }
        }
    }
}
finally { Pop-Location }
