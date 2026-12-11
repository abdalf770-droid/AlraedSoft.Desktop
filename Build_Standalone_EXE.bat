@echo off
title Alraed Soft ERP - Build Standalone EXE
cd /d "%~dp0"

where dotnet >nul 2>&1
if %errorlevel% neq 0 (
    echo [ERROR] .NET 8 SDK is not installed on this PC.
    echo Download it once from: https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)

echo Building single-file self-contained Windows EXE (win-x64)...
dotnet publish "AlraedSoft.Desktop\AlraedSoft.Desktop.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "Publish"

if %errorlevel% neq 0 (
    echo.
    echo [ERROR] Build failed. Check the messages above.
    pause
    exit /b 1
)

echo.
echo [SUCCESS] Standalone EXE is ready at: %~dp0Publish\AlraedSoft.Desktop.exe
echo You can now copy the Publish folder or double-click AlraedSoft.Desktop.exe on any Windows 10/11 PC!
pause
