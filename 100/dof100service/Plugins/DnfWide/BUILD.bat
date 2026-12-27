@echo off
rem Build DnfWide.dll into out\. MSVC x64.
setlocal
set "here=%~dp0"
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%I in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs (echo Visual Studio with C++ tools not found & exit /b 1)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out" mkdir "%here%out"
cl /nologo /O2 /LD /EHsc /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%DnfWide.cpp" /I "%here%." /Fo"%here%out\\" /Fe:"%here%out\DnfWide.dll" /link user32.lib kernel32.lib
exit /b %errorlevel%
