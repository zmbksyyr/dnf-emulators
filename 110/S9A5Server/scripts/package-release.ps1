#Requires -Version 7.2
param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '请在 Windows 上打包。' }
if ($OutputDirectory) { $OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path) }
$platform = 'x86_64-pc-windows-msvc'
$stage = $null
$oldFlags = $env:CARGO_ENCODED_RUSTFLAGS
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    $commit = git rev-parse --verify HEAD
    if ($LASTEXITCODE) { throw '无法读取当前提交。' }
    $version = $commit.Substring(0, 7)
    $changes = git status --porcelain
    if ($LASTEXITCODE) { throw '无法读取工作区状态。' }
    if ($changes) { $version += '-local' }

    $meta = cargo metadata --locked --format-version 1 --filter-platform $platform | ConvertFrom-Json
    if ($LASTEXITCODE) { throw '无法读取锁定的依赖。' }
    $target = $meta.target_directory
    if (!$OutputDirectory) { $OutputDirectory = Join-Path $target 'packages' }
    $deps = $meta.packages | Where-Object source | Sort-Object name, version

    # 路径可能含空格，使用 Cargo 的参数分隔符传递给 rustc。
    $flags = @(
        '-Ctarget-feature=+crt-static', '-Clink-arg=/PDBALTPATH:%_PDB%'
        "--remap-path-prefix=$($PWD.Path)=source", "--remap-path-prefix=$target=target"
        "--remap-path-prefix=$env:USERPROFILE=toolchain"
    )
    $vendorRoots = $deps | ForEach-Object { Split-Path -Parent (Split-Path -Parent $_.manifest_path) } | Sort-Object -Unique
    foreach ($path in $vendorRoots) { $flags += "--remap-path-prefix=$path=vendor" }
    $env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]31
    cargo build --locked --release --target $platform --bin s9a5
    if ($LASTEXITCODE) { throw 'Release 构建失败。' }
    $sysroot = rustc --print sysroot
    if ($LASTEXITCODE) { throw '无法定位 Rust 工具链。' }

    # 每次只从明确列出的文件组包，避免带入旧包中的存档、资源或日志。
    $stage = (New-Item -ItemType Directory -Path (Join-Path $target ('player-' + [guid]::NewGuid().ToString('N')))).FullName
    $package = Join-Path $stage 'S9A5Server'
    $server = Join-Path $package 'Server'
    $legal = Join-Path $package '开源许可'
    $templates = Join-Path $PSScriptRoot 'player'
    [void][IO.Directory]::CreateDirectory($server)
    [void][IO.Directory]::CreateDirectory($legal)
    Copy-Item -LiteralPath "$target\$platform\release\s9a5.exe" -Destination $server
    $ports = Get-Content -LiteralPath 'server.example.json' -Raw | ConvertFrom-Json
    $ports | Select-Object directory,ordinary,gm,island | ConvertTo-Json -Compress |
        Set-Content -LiteralPath "$server\ports.json" -Encoding utf8

    $cmd = [IO.File]::ReadAllText("$templates\一键启动.cmd").Replace('{{VERSION}}', $version)
    $start = [IO.File]::ReadAllText("$templates\Server\Start.ps1")
    $guide = [IO.File]::ReadAllText("$templates\使用说明.txt").Replace('{{VERSION}}', $version).Replace('{{COMMIT}}', $commit)
    $crlf = [Environment]::NewLine
    $bom = [Text.UTF8Encoding]::new($true)
    [IO.File]::WriteAllText("$package\一键启动.cmd", $cmd.ReplaceLineEndings($crlf), [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText("$server\Start.ps1", $start.ReplaceLineEndings($crlf), $bom)
    [IO.File]::WriteAllText("$package\使用说明.txt", $guide.ReplaceLineEndings($crlf), $bom)

    Copy-Item -LiteralPath 'LICENSE' -Destination "$legal\AGPL-3.0.txt"
    Copy-Item -LiteralPath 'THIRD_PARTY_NOTICES.md', "$sysroot\share\doc\rust\COPYRIGHT-library.html" -Destination $legal
    $writer = [IO.StreamWriter]::new("$legal\依赖许可.txt", $false, $bom)
    try {
        $writer.WriteLine("S9A5Server $version / Windows x64")
        $writer.WriteLine('SQLite — https://sqlite.org/copyright.html')
        foreach ($dep in $deps) {
            $files = Get-ChildItem -LiteralPath (Split-Path -Parent $dep.manifest_path) -File |
                Where-Object Name -Match '^(COPYING|LICEN[SC]E|NOTICE|COPYRIGHT|AUTHORS)' | Sort-Object Name
            if (!$files) { throw "缺少许可文件 $($dep.name) $($dep.version)" }
            $writer.WriteLine("==== $($dep.name) $($dep.version) [$($dep.license)] ====")
            $writer.WriteLine("https://crates.io/crates/$($dep.name)/$($dep.version)")
            foreach ($file in $files) {
                $writer.WriteLine("--- $($file.Name) ---")
                $writer.WriteLine([IO.File]::ReadAllText($file.FullName))
            }
        }
    } finally { $writer.Dispose() }

    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    $archive = Join-Path $OutputDirectory "S9A5Server-$version-win-x64.zip"
    $pending = Join-Path $stage 'player.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $pending, [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    [IO.File]::Move($pending, $archive, $true)
    Get-FileHash -LiteralPath $archive -Algorithm SHA256 | Format-List Path,Hash
} finally {
    $env:CARGO_ENCODED_RUSTFLAGS = $oldFlags
    Pop-Location
    if ($stage -and (Split-Path -Parent $stage) -eq $target -and (Split-Path -Leaf $stage) -match '^player-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
