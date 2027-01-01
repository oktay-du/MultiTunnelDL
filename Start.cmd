@echo off
setlocal
set "app=%~dp0Windows"
if not exist "%app%\MultiTunnelDL.exe" set "app=%~dp0dist\Windows"
if not exist "%app%\MultiTunnelDL.exe" (
    echo Please extract the complete Windows package or build MultiTunnelDL first.
    pause
    exit /b 1
)
pushd "%app%" || exit /b 1
start "" ".\MultiTunnelDL.exe"
popd
