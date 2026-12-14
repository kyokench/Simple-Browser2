@echo off
setlocal
pushd "%~dp0" || exit /b 1
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File ".\Build.ps1"
set "result=%errorlevel%"
popd
if not "%result%"=="0" echo Build failed. Check the message above.
if /i not "%~1"=="--no-pause" pause
exit /b %result%
