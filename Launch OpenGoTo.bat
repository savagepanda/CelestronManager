@echo off
rem Builds OpenGoTo (if anything changed) and starts it. Double-click to run.
setlocal
cd /d "%~dp0"

set "APP=src\OpenGoTo.App\bin\Release\net10.0-windows\OpenGoTo.exe"

tasklist /fi "imagename eq OpenGoTo.exe" 2>nul | "%SystemRoot%\System32\find.exe" /i "OpenGoTo.exe" >nul
if not errorlevel 1 (
    echo OpenGoTo is already running. Close it first to start the latest version.
    pause
    exit /b 1
)

where dotnet >nul 2>nul
if errorlevel 1 (
    echo The .NET SDK was not found. Install the .NET 10 SDK from https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

echo Building OpenGoTo...
dotnet build src\OpenGoTo.App -c Release -nologo -v quiet
if errorlevel 1 (
    echo.
    echo The build failed - see the messages above.
    pause
    exit /b 1
)

start "" "%APP%"
endlocal
