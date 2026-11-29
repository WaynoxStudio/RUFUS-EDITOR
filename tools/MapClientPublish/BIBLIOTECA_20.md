# Biblioteca compartida de DOFUS 2

Implementación inicial validada con 31040. No cambia la BD ni el cliente del juego.

- `Library/Images/objects/Dofus20`: 83 vistas previas únicas y seleccionables.
- `Library/Dofus20/HD`: un original HD por apariencia, identificado por hash de dimensiones y píxeles RGBA.
- `Library/Dofus20/catalog.json`: IDs reservados contra XML, imágenes existentes y bibliotecas SWF reales; variantes y asociaciones de compatibilidad.
- `Library/Dofus20/Maps/31040.json`: referencias al recurso común y colocaciones/celdas/capas del mapa.
- `Library/Dofus20/Backups`: archivos anteriores y copias físicas repetidas archivadas.

Las asociaciones antiguas conservan su ID y anclaje para no mover piezas del mapa existente. El catálogo del editor resuelve todas ellas a las imágenes comunes, pero las oculta del árbol, selección, búsqueda, favoritos y recientes. No son nuevos recursos seleccionables. El formato nativo Retro aún requiere ciertas asociaciones de colocación; no se ha sustituido el formato del cliente ni añadido posiciones libres a MapData.

`catalog_import20.py` se ejecuta automáticamente al terminar el preparador HD de esta prueba. También acepta `--library`, `--clips`, `--source` (carpeta editable-origen), `--placements` (UBICACIONES.json), `--map-id` y `--apply`. Sin `--apply` solo calcula. Reimportar no duplica recursos. El importador bloquea escrituras simultáneas y no reemplaza una asociación de colocación por otro contenido silenciosamente.

Verificaciones: 451 archivos originales -> 83 recursos visibles; segunda importación añadió 0; imagen renderizada del 31040 idéntica antes/después; 11 pruebas de catálogo correctas. La versión de Admin preparada está en `RUFUS LOCAL PRUEBAS/Mapas-20-Prueba/Admin-biblioteca-20`. El Admin principal abierto no se reemplazó ni cerró.

Pendiente antes de publicar lotes: migrar las tres asociaciones antiguas 10000/10001/10002 que colisionan con o1.swf. El publicador las rechaza; los 83 recursos canónicos nuevos no colisionan. Validar un segundo mapa y controlar el presupuesto de asociaciones/IDs al compilar lotes; esta migración no demuestra capacidad ilimitada de capas o IDs en Retro. La importación directa de coordenadas en la interfaz sigue siendo un trabajo distinto.
