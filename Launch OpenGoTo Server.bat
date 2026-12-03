@echo off
rem Builds the OpenGoTo server (if anything changed) and starts it in this window, then
rem opens the server page in the browser. Double-click to run. If the server is already running,
rem it is stopped first so the latest build starts. Close the window or press Ctrl+C to stop it.
rem Its data folder is %AppData%\OpenGoTo\server.
setlocal
cd /d "%~dp0"
title OpenGoTo server

set "APP=src\OpenGoTo.Server\bin\Release\net10.0\opengoto-server.exe"

rem The desktop app's phone remote uses the same port (8743).
tasklist /fi "imagename eq OpenGoTo.exe" /fo csv /nh 2>nul | "%SystemRoot%\System32\find.exe" /i "OpenGoTo.exe" >nul
if not errorlevel 1 (
    echo The OpenGoTo desktop app is running. Close it first: its phone remote uses the server's port.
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
tasklist /fi "imagename eq opengoto-server.exe" /fo csv /nh 2>nul | "%SystemRoot%\System32\find.exe" /i "opengoto-server.exe" >nul
if not errorlevel 1 (
    echo Stopping the OpenGoTo server that is already running...
    taskkill /f /im opengoto-server.exe >nul 2>nul
    rem Give Windows a moment to release the ports.
    "%SystemRoot%\System32\timeout.exe" /t 2 /nobreak >nul
)

echo Building the OpenGoTo server...
dotnet build src\OpenGoTo.Server -c Release -nologo -v quiet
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
