@echo off
setlocal
set "VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" exit /b 1
call "%VCVARS%" >nul
if errorlevel 1 exit /b 1
set "SRC=%~dp0src"
set "OUT=%~dp0dist\host-chain"
if not exist "%OUT%" mkdir "%OUT%"
pushd "%OUT%"
cl /nologo /std:c++17 /O2 /MT /EHsc /utf-8 /LD /I "%SRC%" "%SRC%\shop115.cpp" "%SRC%\categories.cpp" /link user32.lib gdi32.lib /DEF:"%SRC%\dinput8.def" /OUT:dinput8.dll
if errorlevel 1 goto done
if not exist ok mkdir ok
if not exist missing mkdir missing
if not exist noentry mkdir noentry
if not exist other-cwd mkdir other-cwd
cl /nologo /O2 /MT /EHsc /LD "%SRC%\test_client_host_fixture.cpp" /link /OUT:ok\ChineseLocalization.dll
if errorlevel 1 goto done
cl /nologo /O2 /MT /EHsc /LD /DHOST_NO_ENTRY "%SRC%\test_client_host_fixture.cpp" /link /OUT:noentry\ChineseLocalization.dll
if errorlevel 1 goto done
cl /nologo /std:c++17 /O2 /MT /EHsc "%SRC%\test_client_host_chain.cpp" /Fe:test_client_host_chain.exe
if errorlevel 1 goto done
copy /y dinput8.dll ok\dinput8.dll >nul
copy /y dinput8.dll missing\dinput8.dll >nul
copy /y dinput8.dll noentry\dinput8.dll >nul
test_client_host_chain.exe "%OUT%\ok\dinput8.dll" "%OUT%\other-cwd" ok
if errorlevel 1 goto done
test_client_host_chain.exe "%OUT%\missing\dinput8.dll" "%OUT%\other-cwd" missing
if errorlevel 1 goto done
test_client_host_chain.exe "%OUT%\noentry\dinput8.dll" "%OUT%\other-cwd" noentry
:done
set "RC=%ERRORLEVEL%"
popd
exit /b %RC%
