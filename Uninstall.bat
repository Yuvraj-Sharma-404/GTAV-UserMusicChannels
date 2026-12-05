@echo off
cd /d "%~dp0"
powershell -STA -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts_setup\Uninstall.ps1"
echo.
pause
