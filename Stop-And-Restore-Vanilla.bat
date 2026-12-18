@echo off
title DoorTraining — Stop & Restore Vanilla
echo Stopping Deadworks server and hotkey listener...
taskkill /IM deadworks.exe /F >nul 2>&1
powershell -ExecutionPolicy Bypass -Command "Get-CimInstance Win32_Process -Filter \"Name='powershell.exe'\" | Where-Object { `$_.CommandLine -like '*hotkey-listener.ps1*' } | ForEach-Object { Stop-Process -Id `$_.ProcessId -Force -ErrorAction SilentlyContinue }" >nul 2>&1
timeout /t 1 /nobreak >nul
echo Restoring vanilla gameinfo.gi...
powershell -ExecutionPolicy Bypass -File "%~dp0scripts\gameinfo-tool.ps1" -Action disable
echo.
echo Done! Deadlock is back to 100%% vanilla for normal matchmaking.
pause
