@echo off
rem Rabbit's Video Converter - Doppelklick-Build (siehe build.ps1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 (
  echo.
  echo Build fehlgeschlagen.
  pause
  exit /b 1
)
echo.
echo Fertig. Ergebnisse im Ordner "artifacts".
pause
