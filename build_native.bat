@echo off
chcp 65001 >nul 2>&1
setlocal enabledelayedexpansion

REM ============================================================
REM  CS2ServerGUI Native DLL - Build Script
REM  Usage: build_native.bat [--clean]
REM ============================================================

set "PROJECT_DIR=%~dp0native"
set "OUTPUT=%PROJECT_DIR%\build\windows\x64\release\CS2ServerGUICore.dll"
set "DEPLOY=%~dp0build\publish\CS2ServerGUI\CS2ServerGUICore.dll"
set "XMAKE=C:\Program Files\xmake\xmake.exe"

echo ============================================================
echo   CS2ServerGUI Native DLL
echo ============================================================

if /i "%~1"=="--clean" (
    echo Cleaning...
    cd /d "%PROJECT_DIR%"
    "%XMAKE%" f -c -y >nul 2>&1
)

echo Building...
cd /d "%PROJECT_DIR%"
"%XMAKE%" f -c -y >nul 2>&1
"%XMAKE%" build
if %ERRORLEVEL% neq 0 (
    echo [ERROR] Build failed
    exit /b 1
)

echo Copying to plugin output...
copy /Y "%OUTPUT%" "%DEPLOY%" >nul
echo   -> %DEPLOY%

echo Done.
exit /b 0
