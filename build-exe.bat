@echo off
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
if not exist "%CSC%" (
    echo ERROR: csc.exe not found under %SystemRoot%\Microsoft.NET\Framework64 or Framework
    pause
    exit /b 1
)
taskkill /F /IM yoga-lite.exe >nul 2>&1
if not errorlevel 1 ping -n 2 127.0.0.1 >nul
echo Compiling standalone native yoga-lite.exe ...
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.ServiceProcess.dll /out:"%~dp0yoga-lite.exe" "%~dp0yoga-lite.cs"
if errorlevel 1 (
    echo Compile FAILED.
    pause
    exit /b 1
)
echo Compile OK: "%~dp0yoga-lite.exe"
start "" "%~dp0yoga-lite.exe"
