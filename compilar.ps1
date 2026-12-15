# Compila la app y las pruebas con el compilador de C# incluido en Windows.
# -Destino: carpeta donde dejar CoolConsole.exe (por defecto, salida).
param([string]$Destino)
$ErrorActionPreference = 'Stop'
$net = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $PSScriptRoot 'salida'
New-Item -ItemType Directory -Force $out | Out-Null
$app = if ($Destino) { $Destino } else { $out }

$core = Join-Path $PSScriptRoot 'app\Core.cs'
$common = @('/nologo', '/utf8output', '/codepage:65001', '/optimize+', '/r:System.Web.Extensions.dll')

& "$net\csc.exe" @common /target:exe "/out:$out\Pruebas.exe" $core (Join-Path $PSScriptRoot 'tests\Tests.cs')
if ($LASTEXITCODE) { throw 'Fallo al compilar las pruebas' }

& "$net\csc.exe" @common /target:winexe "/out:$app\CoolConsole.exe" `
  "/win32icon:$PSScriptRoot\app\icono.ico" "/resource:$PSScriptRoot\app\icono.ico,CoolConsole.icono.ico" `
  "/lib:$net\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll $core (Join-Path $PSScriptRoot 'app\App.cs')
if ($LASTEXITCODE) { throw 'Fallo al compilar la app' }
# La versión anterior se llamaba Consola.exe
$old = Join-Path $out 'Consola.exe'
if ((Test-Path $old) -and -not (Get-Process Consola -ErrorAction SilentlyContinue)) { Remove-Item $old }
Write-Output "Listo: $app\CoolConsole.exe"
