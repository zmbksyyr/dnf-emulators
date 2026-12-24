@echo off
chcp 65001 >nul
rem 编译独立自更新版外网登录器（net48，Win7 可运行的单 exe），产物在 ..\成品\DNF100登录器.exe
setlocal
cd /d "%~dp0"
dotnet build "DnfLoginCore\DnfLoginCore.csproj" -c Release --nologo -v q
if errorlevel 1 (echo 编译失败 & pause & exit /b 1)
if not exist "..\成品" mkdir "..\成品"
copy /y "DnfLoginCore\bin\Release\net48\DNF100登录器.exe" "..\成品\DNF100登录器.exe" >nul
if errorlevel 1 (echo 复制失败 & pause & exit /b 1)
echo 完成：%CD%\..\成品\DNF100登录器.exe
pause
