@echo off
cd /d %~dp0
dotnet build src\FreshRoot\FreshRoot.csproj -c Release
pause
