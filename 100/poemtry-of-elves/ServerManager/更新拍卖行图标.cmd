@echo off
setlocal
chcp 65001 >nul
pushd "%~dp0.."
dotnet run --project tools\BuildItemIcons\BuildItemIcons.csproj -c Release -p:NuGetAudit=false -- %*
set "rc=%errorlevel%"
popd
pause
exit /b %rc%
