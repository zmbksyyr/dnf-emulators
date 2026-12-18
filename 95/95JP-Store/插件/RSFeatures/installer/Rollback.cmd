@echo off
setlocal
set "stage=%~dp0..\build\installer"
if not exist "%stage%\RSFeaturesSetup.exe" (
  echo Source reference only. Run build-installer.cmd first. See README.md.
  exit /b 2
)
if not exist "%stage%\package.sha256" (
  echo No standalone runtime payload. Source archive cannot be installed. See README.md.
  exit /b 2
)
"%stage%\RSFeaturesSetup.exe" --rollback %*
set "rc=%errorlevel%"
if not "%rc%"=="0" echo Rollback failed. Review the source reference README and generated log.
if "%RSFEATURES_NONINTERACTIVE%"=="1" exit /b %rc%
pause
exit /b %rc%
