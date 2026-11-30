@echo off
setlocal
pushd "%~dp0" || exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build.ps1"
if errorlevel 1 goto failed
start "" "%~dp0Notebook.exe"
popd
exit /b 0
:failed
echo Development build failed.
pause
popd
exit /b 1
