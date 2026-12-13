@echo off
chcp 65001 >nul
call "%~dp0GmWeb\一键编译.bat" %*
exit /b %errorlevel%
