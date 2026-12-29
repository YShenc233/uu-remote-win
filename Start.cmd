@echo off
setlocal
pushd "%~dp0" || exit /b 1
if not exist "bin\UULink.exe" call Build.cmd
if not exist "bin\UULink.exe" goto failed
start "" "%CD%\bin\UULink.exe"
popd
exit /b 0
:failed
echo Could not build UU Link. See README.md for help.
popd
pause
exit /b 1
