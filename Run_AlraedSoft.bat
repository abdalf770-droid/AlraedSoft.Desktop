@echo off
title Alraed Soft ERP - Desktop Launcher
cd /d "%~dp0"

if exist "Publish\AlraedSoft.Desktop.exe" (
    echo Starting AlraedSoft.Desktop.exe...
    start "" "Publish\AlraedSoft.Desktop.exe"
    exit /b 0
)

where dotnet >nul 2>&1
if %errorlevel% neq 0 (
    echo [ERROR] .NET 8 SDK is not installed on this PC.
    echo Please install .NET 8 SDK from: https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)

echo Restoring NuGet packages and launching Alraed Soft ERP (.NET 8)...
dotnet run --project "AlraedSoft.Desktop\AlraedSoft.Desktop.csproj" -c Release
if %errorlevel% neq 0 (
    echo.
    echo [ERROR] Launch failed. Check errors above.
    pause
)
