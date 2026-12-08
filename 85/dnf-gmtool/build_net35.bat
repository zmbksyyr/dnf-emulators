@echo off
setlocal EnableExtensions

echo [0/3] Closing any running GmTool instances...
taskkill /F /T /IM GmTool.exe >nul 2>&1
taskkill /F /T /IM GmTool.Tests.exe >nul 2>&1
ping -n 2 127.0.0.1 >nul

set "ROOT=%~dp0"
set "MSBUILD="

if exist "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"
if not defined MSBUILD if exist "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe"
if not defined MSBUILD if exist "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
if not defined MSBUILD if exist "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"

if not defined MSBUILD (
  echo [ERROR] MSBuild.exe not found.
  exit /b 1
)

echo [1/3] Building GmTool.sln (Release / x86 / .NET Framework 3.5)...
"%MSBUILD%" "%ROOT%GmTool.sln" /m /t:Build /p:Configuration=Release /p:Platform=x86
if errorlevel 1 exit /b 1

echo [2/3] Running GmTool.Tests.exe...
"%ROOT%src\GmTool.Tests\bin\Release\GmTool.Tests.exe"
if errorlevel 1 exit /b 1

echo [3/3] Staging portable output to dist\GmTool...
set "DIST=%ROOT%dist\GmTool"
if not exist "%DIST%" mkdir "%DIST%"
if not exist "%DIST%\config" mkdir "%DIST%\config"
if not exist "%DIST%\config\pvfCache" mkdir "%DIST%\config\pvfCache"
if not exist "%DIST%\config\iconCache" mkdir "%DIST%\config\iconCache"
if not exist "%DIST%\log" mkdir "%DIST%\log"

set "CFG_BAK="
if exist "%DIST%\config\config.json" (
  set "CFG_BAK=%TEMP%\gmtool_dist_config.json"
  copy /y "%DIST%\config\config.json" "%TEMP%\gmtool_dist_config.json" >nul
)

copy /y "%ROOT%src\GmTool.Host\bin\Release\GmTool.exe" "%DIST%\" >nul
copy /y "%ROOT%src\GmTool.Host\bin\Release\GmTool.Core.dll" "%DIST%\" >nul
copy /y "%ROOT%src\GmTool.Host\bin\Release\MySql.Data.dll" "%DIST%\" >nul
copy /y "%ROOT%src\GmTool.Host\bin\Release\Newtonsoft.Json.dll" "%DIST%\" >nul
copy /y "%ROOT%src\GmTool.Host\bin\Release\Renci.SshNet.dll" "%DIST%\" >nul
copy /y "%ROOT%vendor\miniblink\node.dll" "%DIST%\" >nul
xcopy /e /i /y /q "%ROOT%vendor\mysql55" "%DIST%\tools\mysql55" >nul
xcopy /e /i /y /q "%ROOT%vendor\mysql57" "%DIST%\tools\mysql57" >nul

if exist "%DIST%\frontend" rmdir /s /q "%DIST%\frontend"
xcopy /e /i /y /q "%ROOT%frontend" "%DIST%\frontend" >nul
xcopy /e /i /y /q "%ROOT%config" "%DIST%\config" >nul
if defined CFG_BAK if exist "%CFG_BAK%" (
  copy /y "%CFG_BAK%" "%DIST%\config\config.json" >nul
  del /q "%CFG_BAK%" >nul 2>&1
)
if exist "%ROOT%登录器配置" xcopy /e /i /y /q "%ROOT%登录器配置" "%DIST%\登录器配置" >nul

echo.
echo [SUCCESS] Build and staging completed: %DIST%
endlocal