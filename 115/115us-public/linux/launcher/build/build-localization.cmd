@echo off
setlocal
if "%~1"=="" exit /b 2
where cl >nul 2>nul
if errorlevel 1 (
    if not exist "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" exit /b 2
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%i\VC\Auxiliary\Build\vcvars64.bat"
)
where cl >nul 2>nul
if errorlevel 1 exit /b 2
pushd "%~1"
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /utf-8 /EHsc /W4 /MT /LD "%~dp0..\native\localization\localization.cpp" /link /OUT:localization.dll bcrypt.lib
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /utf-8 /EHsc /W4 /MT "%~dp0..\native\localization\host.cpp" /Fe:localization-host.exe
if errorlevel 1 exit /b 1
popd
exit /b 0
