@echo off
@chcp 65001 >nul
setlocal EnableExtensions DisableDelayedExpansion
set "server=%~dp0Server"
set "host=%server%\bin\Serve100.Host.exe"
set "local=%server%\runtime\data\next-local.db"
for %%F in ("%~dp0..\..") do set "homeDir=%%~fF"
set "native=%homeDir%\service100\runtime\data\players.sqlite3"
set "status=1"
if not exist "%host%" goto missing
if not exist "%native%" goto missing
set "stamp="
for /f %%T in ('powershell.exe -NoProfile -NonInteractive -Command "Get-Date -Format yyyyMMdd-HHmmss"') do set "stamp=%%T"
set "out=%homeDir%\存档互转结果\%stamp%-%RANDOM%"
if exist "%out%" goto failure
echo 本工具只生成副本。不会替换两边的运行存档。
echo [1/3] 正在把成品服角色转为 S9A1 存档...
"%host%" --convert-save import "%native%" "%server%" "%out%\给S9A1" >nul
if errorlevel 1 goto failure
echo [2/3] 正在把 S9A1 角色写入成品服副本...
if not exist "%local%" goto missing
"%host%" --convert-save export "%local%" "%native%" "%out%\给成品服" >nul
if errorlevel 1 goto failure
echo [3/3] 正在把刚导出的成品服副本转回 S9A1...
"%host%" --convert-save import "%out%\给成品服\players.sqlite3" "%server%" "%out%\合并回读" >nul
if errorlevel 1 goto failure
set "status=0"
echo 已完成。给S9A1 包含成品服角色，合并回读 包含两边匹配和追加后的角色。
echo 请先看每个目录中的 report.json。成品服副本含账号认证信息，请勿外发。
goto finish
:missing
echo 缺少文件，请检查路径
echo "%host%"
echo "%native%"
echo "%local%"
:failure
echo 转换未全部完成。已生成的目录会保留，请检查上方错误。
:finish
if defined out echo 输出位置 "%out%"
if /i "%~1"=="--no-pause" exit /b %status%
if defined out if exist "%out%\" start "" explorer.exe "%out%"
pause
exit /b %status%
