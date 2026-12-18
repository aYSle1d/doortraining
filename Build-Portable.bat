@echo off
title DoorTraining — Build Portable App
powershell -ExecutionPolicy Bypass -File "%~dp0scripts\build-portable.ps1"
echo.
pause
