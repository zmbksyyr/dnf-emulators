@echo off
setlocal
call "%~dp0build_net35.bat"
if errorlevel 1 (
  echo [ERROR] Build or tests failed.
  pause
  exit /b 1
)
cd /d "%~dp0dist\GmTool"
start "" "GmTool.exe"
endlocal
