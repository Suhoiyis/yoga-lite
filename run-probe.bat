@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0probe.ps1"
echo.
echo Probe finished. Result saved to D:\yoga-lite\probe_result.txt
pause
