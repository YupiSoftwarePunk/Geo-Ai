@echo off
setlocal
title Doc Reader - Rebuild Frontend

pushd "%~dp0"
if errorlevel 1 goto folder_error

where docker >nul 2>&1
if errorlevel 1 (
    echo Docker CLI was not found. Install Docker Desktop and reopen this file.
    goto rebuild_error
)

docker info --format "{{.ServerVersion}}" >nul
if errorlevel 1 (
    echo Docker engine is unavailable. Start Docker Desktop and try again.
    goto rebuild_error
)

echo Rebuilding and restarting the frontend...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rebuild-frontend.ps1" %*
if errorlevel 1 goto rebuild_error

echo.
echo Frontend is ready. Refresh its browser page to load the update.
popd
exit /b 0

:rebuild_error
echo.
echo The frontend rebuild failed. See the error above.
popd
pause
exit /b 1

:folder_error
echo Could not open the Doc Reader folder.
pause
exit /b 1
