@echo off
setlocal
set "entry_root=%~dp0"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
call "%entry_root%START_SERVER.bat" %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
