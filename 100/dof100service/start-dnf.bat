@echo off
chcp 936 >nul
rem 极简 bat 登录器（照 115 FinishedLauncher 的思路）：
rem   不自己改 DNF.exe，复用成品包里已适配 37.9.13 的 ClientHost.exe（原生运行时），
rem   项目目录用 S9A1 服务端自己的 runtime\client-launch，连本机 127.0.0.1:7001/10019。
setlocal
set "ROOT=%~dp0"
set "CLIENT=D:\BaiduNetdiskDownload\100客户端-Y\DNF100-37.9.13.0.7z\DNF100"
set "HOST=D:\BaiduNetdiskDownload\100banben\service100\ClientRuntime\DNF100CN.ClientHost.exe"
if not "%~1"=="" set "CLIENT=%~1"
if not exist "%CLIENT%\DNF.exe" (echo 找不到 "%CLIENT%\DNF.exe" & pause & exit /b 1)
if not exist "%HOST%" (echo 找不到成品 ClientHost："%HOST%" & pause & exit /b 1)

whoami /groups | findstr /c:"S-1-16-12288" >nul
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

if not exist "%ROOT%Server\runtime\next-ready.json" (echo 服务端未就绪，请先运行 一键启动.bat / Server\START_SERVER.bat & pause & exit /b 1)
powershell -NoProfile -Command "if(-not (Get-NetTCPConnection -State Listen -LocalPort 7001 -EA 0)){exit 1}"
if errorlevel 1 (echo 服务端没在 127.0.0.1:7001 监听，请先启动服务端。 & pause & exit /b 1)

set "PROJ=%ROOT%Server\runtime\client-launch"
set "DNFCLIENT=%CLIENT%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$p=$env:PROJ; New-Item -ItemType Directory -Force (Join-Path $p 'runtime\config') | Out-Null; $o=[ordered]@{server=[ordered]@{channelListen='127.0.0.1:7001';advertiseIp='127.0.0.1'};protocol=[ordered]@{showBootstrapChannel=$true;gameOuterToken='de509f65e9ccaae621cb7278fc2b8e6c';gameUpperHeader='server16';gameUpperBodyCodec='plaintext';gameUpperClientBodyCodec='plaintext'};client=[ordered]@{directory=$env:DNFCLIENT;initialGamePort=0;localGmCommands=$true;nativePartyNotices=$true;nativeTownProfile140=$false}}; [IO.File]::WriteAllText((Join-Path $p 'runtime\config\instance.json'),($o|ConvertTo-Json -Depth 5),(New-Object Text.UTF8Encoding $false))"
if errorlevel 1 (echo 写 instance.json 失败 & pause & exit /b 1)

rem 成品登录器在客户端连上游戏端口后会注入"原生通知适配"补丁（成品包 DNF100CN.Launcher.Kernel.dll）。
rem 没有它客户端收到 0/23 也不切区（传送门进不去）。补丁器在后台等 DNF.exe 连上 10019 后自动打。
set "FINPKG=D:\BaiduNetdiskDownload\100banben\service100"
set "PATCHER=%ROOT%ClientTools\NativeNotifyPatch\bin\NativeNotifyPatch.exe"
if not exist "%PATCHER%" (
  echo 首次使用，编译 NativeNotifyPatch……
  dotnet build "%ROOT%ClientTools\NativeNotifyPatch\NativeNotifyPatch.csproj" -c Release -o "%ROOT%ClientTools\NativeNotifyPatch\bin" --nologo -v q
)
if exist "%PATCHER%" (
  powershell -NoProfile -Command "Start-Process -FilePath $env:PATCHER -ArgumentList $env:FINPKG,(Join-Path $env:PROJ 'native-notify'),'240' -WindowStyle Hidden"
) else (echo 警告：找不到 NativeNotifyPatch，传送门将无法切区)
echo 启动客户端……
start "" "%HOST%" --project "%PROJ%" --server-verified
endlocal
