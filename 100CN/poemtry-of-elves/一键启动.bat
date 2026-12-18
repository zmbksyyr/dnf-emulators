@echo off
rem 一键启动.bat - 双击开服
rem 服务器 IP 写在同目录 server-ip.txt 里，只写一行 IP
rem 单机测试写 127.0.0.1，局域网联机写本机局域网 IP，云服写公网 IP
set DNF100_AUTH_BIND=0.0.0.0
cd /d %~dp0
set SERVER_IP=127.0.0.1
if exist server-ip.txt (
  set /p SERVER_IP=<server-ip.txt
)
echo 正在启动服务端，IP %SERVER_IP% ...
if exist src\FreshRoot\bin\Release\net10.0\FreshRoot.dll (
  dotnet src\FreshRoot\bin\Release\net10.0\FreshRoot.dll run --game-ip %SERVER_IP%
) else (
  echo 还没编译，先双击 一键编译.bat
)
pause
