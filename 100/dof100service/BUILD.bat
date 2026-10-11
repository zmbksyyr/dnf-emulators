@echo off
setlocal
set "entry_root=%~dp0"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%entry_root%BUILD.ps1" %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
