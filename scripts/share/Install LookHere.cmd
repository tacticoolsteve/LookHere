@echo off
title LookHere Installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-lookhere.ps1"
echo.
pause
