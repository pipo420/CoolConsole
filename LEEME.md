# CoolConsole para Premiere

Cuadro de búsqueda junto al cursor (`Ctrl+Espacio`) para aplicar efectos y cambiar parámetros de los clips seleccionados.

## Piezas
- `salida/CoolConsole.exe`: muestra el cuadro. Vive en la bandeja, junto al reloj. El atajo solo está activo con Premiere delante.
- `plugin/`: plugin UXP que hace los cambios. Su panel tiene que estar abierto en Premiere.

## Instalación definitiva (sin UXP Developer Tool)
1. En UXP Developer Tool, menú `•••` del plugin → **Unload** y luego **Package**. Guarda el `.ccx`.
2. Cierra Premiere y haz doble clic en el `.ccx`. Creative Cloud avisa de que no viene del Marketplace: pulsa **Install**.
3. En Premiere: **Window → UXP Plugins → CoolConsole**. Deja el panel abierto o acoplado; Premiere lo recuerda.
4. Ejecuta `inicio-automatico.ps1` para que `CoolConsole.exe` se abra al iniciar Windows (`-Quitar` lo deshace).

Para actualizar: sube `version` en `plugin/manifest.json`, vuelve a empaquetar e instala el `.ccx` nuevo. Si solo cambias la app, cierra CoolConsole desde la bandeja y ejecuta `compilar.ps1`.

## Primera instalación (modo desarrollo)
1. En Creative Cloud, instala **UXP Developer Tool**.
2. En Premiere, abre los ajustes de plugins y activa el modo desarrollador. Reinicia Premiere si lo pide.
3. Abre `salida/CoolConsole.exe`.
4. En UXP Developer Tool: **Add Plugin** → elige `plugin/manifest.json` → **Load**.
5. El panel CoolConsole debe decir `Conectado` y el número de efectos.

## Uso
| Escribes | Hace |
|---|---|
| `gaussian` | Busca efectos; flechas para elegir |
| `s 120` | Escala |
| `o 50` | Opacidad |
| `v -6` | Volumen en dB |
| `r 15` | Rotación |
| `x 960 y 540` | Posición en píxeles |
| `s += 10`, `v -= 3` | Suma o resta al valor actual |
| `s 100 > 120` o `s 100 to 120` | Anima del inicio al final del clip |
| `s to 120` o `s > 120` | Anima desde el valor actual de cada clip hasta 120 |
| `fit` | Ajusta la escala para que el clip quepa en el cuadro (como Set to Frame Size) |
| `gap` | Cierra los huecos entre los clips seleccionados, sin tocar el resto de la secuencia |

`gap` no mueve nada si entre los clips seleccionados hay uno sin seleccionar en la misma pista: avisa para que lo selecciones o lo apartes.

Los rangos sirven para todos los parámetros y se pueden combinar: `s 100 > 120 r 0 > 3`. Si el parámetro ya estaba animado, el rango sustituye esa animación.

### Parámetros de un efecto
Escribe parte del nombre de un efecto y pulsa `Tab`. El efecto se aplica en ese momento a los clips seleccionados, porque Premiere solo da sus parámetros cuando ya está en un clip. Verás sus parámetros con sus valores por defecto:
- `30` cambia el parámetro marcado (flechas o `Tab` para elegir otro).
- `blur 30 rep 1` cambia varios por nombre.
- `blur 0 > 30` o `blur to 30` lo animan del inicio al final del clip.
- `Enter` lo deja con esos valores. `Esc`, hacer clic fuera o `Borrar` con la barra vacía lo quitan.
- Deshacer el efecto con valores lleva dos `Ctrl+Z`: uno para los valores y otro para el efecto.

Los parámetros internos que Premiere no muestra (como "Error occurred" o "Applied Version") se ocultan. Si aparece otro, añádelo desde el icono de la bandeja → **Editar parámetros ocultos**; el cambio se aplica la próxima vez que pulses Tab.

Los parámetros que no son números ni casillas (puntos, colores, menús especiales) aparecen con `—` y se editan en Premiere.

`Enter` aplica y cierra; `Esc` cancela. Las palabras clave se cambian desde el icono de la bandeja.

## Límites actuales
- No crea keyframes en clips con la velocidad cambiada: avisa y no los toca.
- Al poner un valor único en un parámetro animado, el playhead debe estar sobre el clip. Los rangos no dependen del playhead.
- Si recortas el clip después, los keyframes no se mueven solos: repite el comando o muévelos a mano.

## Archivos de ayuda
En `salida/`: `coolconsole.log` (registro) y `diagnostico.txt` (parámetros del clip, al usar Diagnóstico).

Para recompilar: `compilar.ps1`.
