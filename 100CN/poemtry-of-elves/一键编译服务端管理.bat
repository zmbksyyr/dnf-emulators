@echo off
chcp 65001 >nul
call "%~dp0ServerManager\一键编译.bat" %*
exit /b %errorlevel%
