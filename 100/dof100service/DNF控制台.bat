@echo off
chcp 936 >nul
rem DNF100 控制台入口：启停我方服务端、启动游戏（精简版启动器安装 TCLS/回环/native-notify）都在控制台里做。
rem 控制台必须经 dotnet 宿主运行：由新编译的 exe 拉起的客户端/启动器会异常或 TP 报 540。
rem 控制台源码在 DnfConsole\，源码比产物新时自动重新编译。
setlocal
set "ROOT=%~dp0"
set "DLL=%ROOT%artifacts\DnfConsole\DnfConsole.dll"
powershell -NoProfile -Command "$e=$env:DLL; $src=Get-ChildItem -LiteralPath (Join-Path $env:ROOT 'DnfConsole') -Recurse -File | ? { $_.Extension -in '.cs','.csproj','.manifest','.bin' -and $_.FullName -notmatch '\\obj\\|\\bin\\' }; if(-not (Test-Path -LiteralPath $e) -or ($src | ? LastWriteTime -gt (Get-Item -LiteralPath $e).LastWriteTime)){exit 1}"
if errorlevel 1 (
  echo 编译控制台……
  if exist "%ROOT%artifacts\DnfConsole" rmdir /s /q "%ROOT%artifacts\DnfConsole"
  dotnet build "%ROOT%DnfConsole\DnfConsole.csproj" -c Release -o "%ROOT%artifacts\DnfConsole" --nologo -v q
  if errorlevel 1 (echo 控制台编译失败 & pause & exit /b 1)
)
rem 以管理员身份运行（弹一次权限确认），隐藏 dotnet 的黑窗口，只显示控制台界面。
powershell -NoProfile -Command "Start-Process -FilePath dotnet -ArgumentList ('\"' + $env:DLL + '\"') -WorkingDirectory $env:ROOT -Verb RunAs -WindowStyle Hidden"
endlocal
