@echo off
rem FreshRoot server start with a custom IP.
rem Edit server-ip.txt (same folder, one line, just the IP) to change it.
rem Default 127.0.0.1. The IP is passed as --game-ip and overrides
rem config.json publicAddress; listeners already bind all interfaces.
cd /d %~dp0
set SERVER_IP=127.0.0.1
if exist server-ip.txt (
  set /p SERVER_IP=<server-ip.txt
)
echo Starting FreshRoot server with IP %SERVER_IP% ...
if exist src\FreshRoot\bin\Release\net10.0\FreshRoot.dll (
  dotnet src\FreshRoot\bin\Release\net10.0\FreshRoot.dll run --game-ip %SERVER_IP%
) else (
  dotnet bin-prebuilt\FreshRoot.dll run --game-ip %SERVER_IP%
)
pause
