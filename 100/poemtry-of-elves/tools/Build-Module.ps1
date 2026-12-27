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
try {
    $workingRoot = $moduleRoot
    Push-Location -LiteralPath $workingRoot
    $locationPushed = $true
    [System.IO.File]::WriteAllText($logPath, ("Build " + $Target + " " + (Get-Date -Format s) + [Environment]::NewLine))
    if ($Target -eq 'ServerManager') {
        $dotnetTool = Get-Command dotnet -ErrorAction Stop
        Invoke-BuildStep $dotnetTool.Source @('build','Desktop\Glass.csproj','-c','Release','-o','WindowsApp','-p:NuGetAudit=false')
        $outputDir = Join-Path $moduleRoot 'WindowsApp'
        if (!(Test-Path -LiteralPath (Join-Path $outputDir '服务端管理器.exe'))) {throw '未生成服务端管理器。'}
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
    Write-Host ("编译日志：" + $logPath)
    if (-not $NoPause) { [void](Read-Host '按回车关闭窗口') }
}
exit $buildExit
