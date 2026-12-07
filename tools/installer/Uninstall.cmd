@echo off
if not exist "%~dp0uninstall.ps1" (
  echo Please extract the whole zip file first: right-click it and choose "Extract All".
  echo.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set RC=%ERRORLEVEL%
echo.
pause
exit /b %RC%
