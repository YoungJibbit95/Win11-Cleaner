@echo off
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo Bitte das .NET 10 SDK installieren: https://dotnet.microsoft.com/download/dotnet/10.0
  pause
  exit /b 1
)
dotnet run --project src\Win11Cleaner.App -c Release
if errorlevel 1 pause
