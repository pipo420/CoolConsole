# Prepara el paquete para enviar CoolConsole a otra persona:
#   salida\paquete\CoolConsole-<versión>.zip  con la app, el plugin (.ccx), el instalador y una guía.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem


$version = (Get-Content (Join-Path $PSScriptRoot 'plugin\manifest.json') -Raw | ConvertFrom-Json).version
$out = Join-Path $PSScriptRoot 'salida\paquete'
$stage = Join-Path $out 'CoolConsole'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
# Compila la app directamente en el paquete (funciona aunque CoolConsole esté abierta).
& (Join-Path $PSScriptRoot 'compilar.ps1') -Destino $stage

# Plugin: un .ccx es un zip con manifest.json en la raíz.
$ccx = Join-Path $stage 'CoolConsole.ccx'
$plugin = Join-Path $PSScriptRoot 'plugin'
$zip = [System.IO.Compression.ZipFile]::Open($ccx, 'Create')
try {
    Get-ChildItem $plugin -Recurse -File | Sort-Object { $_.Name -ne 'manifest.json' } | ForEach-Object {
        $name = $_.FullName.Substring($plugin.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $name) | Out-Null
    }
} finally { $zip.Dispose() }

# Los .ps1 se guardan con BOM para que Windows PowerShell lea bien los acentos.
$bom = New-Object System.Text.UTF8Encoding($true)
foreach ($f in Get-ChildItem (Join-Path $PSScriptRoot 'instalador') -File) {
    $dest = Join-Path $stage $f.Name
    if ($f.Extension -eq '.ps1') { [IO.File]::WriteAllText($dest, [IO.File]::ReadAllText($f.FullName), $bom) }
    else { Copy-Item $f.FullName $dest }
}

$final = Join-Path $out "CoolConsole-$version.zip"
if (Test-Path $final) { Remove-Item $final }
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $final, 'Optimal', $true)
Write-Output "Paquete listo: $final"
