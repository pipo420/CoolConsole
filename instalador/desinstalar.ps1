# Quita CoolConsole del usuario actual. El plugin de Premiere se quita desde Creative Cloud.
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'CoolConsole'

Get-Process CoolConsole -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500

if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
if (Test-Path 'HKCU:\Software\Classes\coolconsole') { Remove-Item 'HKCU:\Software\Classes\coolconsole' -Recurse -Force }
foreach ($folder in [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Startup')) {
    $link = Join-Path $folder 'CoolConsole.lnk'
    if (Test-Path $link) { Remove-Item $link -Force }
}

Write-Host ''
Write-Host '  CoolConsole se quitó de este equipo.' -ForegroundColor Green
Write-Host '  Para quitar el plugin: Creative Cloud > Plugins > Administrar plugins > CoolConsole > Desinstalar.'
Write-Host ''
