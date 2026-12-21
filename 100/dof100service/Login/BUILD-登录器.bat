@echo off
chcp 65001 >nul
rem 编译外网登录器单文件 exe，产物在 dist\登录器\DNF100登录器.exe
setlocal
cd /d "%~dp0.."
dotnet publish "Login\Core\DnfLoginCore.csproj" -c Release -o "dist\登录器" --nologo -v q
if errorlevel 1 (echo 编译失败 & pause & exit /b 1)
echo 完成：%CD%\dist\登录器\DNF100登录器.exe
pause
