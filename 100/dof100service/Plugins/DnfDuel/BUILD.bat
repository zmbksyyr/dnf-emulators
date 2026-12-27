@echo off
rem Build DnfDuel.dll into out\.
setlocal
set "here=%~dp0"
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%I in (`"%vswhere%" -all -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs (echo Visual Studio with C++ tools not found & exit /b 1)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out" mkdir "%here%out"
pushd "%here%out"
cl /nologo /O2 /MT /LD /EHa /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE "%here%DnfDuel.cpp" /Fe:DnfDuel.dll /link user32.lib
set "rc=%errorlevel%"
del /q *.obj *.exp *.lib 2>nul
popd
exit /b %rc%
