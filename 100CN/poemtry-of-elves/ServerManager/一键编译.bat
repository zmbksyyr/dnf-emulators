@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0..\tools\Build-Module.ps1" -Target ServerManager %*
exit /b %errorlevel%
