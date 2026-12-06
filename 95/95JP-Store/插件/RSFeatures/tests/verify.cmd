@echo off
setlocal
cd /d "%~dp0.."
where cl >nul 2>nul
if not errorlevel 1 goto tests
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" exit /b 2
for /f "usebackq delims=" %%I in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%I"
if not defined VSROOT exit /b 2
call "%VSROOT%\VC\Auxiliary\Build\vcvars32.bat"
if errorlevel 1 exit /b 2
:tests
python tests\verify_stats_throttle.py
if errorlevel 1 exit /b 1
python tests\verify_resize.py
if errorlevel 1 exit /b 1
python tests\verify_hud_binding.py
if errorlevel 1 exit /b 1
for %%T in (stats_harness resize_harness hud_binding_harness) do (
 cl /nologo /utf-8 /EHsc /std:c++17 /W3 /WX "build\tests\%%T.cpp" /Fo"build\tests\%%T.obj" /Fe"build\tests\%%T.exe"
 if errorlevel 1 exit /b 1
 "build\tests\%%T.exe"
 if errorlevel 1 exit /b 1
)
exit /b 0
