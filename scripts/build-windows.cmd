@echo off
rem Builds ModLoader.drive for Windows x64 Release.
rem Usage: scripts\build-windows.cmd [-FrameworkDependent] [-SkipTests]
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-windows.ps1" %*
if errorlevel 1 (
    echo.
    echo Build failed.
    exit /b 1
)
