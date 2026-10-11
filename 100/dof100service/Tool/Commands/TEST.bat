@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
if "%~1"=="" goto basic
call "%entry_root%Server\Next\TEST.bat" %*
set "entry_result=%errorlevel%"
goto completed
:basic
call "%entry_root%Server\Next\TEST.bat" --suite basic
set "entry_result=%errorlevel%"
:completed
popd
exit /b %entry_result%
