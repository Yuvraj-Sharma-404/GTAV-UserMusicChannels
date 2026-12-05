@echo off
cd /d "%~dp0"
powershell -STA -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts_setup\ToggleOnline.ps1"
echo.
pause
