@echo off
setlocal
title ROUNDS Unlimited Continue - Windows Installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File "%~dp0installer.ps1"
if errorlevel 1 (
    echo.
    echo Installer exited with an error. Press any key to close...
    pause >nul
)
endlocal
