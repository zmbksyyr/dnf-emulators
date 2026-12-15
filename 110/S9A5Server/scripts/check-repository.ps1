#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$issues = [Collections.Generic.List[string]]::new()
$paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$files = git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard
if ($LASTEXITCODE) { throw '需要在已初始化的 Git 仓库中执行' }
foreach ($name in $files) { [void]$paths.Add($name) }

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
