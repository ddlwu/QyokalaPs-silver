@echo off
setlocal
cd /d "%~dp0"
if exist "target\release\qyokala-client-tools.exe" (
  "target\release\qyokala-client-tools.exe" %*
) else (
  cargo run --locked --release -p qyokala-client-tools -- %*
)
exit /b %errorlevel%
