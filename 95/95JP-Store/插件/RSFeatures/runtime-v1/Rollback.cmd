@echo off
setlocal
"%~dp0RSFeaturesSetup.exe" --rollback %*
set "rc=%errorlevel%"
if not "%rc%"=="0" echo Setup failed. Send the log to your maintainer. .NET 2.0/3.5 is required.
if "%RSFEATURES_NONINTERACTIVE%"=="1" exit /b %rc%
pause
exit /b %rc%
