@echo off
rem Build DnfIme.dll into out\. "BUILD.bat test" also builds the replay test into out\test\.
setlocal
set "here=%~dp0"
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%I in (`"%vswhere%" -all -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs (echo Visual Studio with C++ tools not found & exit /b 1)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out\test" mkdir "%here%out\test"
pushd "%here%out"
cl /nologo /O2 /MT /LD /EHa /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE "%here%DnfIme.cpp" /Fe:DnfIme.dll /link user32.lib imm32.lib
set "rc=%errorlevel%"
if "%rc%"=="0" if /i "%~1"=="test" (
  cl /nologo /O2 /MT /LD /EHa /std:c++17 /utf-8 /W4 /DDNFIME_TEST /DUNICODE /D_UNICODE "%here%DnfIme.cpp" /Fe:test\DnfIme_test.dll /link user32.lib imm32.lib || set "rc=1"
  cl /nologo /O2 /MT /EHa /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%test\ImeReplay.cpp" /Fe:test\ImeReplay.exe /link user32.lib imm32.lib /DYNAMICBASE:NO /BASE:0x200000000 || set "rc=1"
)
del /q *.obj *.exp *.lib test\*.obj test\*.exp test\*.lib 2>nul
popd
exit /b %rc%
