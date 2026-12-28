@echo off
cd /d "%~dp0"
dotnet build ACT8LauncherV10.csproj -c Release -o out
if errorlevel 1 goto fail
echo BUILD OK
exit /b 0
:fail
echo BUILD FAILED
pause
exit /b 1
