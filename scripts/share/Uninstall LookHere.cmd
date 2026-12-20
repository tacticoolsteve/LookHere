@echo off
title LookHere Uninstaller
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall-lookhere.ps1"
echo.
pause
