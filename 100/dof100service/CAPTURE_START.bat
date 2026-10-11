@echo off
setlocal
call "%~dp0START_SERVER.bat" %*
exit /b %errorlevel%
