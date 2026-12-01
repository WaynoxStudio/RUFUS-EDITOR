# Anclajes de apariencias

En **Objects** hay dos apartados: **GFX de mapas** y **Personaje y apariencias**. El primero conserva los ajustes de objetos del escenario. El segundo trabaja con sombreros, capas y mascotas equipadas.

## Uso

1. Configura la carpeta `clips` del cliente en Configuración. En el editor de apariencias, carga el catálogo.
2. Elige el tipo de accesorio, su enlace y el banco exacto. Los enlaces repetidos en diferentes bancos se mantienen separados. El GFX de un icono del inventario no identifica automáticamente su apariencia equipada.
3. Elige el personaje, movimiento y dirección. Inicia la vista previa con un reproductor Flash independiente. Cuando está instalado, se detecta el reproductor de CS6; también se puede seleccionar otro ejecutable compatible.
4. Ajusta posición, escala y rotación sobre el anclaje animado. El zoom modifica la cámara, no el anclaje. Puedes detener la animación para trabajar sobre un fotograma.
5. Pulsa **Aplicar y guardar ajuste** para aplicar y sobrescribir la regla actual del perfil local, conservando sus otras reglas. Las reglas pertenecen al cuerpo y a sus bytes exactos, movimiento y dirección; el alcance general debe seleccionarse expresamente. Una fuente que cambia requiere recargar el catálogo.

**Importar SWF** abre el archivo original en memoria y permite elegir su enlace exportado. No copia el archivo al cliente. Los recursos AS3 no se convierten automáticamente al formato Retro.

Los perfiles se guardan bajo `Library/Visuals/WearableProfiles`. El guardado comprueba que ningún otro editor haya cambiado el perfil. **Exportar paquete local** entrega el perfil JSON y el banco SWF original intacto. No genera una apariencia ya instalada ni modifica el juego, sus catálogos o la base de datos.

La ruta del anclaje observado documenta la instancia real de esa sesión. Los nombres automáticos `instanceNNN` no son identificadores estables para instalar o parchear un cuerpo; las reglas se resuelven por la identidad y huella del cuerpo, el movimiento y la dirección.

## Vista previa

La escena usa la clase GAC del cargador y los SWF reales del cuerpo, sus importaciones y sus anclajes de accesorios. No anima una miniatura PNG ni coloca una mascota en un punto fijo de la pantalla. Sólo se ofrecen los movimientos disponibles en la fuente; una postura sin anclaje no puede guardarse como si lo tuviera.

El reproductor se ejecuta en un escritorio privado de Windows. El editor recibe imágenes transparentes y medidas mediante un servidor efímero de bucle local con token. Al detener la vista previa o cerrar su apartado se cierran únicamente sus propios recursos. No necesita iniciar sesión ni conectar al servidor de juego. Las fuentes Flash deben ser de confianza: desactivar las API habituales de red no constituye un aislamiento de todos los opcodes AVM1 de un SWF arbitrario.

El motor compilado se incluye como recurso de la aplicación; el usuario no necesita FFDec ni Java para utilizarlo. Sus fuentes están en `tools/WearablePreview`. Las pruebas de borradores comprueban que al sustituir la línea de tiempo raíz se conserven las definiciones, importaciones y etiquetas originales.

## Rendimiento de los GFX de mapas

La búsqueda numérica espera a que termine la escritura; la lectura y decodificación de imágenes se realizan fuera del hilo de la interfaz. Una caché limitada reutiliza imágenes ya leídas, sin reducir su resolución. Arrastrar un anclaje reutiliza los elementos visuales y cambia su transformación. Cambiar de biblioteca o salir del apartado cancela las cargas pendientes.

## Catálogo y selección

El catálogo busca nombres acreditados, alias, ID de objeto y enlace exportado. Incluye los recursos de sombreros, capas y mascotas presentes en los bancos configurados; si no existe un nombre acreditado conserva la familia y su ID. No inventa recursos para mascotas cuyos archivos faltan.

La pestaña **Catálogo** muestra páginas de doce tarjetas. Sus imágenes se generan progresivamente con el personaje y los recursos Flash reales, con una caché limitada en memoria. Pulsar una tarjeta selecciona esa apariencia y abre su vista previa. La generación se detiene al salir de la pestaña.

Un clic en el personaje cambia a la siguiente de sus ocho direcciones. Arrastrarlo ajusta la posición de la apariencia; ese gesto no cambia la dirección. Los cambios de campos y arrastre se previsualizan, y **Aplicar y guardar ajuste** los guarda en el perfil local. No sobrescribe los SWF del juego.