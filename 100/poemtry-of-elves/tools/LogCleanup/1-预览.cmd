@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Cleanup.ps1" -Mode Preview
pause
