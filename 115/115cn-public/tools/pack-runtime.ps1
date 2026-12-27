#requires -Version 7.0
# 从全新 publish 目录生成控制台的配套资源。不是在线更新包，不签名、不上传。
param([Parameter(Mandatory)][string] $Output, [string] $Source)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dest = [IO.Path]::GetFullPath($Output, $PWD.Path)
if (Test-Path -LiteralPath $dest) { throw '请指定不存在的输出目录。' }
$server = Join-Path $dest 'Server'
$helper = Join-Path $dest 'migration'
$options = @('-c','Release','-r','win-x64','--self-contained','true','-p:DebugType=None','-p:DebugSymbols=false')
if ($Source) { $options += @('--source', $Source, '-p:NuGetAudit=false') }
dotnet publish (Join-Path $root 'src/DNF115CN.Server') @options -o $server
if ($LASTEXITCODE) { throw '服务端发布失败。' }
dotnet publish (Join-Path $root 'tools/selfrepair-save') @options -o $helper
if ($LASTEXITCODE) { throw '存档工具发布失败。' }
foreach ($suffix in '.exe','.dll','.deps.json','.runtimeconfig.json') {
    Copy-Item -LiteralPath (Join-Path $helper "DnfSaveUpgrade$suffix") -Destination $server
}

# 五个业务程序集由外层 v2 签名包维护。只收录公开仓库中的配套配置，不收录现场参数。
$modules = 'Game','Persistence','Protocol','Pvf','Server' | ForEach-Object { "DNF115CN.$_.dll" }
foreach ($name in $modules + @('DNF115CN.Server.exe','Schema/BootstrapSchema.sql','coreclr.dll','e_sqlite3.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $server $name) -PathType Leaf)) { throw "缺失 $name" }
}
$config = @('adventure-protocol.json','ai-gateway.json','captured-local-servers.json',
    'channel_script_literal.txt','channel_script.txt','mist-dungeon-kinds.json','server.example.json',
    'shop-extra.json','town-areas.json','town-quest-context.json','weiyang-craft.json',
    'weiyang-loot.json','weiyang-protocol.json')
$file = Join-Path $dest 'runtime.zip'
$zip = [IO.Compression.ZipFile]::Open($file, 'Create')
try {
    foreach ($item in Get-ChildItem -LiteralPath $server -File -Recurse) {
        $name = [IO.Path]::GetRelativePath($server, $item.FullName).Replace('\','/')
        if ($name -in $modules) { continue }
        if ($item.LinkType -or $name -match '^(data|logs|ClientData)/|\.(db|sqlite|pem|pfx|key|pdb)$' -or
            ($name.StartsWith('config/') -and $name.Substring(7) -notin $config)) {
            throw '出现非发行文件，请检查独立构建目录。'
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.FullName, "Server/$name")
    }
} finally { $zip.Dispose() }
Get-Item -LiteralPath $file
