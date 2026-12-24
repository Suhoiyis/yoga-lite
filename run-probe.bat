@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0probe.ps1"
if errorlevel 1 (
    echo.
    echo Probe FAILED with exit code %errorlevel%.
    pause
    exit /b %errorlevel%
)
echo.
echo Probe finished. Result saved to %~dp0probe_result.txt
pause
