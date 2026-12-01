@echo off
setlocal

set "SCRIPT_DIR=%~dp0"
set "PUBLISHED_EXE=%SCRIPT_DIR%AntigravityUpdater.Desktop.exe"
set "CSPROJ=%SCRIPT_DIR%src\AntigravityUpdater.Desktop\AntigravityUpdater.Desktop.csproj"
set "RELEASE_EXE=%SCRIPT_DIR%src\AntigravityUpdater.Desktop\bin\Release\net11.0\AntigravityUpdater.Desktop.exe"

if exist "%PUBLISHED_EXE%" (
    start "" "%PUBLISHED_EXE%" %*
    exit /b 0
)

if not exist "%CSPROJ%" (
    echo Error: Could not find AntigravityUpdater.Desktop.exe or project in "%SCRIPT_DIR%".
    pause
    exit /b 1
)

where dotnet >nul 2>&1
if errorlevel 1 (
    echo Error: .NET SDK/runtime ^('dotnet'^) was not found in PATH.
    pause
    exit /b 1
)

dotnet build "%CSPROJ%" -c Release --nologo -v q
if errorlevel 1 (
    echo Error: Failed to build Antigravity Updater.
    pause
    exit /b 1
)

if exist "%RELEASE_EXE%" (
    start "" "%RELEASE_EXE%" %*
    exit /b 0
)

dotnet run --no-build -c Release --project "%CSPROJ%" -- %*
exit /b %errorlevel%
