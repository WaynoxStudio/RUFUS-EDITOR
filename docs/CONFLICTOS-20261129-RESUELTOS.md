# Conflictos revisados y resueltos —29/11/2026

## Aplicado solo localmente

Se han actualizado169archivos de mapas/proyectos del Editor y5archivos del cliente. Sin servidor/BD/web/push/reinicio ni cierre de aplicaciones. El cliente habitual no se modificó.

- **VIP intacto:** no era necesario cambiarlo. La copia de Rubén omite su módulo y15recursos; se conservaron todos literalmente, junto al JAR existente. No se instaló su core completo.
- **Incarnam10337 y31039:** sustitución autorizada expresamente. Se adoptó el contenido de mapa de Rubén, conservando la identidad/metadatos locales del documento para mantener referencias del editor.10337 pasa de15×17 a15×21;31039 conserva15×17. Se añadieron los ajustes de encuadre necesarios para10337/31484. Render aislado real:10337con595celdas,19operaciones,780×546;31039con479celdas,2operaciones,728×416. Ambos sinGFXausentes. No acredita partida.
- **Otros mapas:**63de66tenían el contenido local igual a la base previa(15solo cambiaban metadatos frente a Rubén). Se aceptaron cambios entrantes sin perder contenido propio;64paquetes contando31039.15documentos geométricamente idénticos conservan su.rufmap local.
- **Proyectos VULKA/WEST:** contenido local idéntico a la base; incorporadas colocaciones/documentos nuevos deWEST, preservando identificadores y preferencias de vista propias.
- **Árboles3178/3209:** falso conflicto por hash/carpeta. ComparaciónARGB:0píxeles distintos enambos, mismas dimensiones y mismos anclajes(36,124)/(29,47). Se conservan las imágenes existentes deArboles sin duplicarlas enArbres.
- **Arranque:** idiomas es/fr/pt/en, icono/título Rufus y callback de recarga de Rubén. Se conservan literalmente el marcado de calidadFlash, preferencias, recordarcuenta, pestana de acceso, integración Zaap y registro de sprites de Alex. Cargador integrado por tags: solo una llamada nueva installConfig más móduloI18n;1758tags locales intactos.
- **Remates:** botón visible Golpes de Rubén añadido mediante envoltorio probado, manteniendo slot, clic, tooltip y los registros de tipos/objetos del catálogo de Alex. No se copiaron sus eliminaciones de getAllItemTypes/getItemUnics.
- **30011 reparado:** el archivo local contenía marcadores HEAD/origin-main de una fusión antigua y no eraJSON válido. Se reconstruyó su ladoHEAD, cuyo mapData coincide con el paquete guardado. No se eliminó el objeto propio.

## Pendiente: dónde se pisan realmente

### Mapa7411

Tu documento y el de Rubén cambian las mismas7casillas. Copiar su mapa completo abriría las casillas que tienes con movimiento0 y él con4, y cambiaría decoración/capas:

| Casilla | Tu versión | Rubén |
|---|---|---|
|31|Movimiento0|Movimiento4|
|44|Objeto205en capa1; movimiento0|Objeto205en capa2; movimiento4|
|77|Objeto957en capa1; movimiento0|Objeto957en capa2; movimiento4|
|163|Sin objeto1; movimiento0|Objeto1030en capa1; movimiento4|
|178|Sin suelo; movimiento0|Suelo244reflejado; movimiento4|
|191|Sin objeto2; movimiento0|Objeto3120en capa2; movimiento4|
|206|Sin suelo; movimiento0|Suelo163; movimiento4|

El mapa7411 fue guardado de nuevo mientras se revisaba(13:23local). Ninguna escritura de esta tarea lo incluye; su edición reciente se respetó y se releyó. No mezclar un paquete parcial dePNG/rufmap/SWF/mapData mientras siga cambiando. Hace falta decidir el trazado y capas de esas casillas o preparar una fusión sobre la última edición quieta y regenerar el paquete completo.

### Variante entrante de30011

Rubén eliminaría el objeto580de la casilla319(y su reflejo). También cambia fechaMap, posiciones de combate, música, capacidades y coordenadas de mundo. Se reparó tu documento, pero se conserva tu objeto y tu paquete; esa variante entrante no se aplicó.

### Seis sprites con el mismo ID

3060,3061,3062,3063,3065,3066tienen gráficos/animaciones distintos entre ambas entregas; no es un cambio de compresión. Copiarlos sustituiría los cuerpos/animaciones usados por esos IDs. Se conservaron los locales; los entrantes siguen enGit. Conservar ambos en ejecución exige elegir qué variante usa cada referencia o asignar otroID y actualizar sus referencias tras comprobarlos; no se inventó unID ni se cambióBD para ocultar el choque.

## Verificación y estados

250comprobaciones sin errores;7checksFlashnativo del botón y pruebas aisladas de arranque/recarga. Todos los tagsVIP, catálogo anterior de remates, regalos/Pase y raíces de calidad conservados. Corelocald2b3898da3b4036ec23e0d616b64fcc2023bbdaf655ffeb5e5be8ba8e53ae7fa;loaderlocal9568441b7b877431a826499ef384f4b2c5626263b74d9e16c9c859d64505f219. Sin prueba integral de partida ni activación en proceso humano. El Admin ya compilado permanece en artifacts/integracion-20261129/admin; no se sustituyeron las DLLs de la aplicación abierta.

Respaldos exclusivamente locales: C:/Users/alex_/Desktop/RUFUS/back ups RUFUS/resolver-conflictos-20261129. Los informes anteriores de integración describen la fase previa; este es el estado posterior vigente.
