@echo off
cd /d %~dp0src\DnfServer.Host\bin\Release\net10.0
if not exist DnfServer.Host.dll (
echo 还没编译，先双击“一键编译.bat”。
pause
exit /b 1
)
echo 正在启动服务器（S4 模式）……
start "DnfServer-S4" cmd /c "dotnet DnfServer.Host.dll --game-ip 127.0.0.1 --port 7001 --protocol s4 --s4-encrypt-replies > server.log 2>&1"
timeout /t 10 /nobreak >nul
findstr /C:"starting. protocol=s4" server.log >nul 2>nul
if errorlevel 1 (
echo 启动失败，新服务没起来，看看 server.log：
type server.log 2>nul
pause
exit /b 1
)
netstat -ano | findstr ":7001" | findstr "LISTENING" >nul
if errorlevel 1 (
echo 服务起来了，但 7001 端口没监听，看看 server.log：
type server.log 2>nul
pause
exit /b 1
)
echo 启动成功，7001 已监听。
echo 服务器在另一个叫 DnfServer-S4 的窗口里跑，关那个窗口即停服，日志在 server.log。
pause
