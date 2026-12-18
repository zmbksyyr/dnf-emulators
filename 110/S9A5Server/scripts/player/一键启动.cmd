@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
title S9A5Server - {{VERSION}}
chcp 65001 >nul
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File ".\Server\Start.ps1"
set "result=%errorlevel%"
if not "%result%"=="0" pause
popd
exit /b %result%
