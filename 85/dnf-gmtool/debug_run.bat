@echo off
setlocal EnableExtensions
rem One-click debug: compile -> close every GM tool started from this project folder -> copy -> run GmToolDebug.exe.
rem Only processes whose exe lives under this folder are closed (other GMTool.exe elsewhere is left alone).
set "ROOT=%~dp0"
set "BIN=%ROOT%src\GmTool.Host\bin\Release"
set "RUN=%ROOT%_debug_run"

set "MSBUILD="
for %%E in (Enterprise Professional Community) do if not defined MSBUILD if exist "C:\Program Files\Microsoft Visual Studio\2022\%%E\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\%%E\MSBuild\Current\Bin\MSBuild.exe"
if not defined MSBUILD if exist "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"

if defined MSBUILD (
  echo Compiling...
  "%MSBUILD%" "%ROOT%GmTool.sln" /m /nologo /v:q /t:Build /p:Configuration=Release /p:Platform=x86
  if errorlevel 1 (
    echo [ERROR] Compile failed.
    pause
    exit /b 1
  )
) else (
  echo [WARN] MSBuild not found, using last compiled exe.
)

if not exist "%BIN%\GmTool.exe" (
  echo [ERROR] %BIN%\GmTool.exe not found.
  pause
  exit /b 1
)

echo Closing running GM tool...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$r=$env:ROOT; Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { try { $_.Kill(); $_.WaitForExit(3000) | Out-Null } catch {} }"
ping -n 2 127.0.0.1 >nul

if not exist "%RUN%" mkdir "%RUN%"
copy /y "%BIN%\GmTool.exe" "%RUN%\GmToolDebug.exe" >nul
copy /y "%BIN%\*.dll" "%RUN%\" >nul
if not exist "%RUN%\node.dll" copy /y "%ROOT%vendor\miniblink\node.dll" "%RUN%\" >nul
if not exist "%RUN%\tools\mysql57\mysqldump.exe" xcopy /e /i /y /q "%ROOT%vendor\mysql57" "%RUN%\tools\mysql57" >nul
if not exist "%RUN%\tools\mysql55\mysqldump.exe" xcopy /e /i /y /q "%ROOT%vendor\mysql55" "%RUN%\tools\mysql55" >nul

if exist "%RUN%\frontend" rmdir /s /q "%RUN%\frontend"
xcopy /e /i /y /q "%ROOT%frontend" "%RUN%\frontend" >nul

rem config only on first run, so DB / launcher settings changed in debug are kept
if not exist "%RUN%\config\config.json" (
  if exist "%ROOT%dist\GmTool\config" (
    xcopy /e /i /y /q "%ROOT%dist\GmTool\config" "%RUN%\config" >nul
  ) else (
    xcopy /e /i /y /q "%ROOT%config" "%RUN%\config" >nul
  )
)

rem launcher key folder (any root folder holding publickey.pem)
for /d %%D in ("%ROOT%*") do if exist "%%D\publickey.pem" xcopy /e /i /y /q "%%D" "%RUN%\%%~nxD" >nul

start "" /d "%RUN%" "%RUN%\GmToolDebug.exe"
endlocal
