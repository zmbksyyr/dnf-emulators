@echo off
cd /d "%~dp0"
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
"%CSC%" /nologo /target:winexe /codepage:65001 /out:"%~dp0ACT8Ò»¼üµÇÂ¼Æ÷V1.0.exe" /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.Xml.dll "%~dp0src\Program.cs" "%~dp0src\CloudDeploy.cs"
if errorlevel 1 goto fail
echo BUILD OK
exit /b 0
:fail
echo BUILD FAILED
pause
exit /b 1
