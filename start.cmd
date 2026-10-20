@echo off
setlocal
title Doc Reader

pushd "%~dp0"
if errorlevel 1 goto folder_error

powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0start.ps1" -OpenBrowser
set "launch_exit=%errorlevel%"
popd

if "%launch_exit%"=="0" exit /b 0
echo.
echo Doc Reader could not start. See the error above.
echo Make sure Docker Desktop is running and port 5080 is free.
pause
exit /b %launch_exit%

:folder_error
echo Could not open the Doc Reader folder.
pause
exit /b 1
