@echo off
setlocal
cd /d "%~dp0"
call "%~dp0Start-Rust-Server.cmd" --experimental-gate-port 31214 %*
exit /b %errorlevel%
