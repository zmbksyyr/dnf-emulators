@echo off
setlocal
set "VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" exit /b 1
call "%VCVARS%" >nul
if errorlevel 1 exit /b 1
set "SRC=%~dp0src"
set "OUT=%~dp0dist"
if not exist "%OUT%" mkdir "%OUT%"
pushd "%OUT%"
if "%~1"=="test" goto tests
cl /nologo /LD /O2 /MT /W4 /GS /utf-8 "%SRC%\chinese-input-probe.c" /Fe:ChineseInputProbe.dll /link /NOIMPLIB /DEF:"%SRC%\ChineseLocalization.def" user32.lib imm32.lib
goto done
:tests
cl /nologo /O2 /MT /W4 /WX /utf-8 "%SRC%\test-result-char.c" /Fe:test-result-char.exe
if errorlevel 1 goto done
test-result-char.exe
if errorlevel 1 goto done
cl /nologo /O2 /MT /W4 /utf-8 "%SRC%\test-encoding-trace.c" /Fe:test-encoding-trace.exe /link user32.lib imm32.lib
if errorlevel 1 goto done
test-encoding-trace.exe
if errorlevel 1 goto done
cl /nologo /O2 /MT /W4 /WX /utf-8 "%SRC%\test-wire-codepage.c" /Fe:test-wire-codepage.exe
if errorlevel 1 goto done
test-wire-codepage.exe
:done
set "RC=%ERRORLEVEL%"
popd
exit /b %RC%
