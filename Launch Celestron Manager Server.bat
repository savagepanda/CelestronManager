@echo off
rem Builds the Celestron Manager server (if anything changed) and starts it in this window, then
rem opens the server page in the browser. Double-click to run. If the server is already running,
rem it is stopped first so the latest build starts. Close the window or press Ctrl+C to stop it.
rem Its data folder is %AppData%\CelestronManager\server.
setlocal
cd /d "%~dp0"
title Celestron Manager server

set "APP=src\CelestronManager.Server\bin\Release\net10.0\celestron-manager-server.exe"

rem The desktop app's phone remote uses the same port (8743).
tasklist /fi "imagename eq CelestronManager.App.exe" /fo csv /nh 2>nul | "%SystemRoot%\System32\find.exe" /i "CelestronManager.App.exe" >nul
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

rem Stop a server that is already running (from here or elsewhere): it holds the ports, and the
rem build cannot replace its program while it runs. CSV output, since the table cuts long names.
tasklist /fi "imagename eq celestron-manager-server.exe" /fo csv /nh 2>nul | "%SystemRoot%\System32\find.exe" /i "celestron-manager-server.exe" >nul
if not errorlevel 1 (
    echo Stopping the Celestron Manager server that is already running...
    taskkill /f /im celestron-manager-server.exe >nul 2>nul
    rem Give Windows a moment to release the ports.
    "%SystemRoot%\System32\timeout.exe" /t 2 /nobreak >nul
)

echo Building the Celestron Manager server...
dotnet build src\CelestronManager.Server -c Release -nologo -v quiet
if errorlevel 1 (
    echo.
    echo The build failed - see the messages above.
    pause
    exit /b 1
)

"%APP%" --open-browser %*
echo.
echo The server has stopped.
pause
endlocal
