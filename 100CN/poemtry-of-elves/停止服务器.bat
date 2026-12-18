@echo off
rem 停止服务器.bat
rem 双击后弹 UAC 提权，停掉服务端进程并等它真正退出
rem 用法：先双击本文件点“是”，看到已停止后再双击 一键编译.bat

net session >nul 2>&1
if %errorlevel% == 0 goto :admin
powershell -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b

:admin
echo 正在查找服务端进程...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$procs = Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'dotnet.exe' -and $_.CommandLine -like '*FreshRoot.dll*' }; if (-not $procs) { Write-Host '没有找到正在运行的服务端进程。' } else { $procs | ForEach-Object { Write-Host ('正在停止 PID ' + $_.ProcessId); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; $procs | ForEach-Object { $id = $_.ProcessId; Wait-Process -Id $id -Timeout 30 -ErrorAction SilentlyContinue; if (Get-Process -Id $id -ErrorAction SilentlyContinue) { Write-Host ('PID ' + $id + ' 30 秒内未退出。') } else { Write-Host ('PID ' + $id + ' 已退出。') } }; Write-Host '服务端已停止。' }"
echo.
pause
