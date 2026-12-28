@echo off
chcp 936 >nul
cd /d "%~dp0"
where python >nul 2>nul
if errorlevel 1 goto nopython
set PYTHONIOENCODING=utf-8
python act8_shop.py serve 6062
exit /b
:nopython
echo 未找到 python，请先安装 Python 3.10+
pause
