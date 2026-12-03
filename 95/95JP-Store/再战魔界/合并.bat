@echo off
setlocal
cd /d "%~dp0"

call :join "PVF\Script无魔改.pvf"
call :join "PVF\Script魔改.pvf"
call :join "EXE\DNF95__h2_20261003.exe"

echo.
echo 生成完毕，可核对 SHA256：
certutil -hashfile "Script无魔改.pvf" SHA256
certutil -hashfile "Script魔改.pvf" SHA256
certutil -hashfile "DNF95__h2_20261003.exe" SHA256
pause
exit /b 0

:join
set "TARGET=%~1"
if exist "%TARGET%" (
  echo %TARGET% 已存在，跳过。
  exit /b 0
)
copy /b "%TARGET%.001"+"%TARGET%.002" "%TARGET%" >nul
if errorlevel 1 (
  echo 合并失败：%TARGET%
  pause
  exit /b 1
)
echo 已生成 %TARGET%
exit /b 0
