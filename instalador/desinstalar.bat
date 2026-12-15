@echo off
rem Ejecuta el desinstalador de PowerShell que está junto a este archivo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0desinstalar.ps1"
pause
