@echo off
setlocal
cd /d "%~dp0"

set ARCHIVE=再战魔界.7z
if exist "%ARCHIVE%" (
  echo %ARCHIVE% 已存在，请先移走或删除后再运行。
  pause
  exit /b 1
)

copy /b "再战魔界.7z.001"+"再战魔界.7z.002"+"再战魔界.7z.003"+"再战魔界.7z.004" "%ARCHIVE%"
if errorlevel 1 (
  echo 合并失败，请检查分卷文件是否齐全。
  pause
  exit /b 1
)

echo 合并完成：%ARCHIVE%
certutil -hashfile "%ARCHIVE%" SHA256
echo 请将上面的 SHA256 与 说明.txt 中的值核对一致。
pause
