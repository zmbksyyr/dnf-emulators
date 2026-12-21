@echo off
@chcp 65001 >nul
setlocal EnableExtensions DisableDelayedExpansion
set "hostExe=%~dp0Server\bin\Serve100.Host.exe"
set "localFile=%~dp0Server\runtime\data\players.sqlite3"
for %%D in ("%~dp0..\..") do set "baseDir=%%~fD"
set "referenceFile=%baseDir%\service100\runtime\data\players.sqlite3"
set "status=1"
set "copied="
set "failed="
if not exist "%hostExe%" goto missing
set "stamp="
for /f %%T in ('powershell.exe -NoProfile -NonInteractive -Command "Get-Date -Format yyyyMMdd-HHmmss"') do set "stamp=%%T"
if not defined stamp goto missing
set "out=%baseDir%\存档快照\%stamp%-%RANDOM%"
if exist "%out%" goto missing
echo 分别读取两边已提交的存档，保留原格式。不会合并角色，也不会替换运行库。
echo 为了取到最后一次游戏进度，建议先正常停服。
if not exist "%localFile%" goto reference
echo 正在复制 S9A1 存档...
"%hostExe%" --snapshot-players "%localFile%" "%out%\来自S9A1"
if errorlevel 1 (set "failed=1") else (set "copied=1")
:reference
if not exist "%referenceFile%" goto done
echo 正在复制 service100 存档...
"%hostExe%" --snapshot-players "%referenceFile%" "%out%\来自成品服"
if errorlevel 1 (set "failed=1") else (set "copied=1")
:done
if defined failed echo 有存档未能完成取档，请检查上方提示。
if not defined copied goto missing
if not defined failed set "status=0"
echo 输出位置 "%out%"
echo 每个来源单独一份 players.sqlite3，含账号资料，请勿外发。
echo 替换前须停止目标服务，移走备份旧库和同名侧文件。整库复制会替换全部账号和角色。
goto finish
:missing
echo 请检查程序、来源存档和输出路径。
echo "%hostExe%"
echo "%localFile%"
echo "%referenceFile%"
:finish
if /i "%~1"=="--no-pause" exit /b %status%
if defined copied start "" explorer.exe "%out%"
pause
exit /b %status%
