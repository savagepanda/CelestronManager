@echo off
rem Builds the Celestron Manager server (if anything changed) and starts it in this window.
rem Double-click to run. It prints the server page's address (with the admin key); close the
rem window or press Ctrl+C to stop it. Its data folder is %AppData%\CelestronManager\server.
setlocal
cd /d "%~dp0"
title Celestron Manager server

set "APP=src\CelestronManager.Server\bin\Release\net10.0\celestron-manager-server.exe"

tasklist /fi "imagename eq celestron-manager-server.exe" 2>nul | "%SystemRoot%\System32\find.exe" /i "celestron-manager-server.exe" >nul
if not errorlevel 1 (
    echo The Celestron Manager server is already running. Stop it first to start the latest version.
    pause
    exit /b 1
)

rem The desktop app's phone remote uses the same port (8743).
tasklist /fi "imagename eq CelestronManager.App.exe" 2>nul | "%SystemRoot%\System32\find.exe" /i "CelestronManager.App.exe" >nul
if not errorlevel 1 (
    echo The Celestron Manager desktop app is running. Close it first: its phone remote uses the server's port.
    pause
    exit /b 1
)

where dotnet >nul 2>nul
if errorlevel 1 (
    echo The .NET SDK was not found. Install the .NET 10 SDK from https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

echo Building the Celestron Manager server...
dotnet build src\CelestronManager.Server -c Release -nologo -v quiet
if errorlevel 1 (
    echo.
    echo The build failed - see the messages above.
    pause
    exit /b 1
)

"%APP%" %*
echo.
echo The server has stopped.
pause
endlocal
