@echo off
cd /d "%~dp0"
dotnet publish launcher_src\Launcher.csproj -c Release -r win-x64 --self-contained true
