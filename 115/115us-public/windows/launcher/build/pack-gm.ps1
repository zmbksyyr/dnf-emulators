param(
    [string]$Go = $env:DFO_GO
)
$ErrorActionPreference = 'Stop'
if (-not $Go) { $Go = (Get-Command go -ErrorAction Stop).Source }
$project = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $project 'internal/gmbridge/assets'
$gmSource = Join-Path $project 'gm'
$configs = Join-Path $gmSource 'configs'
New-Item -ItemType Directory -Force -Path $assets | Out-Null
$stage = Join-Path $project ('bin/gm-package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stage | Out-Null
$backend = Join-Path $stage 'gmbridge.exe'
# GM 源码、存档兼容实现及展示资源均在启动器仓库内，不读取服务端源码目录。
& $Go -C $gmSource vet ./...
if ($LASTEXITCODE -ne 0) { throw 'GM 静态检查失败' }
& $Go -C $gmSource build -trimpath -ldflags '-s -w' -o $backend ./cmd/gmtool
if ($LASTEXITCODE -ne 0) { throw '编译 GM 后端失败' }
# 大型目录与详情由用户本地客户端生成，只携带无法从原客户端还原的中文修正字典。
$names = @('item.names.zh.json', 'avatar.names.zh.json', 'item.appendage.json')
$inputs = @([pscustomobject]@{ Source=$backend; Path='gmbridge.exe' })
foreach ($name in $names) {
    $path = Join-Path $configs $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "缺少 GM 发布资源：$name" }
    $inputs += [pscustomobject]@{ Source=$path; Path="configs/$name" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
# ZipArchiveMode 枚举在 System.IO.Compression 里，部分机器只加载 FileSystem 会解析失败。
Add-Type -AssemblyName System.IO.Compression
$zipPath = Join-Path $stage 'bundle.zip'
$zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
$manifest = @()
try {
    foreach ($inputFile in $inputs) {
        $file = Get-Item -LiteralPath $inputFile.Source
        $hash = (Get-FileHash -LiteralPath $inputFile.Source -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $inputFile.Source, $inputFile.Path, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        $manifest += [pscustomobject]@{ path=$inputFile.Path; sha256=$hash; size=$file.Length }
    }
} finally { $zip.Dispose() }
$manifestPath = Join-Path $stage 'manifest.json'
[IO.File]::WriteAllText($manifestPath, (ConvertTo-Json -InputObject $manifest -Depth 4), [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $zipPath -Destination (Join-Path $assets 'bundle.zip') -Force
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $assets 'manifest.json') -Force
Write-Host "GM 发布组件已更新：$($inputs.Count) 个文件，$([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB"
