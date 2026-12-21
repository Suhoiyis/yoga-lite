@echo off
setlocal
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo ERROR: csc.exe not found at %CSC%
    pause
    exit /b 1
)
taskkill /F /IM yoga-lite.exe >nul 2>&1
timeout /t 1 /nobreak >nul
echo Compiling standalone native yoga-lite.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.ServiceProcess.dll /out:"%~dp0yoga-lite.exe" "%~dp0yoga-lite.cs"
if errorlevel 1 (
    echo Compile FAILED.
    pause
    exit /b 1
)
echo Compile OK: "%~dp0yoga-lite.exe"
start "" "%~dp0yoga-lite.exe"
