@echo off
rem Ejecuta el instalador de PowerShell que está junto a este archivo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0instalar.ps1"
pause
