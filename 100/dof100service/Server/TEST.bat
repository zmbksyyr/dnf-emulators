@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
if "%~1"=="" goto validArguments
if not "%~1"=="--suite" goto invalidArguments
if not "%~2"=="basic" if not "%~2"=="full" goto invalidArguments
if "%~3"=="" goto validArguments
if not "%~2"=="full" goto invalidArguments
if not "%~3"=="--evidence-root" goto invalidArguments
if "%~4"=="" goto invalidArguments
if not "%~5"=="" goto invalidArguments
:validArguments
call "%task_root%BUILD.bat"
if errorlevel 1 goto failed
dotnet "%task_root%artifacts\bin\Serve100.Tests\release\Serve100.Tests.dll" --root "%task_root%." %*
set "taskExit=%errorlevel%"
popd
exit /b %taskExit%
:failed
popd
exit /b 1
:invalidArguments
echo Use TEST.bat [--suite basic^|full] [--evidence-root "readonly directory" for full] 1>&2
popd
exit /b 2
