<#
  冒烟自测一键脚本（开发用，不随工具发布）。

  做的事：把 src\GmTool.Host\bin\Release 的最新编译结果 + 前端 + dist\GmTool\config 复制到 _冒烟测试\<Name>\，
          exe 改名 GmToolSmoke.exe（不会和正在用的 GmTool.exe 冲突），带 --smoke 参数自动跑一遍，
          最后打印 log\白屏诊断.log 里的 [SMOKE] / [ERROR] 行，截图在 _冒烟测试\<Name>\截图\。

  用法（先用 MSBuild 编译；别用 build_net35.bat，它第一步会 taskkill 掉正在用的 GmTool.exe）：
    powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1
        只看界面，不连库：依次点开每个页签截图 + 记录切换耗时
    powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -ConnectHost 192.168.200.131
        连接栏里的主机正好是这个 IP 才会点「连接」，再选第一个账号/角色（只读，不改库）。只填测试库！
    powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_interaction.js -ConnectHost 192.168.200.131
        跑交互脚本（右键菜单 / 弹窗 / 确认框 / 大表格滚动勾选 …）
    -Frontend 另一个前端目录   拿旧版前端做对比（例：..\grok制作_net35_备份_20261208_优化前\frontend）
    -Name 子目录名             多次对比时分开放（默认「当前」）
#>
param(
  [string]$ConnectHost = "",
  [string]$Script = "",
  [string]$Frontend = "",
  [string]$Name = "当前",
  [string]$Size = "1200x900",
  [int]$TimeoutSec = 240
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root "src\GmTool.Host\bin\Release"
$dest = Join-Path $root ("_冒烟测试\" + $Name)
$shots = Join-Path $dest "截图"
if (-not (Test-Path (Join-Path $bin "GmTool.exe"))) { throw "找不到编译结果，先用 MSBuild 编译 GmTool.sln（Release / x86）" }
if (-not $Frontend) { $Frontend = Join-Path $root "frontend" }
$cfg = Join-Path $root "dist\GmTool\config"
if (-not (Test-Path (Join-Path $cfg "config.json"))) { $cfg = Join-Path $root "config" }

if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
New-Item -ItemType Directory -Force $dest | Out-Null
Get-ChildItem $bin -File | Where-Object { $_.Extension -eq ".dll" -or $_.Extension -eq ".exe" } | Copy-Item -Destination $dest
Rename-Item (Join-Path $dest "GmTool.exe") "GmToolSmoke.exe"
Copy-Item -Recurse $Frontend (Join-Path $dest "frontend")
Copy-Item -Recurse $cfg (Join-Path $dest "config")
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $dest "config\window.txt")
$loginCfg = Join-Path $root "dist\GmTool\登录器配置"
if (Test-Path $loginCfg) { Copy-Item -Recurse $loginCfg (Join-Path $dest "登录器配置") }

$argText = '--smoke "' + $shots + '" --smoke-size ' + $Size
if ($ConnectHost) { $argText += ' --smoke-connect ' + $ConnectHost }
if ($Script) { $argText += ' --smoke-script "' + (Resolve-Path $Script).Path + '"' }

Write-Host "运行：GmToolSmoke.exe $argText"
$p = Start-Process -FilePath (Join-Path $dest "GmToolSmoke.exe") -ArgumentList $argText -WorkingDirectory $dest -PassThru
if (-not $p.WaitForExit($TimeoutSec * 1000)) {
  $p.Kill()
  Write-Warning "超过 $TimeoutSec 秒没结束，已关掉测试进程"
}

$log = Join-Path $dest "log\白屏诊断.log"
if (Test-Path $log) {
  Get-Content $log -Encoding UTF8 | Where-Object { $_ -match '\[SMOKE\]|\[ERROR\]|工作集|私有内存|CPU 时间|出错' }
}
Write-Host "截图：$shots"
