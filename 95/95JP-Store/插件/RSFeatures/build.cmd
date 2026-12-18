@echo off
setlocal
cd /d "%~dp0"
where msbuild >nul 2>nul
if not errorlevel 1 goto build
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" exit /b 2
for /f "usebackq delims=" %%I in (`"%VSWHERE%" -latest -products * -requires Microsoft.Component.MSBuild -property installationPath`) do set "VSROOT=%%I"
if not defined VSROOT exit /b 2
call "%VSROOT%\VC\Auxiliary\Build\vcvars32.bat"
if errorlevel 1 exit /b 2
:build
msbuild src\RS.vcxproj /t:Rebuild /p:Configuration=Release /p:Platform=Win32 /p:OutDir="%CD%\build\bin\\" /p:IntDir="%CD%\build\obj\\" /m /nologo
exit /b %errorlevel%
