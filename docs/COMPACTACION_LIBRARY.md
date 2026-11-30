# Espacio de la biblioteca, sin pérdida

Comprobado en el equipo de Rubén, 30/11/2026. La biblioteca completa ocupa
4.959.288.407 bytes de contenido lógico. No todo son GFX: incluye imágenes de
mapas, proyectos, miniaturas y datos de escenas.

`Dofus20` contiene 1.858.500.959 bytes, de los que 1.152.872.987 son 37.682 PNG HD.
La auditoría de las 1.850 escenas confirma referencias a todos ellos. No son
fotogramas sobrantes que se puedan eliminar: 37.437 imágenes principales no
tienen un SWF nativo equivalente en esta entrega.

## Compactación aplicada

Se ha usado la compresión transparente LZX de Windows sobre los JSON de
`Dofus20` de al menos 4 KiB. No convierte ni vuelve a guardar los documentos:
Windows devuelve los mismos bytes a C#, Python y al editor.

- 1.868 JSON seleccionados; ninguna imagen, animación ni banco modificado.
- Los 42.079 archivos de `Dofus20` tienen la misma lista, longitud y SHA256 antes
  y después. También se conservan los campos que no representa el DTO C#.
- Tamaño almacenado comunicado por Windows: 1.274.305.649 bytes.
- Frente a los bytes originales, son 584.195.310 bytes menos.
- La operación por lotes ahorró 572.480.562 bytes; otros 11.714.748 bytes se
  habían ahorrado en el control previo del catálogo.

El tamaño lógico mostrado en Propiedades sigue siendo el original: el ahorro
corresponde al almacenamiento en disco. La compresión es una propiedad local
de Windows/NTFS, no una transformación que Git transporte a otro equipo.

También se compactaron 2.011 documentos `.rufmap` dentro de `Library/Maps`.
Se comprobaron los 5.018 archivos de ese árbol completos antes y después:
misma lista y SHA256, incluidas sus imágenes. Windows informa de otros
248.226.064 bytes liberados. El ahorro combinado, incluido el control previo
del catálogo, es **832.421.374 bytes**, aproximadamente 794 MiB. No se modificó
la compresión ni el contenido de `Library/Images` mediante estas operaciones.

## Repetir y comprobar

Auditoría, sin aplicar:

```powershell
python -B scripts/compact-dofus20-lossless.py
```

Aplicar en Windows/NTFS y verificar el árbol completo:

```powershell
python -B scripts/compact-dofus20-lossless.py --apply
```

El programa rechaza enlaces y cambios concurrentes detectados, conserva las
fuentes y no crea backups, cachés o clientes duplicados. Informa de los errores
de compresión por lote; sólo confirma igualdad después de releer todos los
recursos. No usa `/CompactOS` ni modifica el sistema operativo.

Pruebas del mecanismo:

```powershell
python -B -m unittest discover -s tests/tools -p test_compact_dofus20_lossless.py
```

## Límite medido

No se ha alcanzado el objetivo de 300 MB. Recomprensión PNG manteniendo todos
sus metadatos y una muestra WebP lossless no acreditan esa reducción. WebP
además requeriría migrar lectores, metadatos y referencias SHA de forma
coherente. No se han reducido resolución, colores, transparencia o animaciones
para alcanzar una cifra.

No borrar `HD`, `Animations` o `EditorBuild`: existen consumidores activos de
esos recursos. Los respaldos y documentos de usuario tampoco se consideran
prescindibles por el mero nombre de su carpeta.
