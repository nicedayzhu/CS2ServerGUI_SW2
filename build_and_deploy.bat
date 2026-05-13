@echo off
chcp 65001 >nul 2>&1
setlocal enabledelayedexpansion

REM ============================================================
REM  CS2ServerGUI - Build and Deploy
REM  Usage: build_and_deploy.bat [--no-build] [--clean]
REM ============================================================

REM ----- Configure: set your CS2 server path here -----
set "CS2_SERVER_PATH=F:\csgoserver_win\cs2"
REM -----------------------------------------------------

set "PLUGIN_NAME=CS2ServerGUI"
set "DEPLOY_PATH=%CS2_SERVER_PATH%\game\csgo\addons\swiftlys2\plugins\%PLUGIN_NAME%"
set "PROJECT_DIR=%~dp0"
set "PUBLISH_DIR=%PROJECT_DIR%build\publish\%PLUGIN_NAME%"

set "NO_BUILD=0"
set "DO_CLEAN=0"

:parse_args
if "%~1"=="" goto :check_server
if /i "%~1"=="--no-build" set "NO_BUILD=1"
if /i "%~1"=="--clean"   set "DO_CLEAN=1"
shift
goto :parse_args

:check_server
echo.
echo ============================================================
echo   CS2ServerGUI - Build and Deploy
echo ============================================================
echo   Server Path : %CS2_SERVER_PATH%
echo   Deploy Path : %DEPLOY_PATH%
echo   Project Dir : %PROJECT_DIR%
echo ============================================================
echo.

if not exist "%CS2_SERVER_PATH%" (
    echo [WARNING] Server path not found: %CS2_SERVER_PATH%
    echo   Edit CS2_SERVER_PATH in this script.
    set /p "CONTINUE=Build only without deploy? (Y/N): "
    if /i not "!CONTINUE!"=="Y" exit /b 1
)

REM ===== Build =====
if "%NO_BUILD%"=="1" (
    echo [SKIP] Build skipped.
    goto :deploy
)

echo [1/4] Restoring packages...
dotnet restore "%PROJECT_DIR%CS2ServerGUI.csproj"
if %ERRORLEVEL% neq 0 (
    echo [ERROR] dotnet restore failed.
    exit /b 1
)

echo.
echo [2/4] Building native DLL...
call "%PROJECT_DIR%native\build_native.bat"
if %ERRORLEVEL% neq 0 (
    echo [ERROR] Native build failed.
    exit /b 1
)

echo.
echo [3/4] Publishing Release build...
dotnet publish "%PROJECT_DIR%CS2ServerGUI.csproj" -c Release --no-restore
if %ERRORLEVEL% neq 0 (
    echo [ERROR] dotnet publish failed.
    exit /b 1
)

echo.
echo [OK] Build output: %PUBLISH_DIR%

REM ===== Deploy =====
:deploy
if not exist "%CS2_SERVER_PATH%" (
    echo.
    echo [SKIP] Deploy directory not found, skipping deploy.
    goto :done
)

if "%DO_CLEAN%"=="1" (
    echo.
    echo [3/3] Cleaning old files...
    if exist "%DEPLOY_PATH%" (
        rmdir /s /q "%DEPLOY_PATH%"
        echo   -> Removed: %DEPLOY_PATH%
    )
)

echo.
echo [4/4] Deploying to server...
if not exist "%DEPLOY_PATH%" mkdir "%DEPLOY_PATH%"

xcopy "%PUBLISH_DIR%\*" "%DEPLOY_PATH%\" /E /Y /Q
if %ERRORLEVEL% neq 0 (
    echo [ERROR] Copy failed.
    exit /b 1
)
echo   -> Copied to: %DEPLOY_PATH%

:done
echo.
echo ============================================================
echo   Done!
echo ============================================================
echo   Deploy Path : %DEPLOY_PATH%
echo   Web UI      : http://localhost:27777
echo   Commands    : cs2gui_reload / cs2gui_clear_events
echo ============================================================
echo.

endlocal
exit /b 0
