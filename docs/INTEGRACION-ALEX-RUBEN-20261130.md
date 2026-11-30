# Integración del editor en el equipo de Rubén

30/11/2026. Base local `837bac68`; entrega Alex `715ee5a9`.

Se incorporan Objects y sus perfiles de colocación, selección de Python para
publicar escenas, recursos de biblioteca, los mapas nuevos 31485/952 y la
recuperación de miniaturas preparadas cuando falta un SWF local. El SWF
existente conserva prioridad y la identidad de iconos no mezcla tipos.

## Resolución de cambios simultáneos

- Se conservan las seis regresiones añadidas por Rubén y sus fixtures aislados.
  También se incorporan las dos pruebas de miniaturas offline de Alex.
- En los mapas con cambios de ambos autores se conserva el contenido de Rubén.
  Las diferencias restantes de 41 documentos eran identidad, fechas y fuente;
  se conserva su documento actual. 31039 conserva igualmente su identidad.
- 7411 conserva su conjunto coherente de imagen, documento, SWF y MapData;
  30011 conserva su contenido actual. Las variantes de Alex siguen en su rama.
- 30108 y 31038 incorporan la modificación de Alex: el contenido local no había
  cambiado respecto a la base común. No se pierde una edición propia.
- `objects.xml` conserva todas las colocaciones existentes y añade 99 IDs de
  Alex; ningún ID común presenta coordenadas contradictorias.
- Se combinan las exclusiones locales de ambas ramas. No se incluyen secretos,
  ejecutables generados, respaldos ni cachés nuevos en el commit.

## Comprobaciones y destino

Compilación Debug y publicación compacta Release correctas. Suite completa:
1.300 correctas, cero fallos, una auditoría manual previamente omitida. El
snapshot de biblioteca se actualiza con los recursos integrados, manteniendo
comparaciones exactas.

`RufusAdmin.exe` de la raíz se sustituye por la compilación compacta verificada
con SHA256 `fec29cbd1f9ea355ece8ba9360c223d5e5c584d9d538ff3d37e60e974cad873c`.
No había un proceso RufusAdmin en uso y no se ha iniciado una sesión interactiva
para afirmar una revisión visual. No se han modificado juego, BD o servidor.

La reducción de espacio aplicada se explica en
[COMPACTACION_LIBRARY.md](COMPACTACION_LIBRARY.md). Los recursos gráficos y sus
datos originales se conservan, sin copiar otro cliente ni cambiar sus SHA.
