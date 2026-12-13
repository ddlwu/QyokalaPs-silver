@echo off
setlocal
cd /d "%~dp0"
if exist "publish\win-x64\Qyokala.Server.exe" (
  "publish\win-x64\Qyokala.Server.exe" %*
) else (
  dotnet run --project src\Qyokala.Server -c Release -- %*
)
if errorlevel 1 pause
