@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0FolderMenu.ps1"
set "result=%errorlevel%"
pause
exit /b %result%
