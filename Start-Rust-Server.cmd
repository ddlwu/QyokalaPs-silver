@echo off
setlocal
cd /d "%~dp0"
if exist "target\release\qyokala-server.exe" (
  "target\release\qyokala-server.exe" %*
) else (
  cargo run --locked --release -p qyokala-server -- %*
)
if errorlevel 1 pause
