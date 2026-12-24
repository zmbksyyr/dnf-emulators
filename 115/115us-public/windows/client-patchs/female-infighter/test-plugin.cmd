@echo off
setlocal
if "%~2"=="" exit /b 2
set "FI115_TEST_DIRECTORY=%~f2"
if exist "%FI115_TEST_DIRECTORY%" exit /b 2
call "%~f1"
if errorlevel 1 exit /b 1
if not exist "%~dp0dist\FemaleInfighter115.dll" exit /b 2
if not exist "%~dp0dist\compiler-tmp" mkdir "%~dp0dist\compiler-tmp"
set "TMP=%~dp0dist\compiler-tmp"
set "TEMP=%TMP%"
pushd "%~dp0dist"
cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 ..\src\test_plugin.cpp /Fe:test_plugin.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
mkdir "%FI115_TEST_DIRECTORY%"
if errorlevel 1 goto failed
copy /b FemaleInfighter115.dll "%FI115_TEST_DIRECTORY%\FemaleInfighter115.dll" >nul
if errorlevel 1 goto failed
test_plugin.exe "%FI115_TEST_DIRECTORY%\FemaleInfighter115.dll"
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
popd
exit /b 0
:failed
popd
exit /b 1
