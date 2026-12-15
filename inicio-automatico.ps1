# Hace que CoolConsole.exe se abra sola al iniciar Windows (o lo quita con -Quitar).
param([switch]$Quitar)
$ErrorActionPreference = 'Stop'

$exe = Join-Path $PSScriptRoot 'salida\CoolConsole.exe'
$startup = [Environment]::GetFolderPath('Startup')
$link = Join-Path $startup 'CoolConsole.lnk'
# Acceso directo de la versión anterior, cuando se llamaba Consola
$oldLink = Join-Path $startup 'Consola Premiere.lnk'
if (Test-Path $oldLink) { Remove-Item $oldLink }

if ($Quitar) {
    if (Test-Path $link) { Remove-Item $link }
    Write-Output 'CoolConsole ya no se abrirá al iniciar Windows.'
    return
}

if (-not (Test-Path $exe)) { throw "No encuentro $exe. Ejecuta antes compilar.ps1." }
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = Split-Path $exe
$shortcut.Save()
if (-not (Get-Process CoolConsole -ErrorAction SilentlyContinue)) { Start-Process $exe }
Write-Output "Listo: CoolConsole se abrirá al iniciar Windows ($link)."
