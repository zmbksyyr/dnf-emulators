@echo off
"%SystemRoot%\Microsoft.NET\Framework\v2.0.50727\csc.exe" /nologo /target:exe /platform:x86 /out:"%~dp0..\RSFeaturesSetup.exe" "%~dp0Installer.cs"
exit /b %errorlevel%
