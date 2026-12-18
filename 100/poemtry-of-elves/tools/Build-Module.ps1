[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('ServerManager', 'GmWeb')][string]$Target,
    [switch]$NoPause
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$moduleRoot = Join-Path $repoRoot $Target
$logPath = Join-Path $moduleRoot 'build.log'
$buildExit = 1
$buildDrive = $null
$locationPushed = $false
function Invoke-BuildStep {
    param([string]$CommandPath, [string[]]$CommandArgs)
    Write-Host ("> " + $CommandPath + " " + ($CommandArgs -join ' '))
    # Native tools may write progress to stderr. Their exit code determines success.
    $savedPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    try { & $CommandPath @CommandArgs 2>&1 | ForEach-Object {
        $line = $_.ToString()
        Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
        Write-Output $line
    } }
    finally { $ErrorActionPreference = $savedPreference }
    if ($LASTEXITCODE -ne 0) { throw ("构建命令失败，退出码：" + $LASTEXITCODE) }
}
function Find-Flutter {
    if ($env:FLUTTER_ROOT) {
        $configured = Join-Path $env:FLUTTER_ROOT 'bin\flutter.bat'
        if (-not (Test-Path -LiteralPath $configured)) { throw 'FLUTTER_ROOT 无效：找不到 bin\flutter.bat。' }
        return $configured
    }
    $command = Get-Command flutter -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    foreach ($candidate in @('D:\flutter\bin\flutter.bat', 'C:\flutter\bin\flutter.bat')) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    throw '找不到 Flutter SDK。请设置 FLUTTER_ROOT 为 SDK 目录，或将 flutter\bin 加入 PATH；Windows 编译还需要 Visual Studio C++ 桌面开发工具。'
}
function Repair-FlutterPluginLinks {
    # Junctions work without changing Windows Developer Mode or system policies.
    $metadataPath = Join-Path $moduleRoot '.flutter-plugins-dependencies'
    if (-not (Test-Path -LiteralPath $metadataPath)) { throw 'Flutter 未生成插件依赖列表，请查看 build.log。' }
    $metadata = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json
    $linkRoot = Join-Path $moduleRoot 'windows\flutter\ephemeral\.plugin_symlinks'
    New-Item -ItemType Directory -Path $linkRoot -Force | Out-Null
    foreach ($plugin in $metadata.plugins.windows) {
        if ($plugin.name -notmatch '^[a-zA-Z0-9_]+$') { throw '插件名无效，无法生成目录连接。' }
        $destination = Join-Path $linkRoot $plugin.name
        $packagePath = [System.IO.Path]::GetFullPath([string]$plugin.path).TrimEnd('\')
        if (-not (Test-Path -LiteralPath $packagePath -PathType Container)) { throw ("插件缓存目录不存在：" + $packagePath) }
        if (-not (Test-Path -LiteralPath $destination)) {
            New-Item -ItemType Junction -Path $destination -Target $packagePath | Out-Null
        }
    }
}

try {
    $workingRoot = $moduleRoot
    if ($Target -eq 'ServerManager') {
        # Flutter/CMake can corrupt non-ASCII source paths on Windows.
        # A temporary drive maps this project only; no files are moved or copied.
        $usedDrives = [System.IO.Directory]::GetLogicalDrives()
        foreach ($letter in [char[]]'ZYXWVUTSRQP') {
            $candidate = [string]$letter + ':\'
            if ($usedDrives -notcontains $candidate) {
                $buildDrive = [string]$letter + ':'
                & "$env:SystemRoot\System32\subst.exe" $buildDrive $repoRoot
                if ($LASTEXITCODE -ne 0) { $buildDrive = $null; throw '无法分配临时构建盘符，请查看系统是否限制了 subst。' }
                $workingRoot = Join-Path $candidate $Target
                break
            }
        }
        if ($null -eq $buildDrive) { throw 'P 到 Z 盘均已占用，无法分配临时构建盘符。' }
    }
    Push-Location -LiteralPath $workingRoot
    $locationPushed = $true
    [System.IO.File]::WriteAllText($logPath, ("Build " + $Target + " " + (Get-Date -Format s) + [Environment]::NewLine))
    if ($Target -eq 'ServerManager') {
        $flutterTool = Find-Flutter
        Invoke-BuildStep $flutterTool @('--version')
        $cachePath = Join-Path $moduleRoot 'build\windows\x64\CMakeCache.txt'
        if (Test-Path -LiteralPath $cachePath) {
            $cacheHome = Get-Content -LiteralPath $cachePath | Where-Object { $_ -like 'CMAKE_HOME_DIRECTORY:INTERNAL=*' }
            $expectedHome = 'CMAKE_HOME_DIRECTORY:INTERNAL=' + $buildDrive + '/' + $Target + '/windows'
            if ($cacheHome -and $cacheHome -ne $expectedHome) {
                # Only generated build/cache folders within this project are cleaned.
                foreach ($generated in @('build', '.dart_tool', 'windows\flutter\ephemeral')) {
                    $resolvedGenerated = [System.IO.Path]::GetFullPath((Join-Path $moduleRoot $generated))
                    if (-not $resolvedGenerated.StartsWith($moduleRoot.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) { throw '构建缓存路径超出项目目录，拒绝清理。' }
                }
                Invoke-BuildStep $flutterTool @('clean')
            }
        }
        try { Invoke-BuildStep $flutterTool @('pub', 'get') }
        catch {
            if ((Get-Content -LiteralPath $logPath -Raw) -notmatch 'requires symlink support') { throw }
            Write-Host '正在项目目录内生成 Flutter 插件连接，然后重试。'
            Repair-FlutterPluginLinks
            Invoke-BuildStep $flutterTool @('pub', 'get')
        }
        Repair-FlutterPluginLinks
        Invoke-BuildStep $flutterTool @('build', 'windows', '--release', '--no-pub')
        $outputDir = Join-Path $moduleRoot 'build\windows\x64\runner\Release'
        if (-not (Test-Path -LiteralPath (Join-Path $outputDir 'server_manager.exe'))) { throw '构建未生成 server_manager.exe。' }
        Write-Host '发布时请复制整个 Release 文件夹，包含 DLL 和 data，不能只复制 exe。'
    } else {
        $dotnetTool = Get-Command dotnet -ErrorAction SilentlyContinue
        if (-not $dotnetTool) { throw '找不到 dotnet，请安装 .NET 10 SDK 并加入 PATH。' }
        $sdks = & $dotnetTool.Source --list-sdks
        if ($LASTEXITCODE -ne 0 -or -not ($sdks -match '^10\.')) { throw '需要 .NET 10 SDK；仅安装运行时不能编译。' }
        Invoke-BuildStep $dotnetTool.Source @('build', 'GmWeb.csproj', '-c', 'Release')
        $outputDir = Join-Path $moduleRoot 'bin\Release\net10.0'
        if (-not (Test-Path -LiteralPath (Join-Path $outputDir 'GmWeb.exe'))) { throw '构建未生成 GmWeb.exe。' }
        Write-Host '发布时请复制整个输出目录。成长活动切换还需要仓库根目录的“成长活动保留”目录。'
    }
    Write-Host ("编译成功：" + $outputDir) -ForegroundColor Green
    $buildExit = 0
} catch {
    Write-Host ("编译失败：" + $_.Exception.Message) -ForegroundColor Red
    if (Test-Path -LiteralPath $logPath) { Add-Content -LiteralPath $logPath -Value $_.Exception.Message -Encoding UTF8 }
} finally {
    if ($locationPushed) { Pop-Location }
    if ($buildDrive) { & "$env:SystemRoot\System32\subst.exe" $buildDrive /d }
    Write-Host ("编译日志：" + $logPath)
    if (-not $NoPause) { [void](Read-Host '按回车关闭窗口') }
}
exit $buildExit
