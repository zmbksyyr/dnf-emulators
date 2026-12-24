@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0..\.."
set "VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" exit /b 2
call "%VCVARS%" >nul
if errorlevel 1 exit /b 2
set "SRC=%~dp0src"
set "OUT=%~dp0dist"
if not exist "%OUT%" mkdir "%OUT%"
pushd "%OUT%"
cl /nologo /LD /O2 /MT /W4 /WX /GS /utf-8 "%SRC%\item-obtain-text.c" /Fe:ItemObtainText.dll /link /NOIMPLIB
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /W4 /WX /GS /utf-8 "%SRC%\selftest.c" /Fe:selftest.exe
if errorlevel 1 exit /b 1
popd
exit /b 0
