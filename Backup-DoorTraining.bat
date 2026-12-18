@echo off
title DoorTraining — Backup
powershell -ExecutionPolicy Bypass -File "%~dp0scripts\backup.ps1"
pause
