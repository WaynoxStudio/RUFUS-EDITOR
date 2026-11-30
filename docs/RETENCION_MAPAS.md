# Limpieza local de mapas: 14 días

Petición de Rubén, 30/11/2026. Se aplica exclusivamente a las carpetas hijas de
`Library/Maps`, antes de cargar documentos al abrir el editor.

La regla está desactivada en otras instalaciones salvo configuración local
explícita. En el equipo de Rubén se ha activado mediante
`Library/Maps/.retention.json`:

```json
{"version":1,"enabled":true,"days":14}
```

Ese archivo y `.retention-last-run.json` son configuración e informe locales,
excluidos de Git. Para desactivar la limpieza, cambiar `enabled` a `false`.

## Qué se elimina

Una carpeta completa sólo es candidata si su última modificación y las de
todos sus archivos y subcarpetas son anteriores al corte de 14 días. La fecha
de último acceso o apertura no se utiliza. El caso exactamente igual al corte
se conserva.

La auditoría calcula el inventario y las huellas de las candidatas. Antes del
primer borrado se comprueban las rutas absolutas y se revalida el plan; antes
de cada carpeta vuelve a comprobarse su inventario. Un cambio posterior hace
que esa carpeta se conserve. Directorios enlazados, junctions y archivos que
redirijan fuera del árbol se rechazan; se admiten archivos comprimidos WOF de
Windows, que no son enlaces a otra biblioteca.

Los archivos sueltos de la raíz no se eliminan. Tampoco se ejecuta la limpieza
si hay otra instancia del editor en uso. La aplicación comprueba sólo
metadatos de carpetas recientes; calcula SHA únicamente para las candidatas.

El borrado es directo, sin traslado a otra carpeta ni copia de seguridad.
`Images`, `Dofus20`, los proyectos de otros directorios y el juego no forman
parte del destino de esta regla. No hay servicio permanente: se revisa al
abrir el editor.

## Aplicación inicial comprobada

- 348 carpetas eliminadas, 1.400 archivos.
- 1.692 carpetas conservadas; todos sus archivos mantienen tamaño y fechas.
- 523.246.387 bytes lógicos retirados; Windows informa de
  **458.937.677 bytes de espacio liberado** después de la compresión existente.
- `Maps` queda en 1.158.186.983 bytes almacenados, aproximadamente 1,16 GB.
- Cero carpetas rechazadas, cero cambios concurrentes y cero errores en esa
  aplicación. No se requiere reiniciar ningún servidor.

35 pruebas de retención y batería completa de 1.335 pruebas correctas, sin
fallos; se conserva una auditoría manual previamente omitida. Los fixtures
de exportación en `tests/fixtures/maps` permanecen intactos. El número global
de mapas locales deja de ser un snapshot fijo porque depende de esta regla;
las comprobaciones exactas de la biblioteca gráfica se conservan.

## Comprobación sin interfaz

```powershell
RufusAdmin.exe --audit-library-maps "C:\ruta\Library" "C:\ruta\auditoria.json"
```

Para aplicar se requiere la configuración local válida y explícita anterior:

```powershell
RufusAdmin.exe --prune-library-maps "C:\ruta\Library" "C:\ruta\resultado.json"
```

Estos modos no abren la ventana principal ni conectan al servidor. Las pruebas
automáticas ejercitan la eliminación sólo en sus directorios temporales.
