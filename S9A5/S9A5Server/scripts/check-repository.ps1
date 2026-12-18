#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$issues = [Collections.Generic.List[string]]::new()
$paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$files = git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard
if ($LASTEXITCODE) { throw '需要在已初始化的 Git 仓库中执行' }
foreach ($name in $files) { [void]$paths.Add($name) }
# 本次工作树的删除也要反映到链接和迁移注册检查中。
$deleted = git -C $root -c core.quotepath=false ls-files --deleted
if ($LASTEXITCODE) { throw '无法读取工作树删除记录' }
foreach ($name in $deleted) { [void]$paths.Remove($name) }

function Test-Migrations {
    $directory = 'crates/store/migrations/'
    $registry = 'crates/store/src/migrations/mod.rs'
    if (!$paths.Contains($registry)) { $issues.Add("缺少迁移入口 $registry"); return }
    $source = [IO.File]::ReadAllText((Join-Path $root $registry))
    $list = [regex]::Match($source, '(?s)const\s+MIGRATIONS\s*:[^=]+=\s*&\[(.*?)\]\s*;').Groups[1].Value
    $registered = [regex]::Matches($list, 'include_str!\(\s*"\.\./\.\./migrations/([^"]+)"\s*\)')
    $scripts = @($paths | Where-Object { $_ -match '\.sql$' } | Sort-Object -CaseSensitive)
    if ($scripts.Count -ne $registered.Count -or !$paths.Contains($directory + '001_initial.sql')) {
        $issues.Add('数据库脚本与 MIGRATIONS 注册数量不一致或缺少 001_initial.sql')
    }
    for ($i = 0; $i -lt $scripts.Count; $i++) {
        $name = $scripts[$i]
        $version = $i + 1
        $prefix = '{0:D3}' -f $version
        if (!$name.StartsWith($directory, [StringComparison]::Ordinal) -or
            $name.Substring($directory.Length) -cnotmatch "^$($prefix)_[a-z][a-z0-9]*(_[a-z0-9]+)*\.sql$") {
            $issues.Add("$name 应按连续编号放在 $directory 下，期望 $prefix")
            continue
        }
        if ($i -ge $registered.Count -or $directory + $registered[$i].Groups[1].Value -cne $name) {
            $issues.Add("$name 未按版本顺序注册到 MIGRATIONS")
        }
        $sql = [IO.File]::ReadAllText((Join-Path $root $name))
        if ($sql -notmatch "(?im)^\s*PRAGMA\s+user_version\s*=\s*$version\s*;\s*\z" -or
            [regex]::Matches($sql, '(?i)\bPRAGMA\s+user_version\s*=').Count -ne 1) {
            $issues.Add("$name 应仅在末行写入目标版本 $version")
        }
        if ($sql -match '(?im)^\s*(BEGIN(?:\s+(?:DEFERRED|IMMEDIATE|EXCLUSIVE))?|COMMIT|ROLLBACK)(?:\s+TRANSACTION)?\s*;') {
            $issues.Add("$name 的事务由仓储管理，脚本不得独立提交或回滚")
        }
    }
}
Test-Migrations

function Test-LocalReference([string]$page, [string]$url) {
    if ($url -match '^(https?://|mailto:)') { return }
    $parts = $url.Split('#', 2)
    $path = [Uri]::UnescapeDataString($parts[0])
    if ($path -match '^(?:/|\\|[a-zA-Z][\w+.-]*:)') {
        $issues.Add("$page 包含非相对链接 $url")
        return
    }
    $file = Join-Path $root $page
    if ($path) { $file = [IO.Path]::GetFullPath($path, [IO.Path]::GetDirectoryName($file)) }
    $relative = [IO.Path]::GetRelativePath($root, $file).Replace('\','/')
    if (!$paths.Contains($relative) -or !(Test-Path -LiteralPath $file -PathType Leaf)) {
        $issues.Add("$page 链接失效或大小写不符 $url")
    } elseif ($parts.Count -eq 2 -and $parts[1] -and $relative.EndsWith('.md')) {
        $headers = [regex]::Matches([IO.File]::ReadAllText($file), '(?m)^#{1,6}\s+(.+)$')
        $anchors = foreach ($h in $headers) {
            ($h.Groups[1].Value.Trim().ToLowerInvariant() -replace '[^\w -]', '') -replace ' ', '-'
        }
        if ($anchors -cnotcontains [Uri]::UnescapeDataString($parts[1])) {
            $issues.Add("$page 标题锚点不存在 $url")
        }
    }
}

foreach ($name in $paths) {
    $file = Join-Path $root $name
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { $issues.Add("$name 文件缺失"); continue }
    if ((Get-Item -Force -LiteralPath $file).LinkType) { $issues.Add("$name 不允许文件链接"); continue }
    if ($name -match '(^|/)(\.(?!github/|gitlab/)[^/]+(?=/)|data|target|logs?|cache|run|artifacts|\.env[^/]*|[^/]*\.local\.json|AGENTS\.override\.md)(/|$)' -or
        $name -match '\.(db3?|db3?-.+|sqlite3?|sqlite3?-.+|dmp|dump|trace|exe|dll|pdb|pcap(ng)?|pvf|npk|log|jsonl|pem|pfx|key|p12|bak|backup|zip|dat|7z|tmp|pending|suo|user|userprefs)$') {
        $issues.Add("$name 不是交付文件")
        continue
    }
    if ($name -ceq 'crates/resources/src/pvf/v50_segment_keys.bin') {
        if ((Get-Item -LiteralPath $file).Length -ne 1824) { $issues.Add("$name 固定表长度异常") }
        continue
    }
    if ($name -match '\.bin$') { $issues.Add("$name 未登记二进制材料"); continue }
    try { $body = $utf8.GetString([IO.File]::ReadAllBytes($file)) }
    catch { $issues.Add("$name 不是合法 UTF-8 文本"); continue }
    if ($body.Contains([char]0)) { $issues.Add("$name 含二进制数据"); continue }
    if ($body -match '(?i)(?<![\w])([a-z]:[\\/]|file:[/]{2}|/(?:home|Users|mnt)/|\\\\[\w.-]+\\[^\\])') {
        $issues.Add("$name 含本地绝对路径")
    }
    if ($body -match '(?i)-----BEGIN (?:\w+ )?PRIVATE KEY-----|(?:password|api[_-]?key|access[_-]?token|secret)\s*["'']?\s*[:=]\s*["''][^"''\r\n]{8,}["'']') {
        $issues.Add("$name 疑似含凭据，请人工复核")
    }
    if ($name -match '^(?i:docs?|documentation)/' -or
        ($name.StartsWith('文档/') -and $name -match '/[^/]*[a-z][^/]*/')) {
        $issues.Add("$name 请使用中文文档目录")
    }
    $document = if ($name -match '\.md$' -or $name.StartsWith('文档/')) {
        "$name`n$body"
    } elseif ($name.EndsWith('.rs')) {
        [regex]::Matches($body, '(?m)^\s*//[/!].*$').Value -join "`n"
    }
    if ($document -match '(?i)(?:(?<![a-z])v\d{2,}|s\d+a\d+[a-z]?|(?<!\d)\d{2}\.\d+\.\d+\.\d+(?!\d))') {
        $issues.Add("$name 含不适用的版本标识，请核对文件内容")
    }
    if ($name -match '\.md$') {
        foreach ($link in [regex]::Matches($body, '\]\(<?([^<>\r\n)]+)>?\)')) {
            Test-LocalReference $name $link.Groups[1].Value
        }
    }
    if ($name -in 'server.example.json','文档/示例/最小配置.json') {
        $config = $body | ConvertFrom-Json
        foreach ($value in @($config.database,$config.run_directory,$config.pvf.path)) {
            if ($value -and ($value -match '^(?:[a-z]:|[\\/])|(^|[\\/])\.\.([\\/]|$)')) {
                $issues.Add("$name 示例路径必须位于实例内")
            }
        }
    }
}
if ($issues.Count) { throw ($issues -join [Environment]::NewLine) }
Write-Output "仓库检查通过，共 $($paths.Count) 个文件。材料许可仍需单独复核。"
