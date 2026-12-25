@echo off
rem Build DnfImeFix.dll (standalone IME composition-cancel guard + end-composition cleanup) into out\.
setlocal
set "here=%~dp0"
set "vs=D:\VS2022BuildTools"
if not exist "%vs%\VC\Auxiliary\Build\vcvars64.bat" (
  set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
  for /f "usebackq delims=" %%I in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out" mkdir "%here%out"
pushd "%here%out"
cl /nologo /O2 /LD /EHa /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%DnfImeFix.cpp" /Fe:DnfImeFix.dll /link kernel32.lib user32.lib
set "rc=%errorlevel%"
del /q *.obj *.exp *.lib 2>nul
popd
exit /b %rc%
