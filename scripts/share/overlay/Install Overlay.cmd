@echo off
title LookHere Overlay Installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-overlay.ps1"
echo.
pause
