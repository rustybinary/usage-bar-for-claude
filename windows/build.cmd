@echo off
rem Builds Usage Bar for Claude for Windows, installs it for this user and starts it.
rem Usage: double-click this file, or run  windows\build.cmd  from a Command Prompt.
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo The .NET 8 SDK was not found. Install it with this command, then run this file again:
    echo     winget install Microsoft.DotNet.SDK.8
    pause
    exit /b 1
)

echo Compiling...
dotnet publish UsageBarForClaude.csproj -c Release -r win-x64 --self-contained true ^
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true -o publish
if errorlevel 1 (
    echo.
    echo The build failed. Copy the error lines above and share them.
    pause
    exit /b 1
)

set "DEST=%LOCALAPPDATA%\Programs\UsageBarForClaude"
echo Installing to %DEST%...
taskkill /im UsageBarForClaude.exe /f >nul 2>nul
timeout /t 1 /nobreak >nul
if not exist "%DEST%" mkdir "%DEST%"
copy /y "publish\UsageBarForClaude.exe" "%DEST%\" >nul
if errorlevel 1 (
    echo Couldn't copy the app to %DEST%.
    pause
    exit /b 1
)

start "" "%DEST%\UsageBarForClaude.exe"
echo Done. Look for it on the taskbar, left of the clock. Drag it to move it.
pause
