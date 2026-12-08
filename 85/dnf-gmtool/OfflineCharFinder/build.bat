@echo off
cd /d "%~dp0"

echo [1/2] Exporting and masking data from MySQL...
python export_data.py
if errorlevel 1 (
    echo Export failed!
    exit /b 1
)

echo [2/2] Compiling standalone C# offline tool...
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo .NET Framework 4.0 csc.exe not found!
    exit /b 1
)

"%CSC%" /nologo /utf8output /target:winexe /optimize+ /platform:anycpu ^
  /out:"OfflineCharFinder.exe" ^
  /resource:"chars_data.tsv.gz" ^
  /reference:System.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  Program.cs

if errorlevel 1 (
    echo Compile failed!
    exit /b 1
)

echo Done! Output: %~dp0OfflineCharFinder.exe
