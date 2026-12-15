# Instala CoolConsole para el usuario actual (no necesita administrador).
# - Copia CoolConsole.exe a %LOCALAPPDATA%\CoolConsole
# - Registra el enlace coolconsole:// que usa el botón del panel en Premiere
# - Crea un acceso directo en el menú Inicio
# - Abre CoolConsole.ccx para que Creative Cloud instale el plugin
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA 'CoolConsole'
$exe = Join-Path $dest 'CoolConsole.exe'

Write-Host ''
Write-Host '  CoolConsole para Premiere Pro' -ForegroundColor Magenta
Write-Host ''

if (-not (Test-Path (Join-Path $here 'CoolConsole.exe'))) { throw 'Falta CoolConsole.exe junto a este instalador.' }

# Si hay una versión abierta, se cierra para poder reemplazarla.
Get-Process CoolConsole -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $here 'CoolConsole.exe') $exe -Force
# Archivos de ajustes: solo se copian si aún no existen, para no borrar los del usuario.
foreach ($f in 'claves.txt', 'ocultos.txt') {
    $src = Join-Path $here $f
    if ((Test-Path $src) -and -not (Test-Path (Join-Path $dest $f))) { Copy-Item $src $dest }
}
Write-Host "  [ok] App copiada en $dest"

# Enlace coolconsole:// (solo para este usuario)
$key = 'HKCU:\Software\Classes\coolconsole'
New-Item -Path "$key\shell\open\command" -Force | Out-Null
Set-Item -Path $key -Value 'URL:CoolConsole'
New-ItemProperty -Path $key -Name 'URL Protocol' -Value '' -Force | Out-Null
New-Item -Path "$key\DefaultIcon" -Force | Out-Null
Set-Item -Path "$key\DefaultIcon" -Value "`"$exe`",0"
Set-Item -Path "$key\shell\open\command" -Value "`"$exe`" `"%1`""
Write-Host '  [ok] Botón "Abrir CoolConsole" del panel habilitado'

# Acceso directo en el menú Inicio
$shell = New-Object -ComObject WScript.Shell
$programs = [Environment]::GetFolderPath('Programs')
$link = $shell.CreateShortcut((Join-Path $programs 'CoolConsole.lnk'))
$link.TargetPath = $exe
$link.WorkingDirectory = $dest
$link.Description = 'Barra de búsqueda para Premiere Pro (Ctrl+Espacio)'
$link.Save()
Write-Host '  [ok] Acceso directo en el menú Inicio'

# Plugin de Premiere
$ccx = Get-ChildItem $here -Filter '*.ccx' | Select-Object -First 1
if ($ccx) {
    Write-Host ''
    Write-Host '  Creative Cloud va a abrirse para instalar el plugin.' -ForegroundColor Yellow
    Write-Host '  Avisará de que no viene del Marketplace: pulsa "Instalar".' -ForegroundColor Yellow
    Start-Process $ccx.FullName
} else {
    Write-Host '  [!] No encontré el archivo .ccx del plugin; instálalo aparte.' -ForegroundColor Red
}

Start-Process $exe
Write-Host ''
Write-Host '  Listo. Después de instalar el plugin:' -ForegroundColor Green
Write-Host '   1. Abre Premiere y ve a Window > UXP Plugins > CoolConsole (acopla el panel).'
Write-Host '   2. Si CoolConsole no está abierta, pulsa "Abrir CoolConsole" en el panel.'
Write-Host '   3. Selecciona un clip y pulsa Ctrl+Espacio.'
Write-Host '  CoolConsole se cierra sola al cerrar Premiere.'
Write-Host ''
