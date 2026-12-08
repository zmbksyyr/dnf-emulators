# 版本号递增：日期_序号（20261208_1 → 当天再发布就是 20261208_2，换一天从 _1 开始）
# 用法：powershell -ExecutionPolicy Bypass -File devtools\bump_version.ps1 [-DryRun]
# 改的是 src\GmTool.Core\Utils\AppVersion.cs，改完要重新编译才生效。
param([switch]$DryRun)

$file = Join-Path $PSScriptRoot '..\src\GmTool.Core\Utils\AppVersion.cs'
$text = [IO.File]::ReadAllText($file, [Text.Encoding]::UTF8)
$m = [regex]::Match($text, 'Value = "(\d{8})_(\d+)"')
if (-not $m.Success) { throw "AppVersion.cs 里没找到版本号" }

$today = Get-Date -Format 'yyyyMMdd'
if ($m.Groups[1].Value -eq $today) { $n = [int]$m.Groups[2].Value + 1 } else { $n = 1 }
$old = "$($m.Groups[1].Value)_$($m.Groups[2].Value)"
$new = "${today}_$n"

if ($DryRun) { "当前 $old，下一个 $new（未修改）"; return }
$text = $text.Replace("Value = `"$old`"", "Value = `"$new`"")
[IO.File]::WriteAllText($file, $text, (New-Object Text.UTF8Encoding($false)))
"版本号 $old → $new（记得重新编译）"
