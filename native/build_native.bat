@echo off
setlocal
REM ============================================================
REM  Build CS2ServerGUISW2.dll (native companion DLL)
REM  1. Generate protobuf C++ files from .proto
REM  2. Build with xmake
REM ============================================================

set "PROJECT_DIR=%~dp0"
set "PROTO_DIR=%PROJECT_DIR%..\native\protobufs"
set "PROTOC=%PROJECT_DIR%..\native\vendor\s2sdk\devtools\bin\protoc.exe"
set "SDK_PATH=%PROJECT_DIR%..\native\vendor\s2sdk"

echo [1/2] Generating protobuf files...
pushd "%PROTO_DIR%"
for %%f in (*.proto) do (
    echo   %%f
    "%PROTOC%" --cpp_out=. --proto_path=. --proto_path="%SDK_PATH%\thirdparty\protobuf-3.21.8\src" %%f >nul 2>&1
)
popd

echo [2/2] Building native DLL...
pushd "%PROJECT_DIR%.."
"C:\Program Files\xmake\xmake.exe" f -c -y >nul 2>&1
"C:\Program Files\xmake\xmake.exe" build -r
set RESULT=%ERRORLEVEL%
popd

if %RESULT% neq 0 (
    echo ERROR: Native build failed.
    exit /b 1
)
echo OK.
endlocal
