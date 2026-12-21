@echo off
rem Build everything into dist\ (console exe + Server + GM). See Tool\Build-Dist.ps1.
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tool\Build-Dist.ps1" -Root "%~dp0."
set "code=%errorlevel%"
if not "%code%"=="0" (echo. & echo BUILD FAILED, exit %code%)
if "%~1"=="" pause
exit /b %code%
