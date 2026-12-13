@echo off
setlocal
cd /d "%~dp0"
if exist ".venv\Scripts\python.exe" (
  ".venv\Scripts\python.exe" -B server\world_server.py %*
) else (
  python -B server\world_server.py %*
)
if errorlevel 1 pause
