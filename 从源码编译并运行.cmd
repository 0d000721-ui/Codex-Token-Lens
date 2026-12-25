@echo off
setlocal
powershell.exe -NoLogo -NoProfile -File "%~dp0src\build.ps1" -Launch
if errorlevel 1 (
  echo Build failed. See the messages above.
  pause
  exit /b 1
)
endlocal
