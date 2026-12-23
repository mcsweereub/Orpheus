@echo off
rem Double-click to update Orpheus and every project beside it.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0update-all.ps1" %*
pause
