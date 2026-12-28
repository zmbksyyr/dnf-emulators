@echo off
cd /d "%~dp0"
set "GCC=i686-w64-mingw32-gcc"
where %GCC% >nul 2>nul || set "GCC=D:\mingw32\bin\i686-w64-mingw32-gcc.exe"
"%GCC%" -shared -O2 -finput-charset=UTF-8 -fexec-charset=GBK -o act8qol.dll act8qol.c -luser32 -lgdi32 -lws2_32 -lmsimg32 -static-libgcc
if errorlevel 1 goto fail
echo BUILD OK: act8qol.dll
exit /b 0
:fail
echo BUILD FAILED
exit /b 1
