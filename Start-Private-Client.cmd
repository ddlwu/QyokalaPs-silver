@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Start-Private-Client.ps1" %*
if errorlevel 1 pause
