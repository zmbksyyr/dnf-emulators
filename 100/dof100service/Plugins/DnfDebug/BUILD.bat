@echo off
rem Build DnfAssist.dll (pickup/sell/disjoint/move) and DnfDebug.dll (kill and debug features) and RapidInputHelper.exe into out\.
setlocal
set "here=%~dp0"
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%I in (`"%vswhere%" -all -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs (echo Visual Studio with C++ tools not found & exit /b 1)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out" mkdir "%here%out"
pushd "%here%out"
cl /nologo /O2 /MT /LD /EHa /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%DnfDebug.cpp" /I "%here%." /Fe:DnfDebug.dll /link user32.lib kernel32.lib shell32.lib gdi32.lib imm32.lib
set "rc=%errorlevel%"
if "%rc%"=="0" cl /nologo /O2 /MT /LD /EHa /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE /DDNF_ASSIST "%here%DnfDebug.cpp" /I "%here%." /Fe:DnfAssist.dll /link user32.lib kernel32.lib shell32.lib gdi32.lib imm32.lib
if "%rc%"=="0" set "rc=%errorlevel%"
if "%rc%"=="0" cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%RapidInputHelper.cpp" /Fe:RapidInputHelper.exe /link user32.lib kernel32.lib /SUBSYSTEM:WINDOWS /ENTRY:wmainCRTStartup
if "%rc%"=="0" set "rc=%errorlevel%"
del /q *.obj *.exp *.lib 2>nul
popd
exit /b %rc%
