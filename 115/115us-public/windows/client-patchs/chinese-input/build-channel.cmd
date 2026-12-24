@echo off
setlocal
set "VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" exit /b 1
call "%VCVARS%" >nul
if errorlevel 1 exit /b 1
set "SRC=%~dp0src"
set "OUT=%~dp0dist\channel-names"
if not exist "%OUT%" mkdir "%OUT%"
pushd "%OUT%"
cl /nologo /LD /O2 /MT /W4 /GS /utf-8 "%SRC%\channel-name-repair.c" /Fe:ChannelNameRepair.dll /link /NOIMPLIB user32.lib
set "RC=%ERRORLEVEL%"
popd
exit /b %RC%
