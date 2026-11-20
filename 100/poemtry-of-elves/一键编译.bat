@echo off
echo 正在编译，请稍等……
dotnet build DnfServer.slnx -c Release
if errorlevel 1 (
echo 编译失败，把上面红字发我。
pause
exit /b 1
)
if not exist src\DnfServer.Host\bin\Release\net10.0\DnfServer.Host.dll (
echo 编译失败：没生成 DnfServer.Host.dll，把上面发我。
pause
exit /b 1
)
echo 编译成功。
echo 可以双击“一键启动-S4.bat”了。
pause
