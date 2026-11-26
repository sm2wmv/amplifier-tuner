@echo off
if not exist "%~dp0bin\AmplifierTuner.exe" (
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
  if errorlevel 1 exit /b 1
)
start "" "%~dp0bin\AmplifierTuner.exe"
