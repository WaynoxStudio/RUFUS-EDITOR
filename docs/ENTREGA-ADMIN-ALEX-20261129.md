# Entrega Rufus Admin — Alex, 29/11/2026

Entrega en rama alex, sin despliegue, cambios de BD ni reinicios.

- Consola Objects: visualización y ajustes de colocación, fuentes y overrides XML/ObjectPlacements.
- Editor de mapas/mundo, escenas 2.0, conexiones/triggers, biblioteca HD y herramientas necesarias.
- Biblioteca y mapas guardados actuales incluidos. Mapas 10337/31039 incorporan la integración autorizada de Rubén; se conserva el estado local de 7411 y 30011 y las decisiones documentadas en CONFLICTOS-20261129-RESUELTOS.md.
- Mapa nuevo 31485: recuperación del antiguo 31039 de Alex, fondo 1754 y 479 casillas; no sustituye 31039. Incluye rufmap, PNG, SWF y MapData. Verificado por lector/render Admin, 728x416, sin recursos ausentes. No publicado en BD/juego.
- RUFUS-ALEX fue inspeccionado; sus cambios de cliente/JAR no se incluyen en esta petición limitada a Rufus Admin.

Validación: compilación Admin correcta en salida aislada. Pruebas específicas Scene20, conexiones, encuadre y catálogo correctas. Suite general: 1262 correctas, 30 fallidas, 1 omitida (1293 total); incluye fallos en misiones, previews/cache, recuentos de biblioteca y paridad de render. No se afirma validación global ni comprobación en partida. No se modifican estos sistemas para forzar una prueba verde.

No contiene configuraciones privadas, claves, sesiones, bin/obj, respaldos ni temporales. El archivo eliminado localmente Library/Images/objects/Extras_Rufus/40.png no se elimina en Git por carecer de una retirada confirmada. Rubén debe descargar/integrar la rama alex, preservando sus cambios; esta subida no cambia su rama ni su instalación.
