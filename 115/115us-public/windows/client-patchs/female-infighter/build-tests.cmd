@echo off
setlocal
if "%~2"=="" (
  echo Usage: build-tests.cmd "env-x64.cmd" "generated-header-directory"
  exit /b 2
)
set "FI115_GENERATED=%~f2"
set "FI115_BINDINGS=%~f3"
for %%H in (bindings.generated.h hud.generated.h weapons.generated.h) do (
  if not exist "%FI115_BINDINGS%\%%H" (
    echo Missing generated input: "%FI115_BINDINGS%\%%H"
    exit /b 2
  )
)
call "%~f1"
if errorlevel 1 exit /b 1
if not exist "%FI115_GENERATED%\behavior.generated.h" exit /b 2
if not exist "%~dp0dist" mkdir "%~dp0dist"
if not exist "%~dp0dist\compiler-tmp" mkdir "%~dp0dist\compiler-tmp"
set "TMP=%~dp0dist\compiler-tmp"
set "TEMP=%TMP%"
pushd "%~dp0dist"
cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 /I ..\src /I "%FI115_BINDINGS%" /I "%FI115_GENERATED%" ..\src\behavior.cpp ..\src\test_behavior.cpp /Fe:test_behavior.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
test_behavior.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 /I ..\src /I "%FI115_BINDINGS%" ..\src\behavior.cpp ..\src\battle_state.cpp ..\src\test_battle_state.cpp /Fe:test_battle_state.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
test_battle_state.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 /I ..\src /I "%FI115_BINDINGS%" ..\src\behavior.cpp ..\src\native_abi.cpp ..\src\native_adapter.cpp ..\src\damage_buff.cpp ..\src\status_object.cpp ..\src\passive_status.cpp ..\src\skill_object.cpp ..\src\skill_registry.cpp ..\src\battle_state.cpp ..\src\pointer_hook.cpp ..\src\registrar_hook.cpp ..\src\call_hook.cpp ..\src\hud_renderer.cpp ..\src\test_native_abi.cpp /Fe:test_native_abi.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
test_native_abi.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 /I ..\src /I "%FI115_BINDINGS%" ..\src\native_abi.cpp ..\src\native_adapter.cpp ..\src\status_object.cpp ..\src\damage_buff.cpp ..\src\passive_status.cpp ..\src\behavior.cpp ..\src\test_status_object.cpp /Fe:test_status_object.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
test_status_object.exe
if errorlevel 1 goto failed
if not errorlevel 0 goto failed
if not "%~3"=="" (
  if not exist "%FI115_BINDINGS%\bindings.generated.h" goto failed
  cl /nologo /c /std:c++17 /O2 /MT /EHsc /W4 /WX /utf-8 /I ..\src /I "%FI115_BINDINGS%" /I "%FI115_BINDINGS%" ..\src\verified_image.cpp
  if errorlevel 1 goto failed
if not errorlevel 0 goto failed
)
popd
exit /b 0
:failed
popd
exit /b 1
