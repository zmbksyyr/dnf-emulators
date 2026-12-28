@echo off
setlocal EnableExtensions
chcp 936 >nul
cd /d "%~dp0"
set "ROOT=%~dp0.."
set "SRV=%ROOT%\Server\60ACT8.Server.exe"
set "DATA=%ROOT%\Server\runtime"
set "WEB=%~dp0webroot"
set "URL=http://127.0.0.1:6061/"

rem 注意：路径里有括号，本脚本不要用任何 ( ) 块，否则 cmd 解析会直接报“此时不应有 …”
rem 若 6061 已在监听（网页 GM 已运行），直接打开浏览器，不再重复启动
netstat -ano -p tcp | findstr /c:"127.0.0.1:6061" | findstr /c:"LISTENING" >nul 2>nul
if not errorlevel 1 goto :open

if not exist "%SRV%" goto :nosrv
if not exist "%DATA%\server.ini" goto :nodata
if not exist "%WEB%\index.html" goto :noweb

echo 正在启动 ACT8 网页 GM，默认地址 %URL% ，随后会自动打开浏览器...
start "ACT8网页GM服务" /min "%SRV%" --webgm --no-browser --data-dir "%DATA%" --port 6061 --web-root "%WEB%"
set "N=0"
:wait
netstat -ano -p tcp | findstr /c:"127.0.0.1:6061" | findstr /c:"LISTENING" >nul 2>nul
if not errorlevel 1 goto :open
set /a N+=1
if %N% GEQ 20 goto :timeout
timeout /t 1 /nobreak >nul
goto :wait

:open
echo 打开网页 GM：%URL%
start "" "%URL%"
exit /b 0

:nosrv
echo [错误] 未找到 ACT8 服务端：%SRV%
pause
exit /b 1

:nodata
echo [错误] 未找到 ACT8 运行目录：%DATA%\server.ini
pause
exit /b 1

:noweb
echo [错误] 未找到网页根目录：%WEB%\index.html
pause
exit /b 1

:timeout
echo [警告] 20 秒内没检测到 6061 端口，请查看最小化的“ACT8网页GM服务”窗口里的报错。
pause
exit /b 1
