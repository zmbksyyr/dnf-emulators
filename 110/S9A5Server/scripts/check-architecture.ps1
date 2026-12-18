#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$issues = [Collections.Generic.List[string]]::new()

# Cargo 返回原包名，依赖重命名和平台条件均不会改变检查范围。
$allowed = @{
    's9a5'           = @('s9-application', 's9-wire')
    's9-application' = @('s9-game', 's9-resources', 's9-store', 's9-wire')
    's9-game'        = @('s9-resources')
    's9-resources'   = @()
    's9-wire'        = @('s9-game', 's9-resources')
    's9-store'       = @('s9-game')
}

function Test-PackageGraph($packages) {
    foreach ($name in $allowed.Keys) {
        if ($name -cnotin $packages.name) { $issues.Add("缺少工作区包 $name") }
    }
    foreach ($package in $packages) {
        $name = $package.name
        if (!$allowed.ContainsKey($name)) {
            $issues.Add("未登记的工作区包 $name")
            continue
        }
        $manifest = [IO.Path]::GetRelativePath($repo, $package.manifest_path).Replace('\','/')
        $expected = if ($name -eq 's9a5') { 'Cargo.toml' } else { "crates/$($name.Substring(3))/Cargo.toml" }
        if ($manifest -cne $expected) { $issues.Add("$name 清单应位于 $expected") }
        foreach ($dependency in $package.dependencies) {
            if ($dependency.kind -eq 'dev') { continue }
            $other = $dependency.name
            if (($dependency.path -or $allowed.ContainsKey($other)) -and $other -cnotin $allowed[$name]) {
                $issues.Add("$name 越层或未登记的本地依赖 $other")
            }
            if ($name -ne 's9-store' -and ($other -match 'sqlite' -or $dependency.features -match '^sqlite$')) {
                $issues.Add("SQLite 生产依赖只允许在存储层，发现 $name 引用 $other")
            }
        }
    }
}

function Test-SourceRule([string]$pattern, [string]$message) {
    $hit = [regex]::Match($source, '(?m)' + $pattern)
    if ($hit.Success) {
        $line = 1 + [regex]::Matches($source.Substring(0, $hit.Index), "`n").Count
        $issues.Add("$($path):$line $message")
    }
}

function Test-StoreAccess {
    # 先识别注释与普通/原始字符串，避免把注释和字符串里的 Rust 示例当成调用。
    $literals = @'
(?x)
  (?<comment> // [^\r\n]* | /\* (?s:.*?) \*/ )
| \br (?<hash>\#*) " (?<sql>(?s:.*?)) " \k<hash>
| " (?<sql> (?: [^"\\] | \\. )* ) "
'@
    # 收集本文件的导入别名和 type 别名，兼容成组导入及带生命周期的事务类型。
    $rust = [regex]::Replace($source, $literals, ' ')
    $types = @{ Connection = 'Connection'; Transaction = 'Transaction'; Savepoint = 'Savepoint' }
    $aliases = @'
(?x)
  \b (?<type>Connection|Transaction|Savepoint) \s+ as \s+ (?<alias>\w+)
| \b type \s+ (?<alias>\w+) \s* (?: <[^;=<>]*> \s* )? = \s*
  (?:(?: :: \s*)? rusqlite \s* :: \s*)? (?<type>Connection|Transaction|Savepoint) \b
'@
    foreach ($alias in [regex]::Matches($rust, $aliases)) {
        $types[$alias.Groups['type'].Value] += '|' + $alias.Groups['alias'].Value
    }
    $connection = "\b(?:$($types.Connection))\s*::"
    $transaction = "\b(?:$($types.Transaction)|$($types.Savepoint))\s*::(?:\s*<\s*'\w+\s*>\s*::)?"
    $tokens = $literals + @"
| (?<open> $connection \s* (?:open(?:_\w+)?|from_handle(?:_owned)?) \b )
| (?: \. | $connection ) \s* (?:transaction|transaction_with_behavior|unchecked_transaction) \s* \(
| (?: \. | $connection | $transaction ) \s* (?:savepoint|savepoint_with_name) \s* \(
| (?: \. | $transaction ) \s* (?:commit|rollback) \s* \(
| $transaction \s* (?:new|new_unchecked|with_name) \s* \(
| \bdiagnostics \s* :: \s* write \s* \(
"@
    foreach ($hit in [regex]::Matches($source, $tokens)) {
        if ($hit.Groups['comment'].Success) { continue }
        $message = '业务仓储不得自行控制事务。请用 Store::write、Store::snapshot 或复用传入的事务'
        if ($hit.Groups['open'].Success) {
            $message = '连接由 database 统一创建。请复用现有连接或使用 database::open_read_only'
        } elseif ($hit.Groups['sql'].Success) {
            $sql = $hit.Groups['sql'].Value
            if (!$hit.Groups['hash'].Success) {
                $sql = $sql -creplace '\\n', "`n" -creplace '\\[rt]', ' ' -creplace '\\"', '"'
            }
            # 识别带引号的序列表名，再跳过 SQL 注释、字面量和引号内的分号。
            $sql = $sql -replace '"sqlite_sequence"', 'sqlite_sequence' -replace '(\b(?:FROM|JOIN|INTO|UPDATE)\s+|\.)''sqlite_sequence''', '$1sqlite_sequence'
            $sql = $sql -replace '(?s)/\*.*?\*/|--[^\r\n]*|''(?:''''|[^''])*''|"(?:""|[^"])*"', ' '
            if ($path -notmatch '/migrations/' -and $sql -match '\bsqlite_sequence\b') {
                $message = '内部序列仅限 database 和 migrations 访问。建角请用 database::next_character_id'
            } elseif ($sql -notmatch '(?x)(?:^|;) \s* (?:
                (?:BEGIN(?:\s+(?:DEFERRED|IMMEDIATE|EXCLUSIVE))?|COMMIT|END|ROLLBACK)
                (?: \s+ TRANSACTION \b | \s* (?:;|$) )
              | (?:SAVEPOINT|RELEASE|ROLLBACK\s+TO) \s+
            )') { continue }
        }
        $line = 1 + [regex]::Matches($source.Substring(0, $hit.Index), "`n").Count
        $issues.Add("$($path):$line $message")
    }
}

function Test-LayerSource([string]$layer, [string]$base) {
    $entry = if ($layer -eq 'host') { 'main.rs' } else { 'lib.rs' }
    foreach ($file in Get-ChildItem -LiteralPath $base -Filter '*.rs' -File -Recurse) {
        $path = [IO.Path]::GetRelativePath($repo, $file.FullName).Replace('\','/')
        if ($path -cmatch "^$base/[^/]+\.rs$" -and $path -cne "$base/$entry") {
            $issues.Add("$path 不应在源码根目录平铺业务文件")
        }
        if ($path -match '/tests/|(?:/|_)tests\.rs$') { continue }
        $source = [IO.File]::ReadAllText($file.FullName)
        # 略去标准布局中的内联单元测试，保留代码行号。跨包集成测试位于 src 之外。
        $source = [regex]::Replace($source, '(?ms)^([ \t]*)#\[cfg\(test\)\]\s*(?:#\[[^\r\n]*\]\s*)*(?:mod|fn|impl)\s+[^\r\n;{]*\{.*?^\1\}', {
            param($m)
            return $m.Value -replace '[^\r\n]', ' '
        })
        $source = $source -creplace '(?m)^[ \t]*//.*$', ''
        if ($path -ceq "$base/$entry") {
            if ($layer -eq 'host') {
                Test-SourceRule '^\s*(?:pub(?:\([^)]*\))?\s+)?(?:fn\s+(?!main\b)|(?:struct|impl|enum|trait)\s+)' '程序入口只负责启动与退出'
            } else {
                if ($layer -eq 'application') {
                    $source = $source -creplace '(?m)^pub struct App \{', '{'
                }
                Test-SourceRule '^\s*(?:pub(?:\([^)]*\))?\s+)?(?:fn|impl|enum|trait|struct)\b' '独立业务实现应迁入所属目录'
            }
        }
        if ($path -match '/(?:common|utils|helpers)/') { $issues.Add("$path 请按具体职责命名") }
        Test-SourceRule 'include(?:_bytes|_str)?!\s*\([^;]*(?:/|")(?:(?:tests|fixtures)[\\/]|[^"]+\.(?:test|fixture)\.)' '正式代码不得嵌入测试数据'
        if ($source -match 'include_(?:bytes|str)!\s*\([^;]*(?:\.example\.json|/catalog\.json)') {
            # 样例只在 Debug 和测试分支编译。按缩进匹配显式标记的函数或表达式。
            $release = $source -creplace '(?ms)^([ \t]*)#\[cfg\((?:any\(debug_assertions, test\)|debug_assertions)\)\]\s*[^;{]+\{.*?^\1\}', ''
            if ($release -match 'include_(?:bytes|str)!\s*\([^;]*(?:\.example\.json|/catalog\.json)') {
                $issues.Add("$path 正式代码不得编入调试样例")
            }
        }
        Test-SourceRule '\bLOCAL_ACCOUNT_ID\b|\bcrate::app::|\bgame::(?:assets|island|solo|progress)::' '已移除的旧入口'
        if ($path -cne 'crates/application/src/handlers/accounts/mod.rs') {
            Test-SourceRule '\b(?:10_?001|0x2711)(?:[ui]\d+)?\b|\bAccountId\s*\(\s*\d' '固定账号只能在登录适配入口出现'
            if ($path -cnotmatch '^crates/application/src/bootstrap/') {
                Test-SourceRule '\bLOCAL_ACCOUNT\b' '业务应读取已绑定的账号身份'
            }
        }
        if ($layer -ne 'store') {
            Test-SourceRule '\b(?:sqlite(?:3)?|sqlx)::|\b(?:rusqlite|libsqlite3_sys)\b' 'SQLite 仅允许在存储层使用'
        }
        if ($layer -notin 'store','application','game') {
            Test-SourceRule '\b(?:s9_)?store::|\b(?:Store|[A-Za-z]*Repository)\b' '本层不能访问存储实现或仓储接口'
        }
        switch ($layer) {
            'host' {
                Test-SourceRule '\b(?:game|resources)::|\.(?:db|dispatch_routed)\b|\b(?:restore_asset_retry|restore_inventory_retry|restore_gear_retry)\b' '宿主通过应用层处理业务、存档和重传'
            }
            'application' {
                Test-SourceRule '(?i)\b(?:select\s+[^";]+?\s+from|insert\s+(?:or\s+\w+\s+)?into|delete\s+from|update\s+\w+\s+set|(?:create|alter|drop)\s+table)\b' '应用层禁止直接执行 SQL'
            }
            'game' {
                Test-SourceRule '\bpub\s+use\s+\w+\s+as\s+(?:assets|island|solo|progress)\b' '请使用当前领域名称'
                Test-SourceRule '\b(?:wire|store|application|management|network|net)::|\b(?:TcpStream|TcpListener|UdpSocket|SocketAddr|Store)\b' '领域层禁止依赖网络、管理接口、协议或存储实现'
            }
            'wire' {
                Test-SourceRule '\b(?:ClientSession|Session|Scene)\b|&\s*(?:''\w+\s+)?mut\s+(?:\w+::)*(?:Assets|Role|Item|Island|Run|Progress|Row)\b' '协议层禁止会话和可变领域状态'
            }
            'resources' {
                Test-SourceRule '\b(?:application|game|wire)::' '资源层不能引用其他业务库'
            }
            'store' {
                if (!$path.StartsWith("$base/database/")) { Test-StoreAccess }
                Test-SourceRule '(?i)\b(?:(?:create|alter|drop)\s+(?:unique\s+)?(?:table|index|view|trigger)\b|pragma\s+(?:application_id|user_version)\s*=)' '持久结构和版本变更应集中在 crates/store/migrations/ 的 SQL 脚本'
                Test-SourceRule '\b(?:application|resources|wire)::' '存储层只可依赖领域层'
            }
        }
    }
}

Push-Location -LiteralPath $repo
try {
    $metadata = cargo metadata --locked --offline --no-deps --format-version 1
    if ($LASTEXITCODE -ne 0) { throw 'Cargo metadata failed' }
    Test-PackageGraph ($metadata | ConvertFrom-Json).packages
    $removed = @(
        'src/app','src/gm','src/resource_cache'
        'crates/game/src/assets','crates/game/src/progress','crates/game/src/solo','crates/game/src/island'
        'crates/store/src/assets','crates/store/src/progress','crates/store/src/solo','crates/store/src/vendor'
    )
    foreach ($legacy in $removed) {
        if (Test-Path -LiteralPath $legacy) { $issues.Add("旧目录残留 $legacy") }
    }
    Test-LayerSource 'host' 'src'
    foreach ($name in $allowed.Keys) {
        if ($name -eq 's9a5') { continue }
        $layer = $name.Substring(3)
        Test-LayerSource $layer "crates/$layer/src"
    }
} finally {
    Pop-Location
}

if ($issues.Count) { throw ($issues -join [Environment]::NewLine) }
Write-Output '架构检查通过'
