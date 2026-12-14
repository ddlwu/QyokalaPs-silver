@echo off
setlocal
cd /d "%~dp0"
dotnet run --project src\Qyokala.ClientTools -c Release -- %*
