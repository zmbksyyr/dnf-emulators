@echo off
setlocal
set "out=%~dp0..\build\installer"
if not exist "%out%" mkdir "%out%"
if errorlevel 1 exit /b 1
if not exist "%SystemRoot%\Microsoft.NET\Framework\v2.0.50727\csc.exe" (
  echo Missing .NET Framework 2.0 compiler. See installer\README.md.
  exit /b 2
)
"%SystemRoot%\Microsoft.NET\Framework\v2.0.50727\csc.exe" /nologo /target:exe /platform:x86 /out:"%out%\RSFeaturesSetup.exe" "%~dp0Installer.cs"
exit /b %errorlevel%
