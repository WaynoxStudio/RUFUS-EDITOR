# Revisión de los 30 fallos de Rufus Admin — 29/11/2026

## Resultado
Batería completa: 1294 correctas, 0 fallidas y 1 omitida (1295 total, incluidas dos nuevas regresiones de miniaturas). Los 30 fallos de la entrega anterior quedan resueltos en fuentes/pruebas locales. No se han cambiado mapas, gráficos, rangos, BD, servidor, core ni JAR; no se ha cerrado Admin ni reiniciado nada.

## Cambios
- Corrección funcional acotada: ItemIconPreviewService reconoce una miniatura preparada por tipo/SWF aunque falte el SWF local. Una fuente SWF existente conserva prioridad. Las regresiones comprueban que no se crucen tipos de objeto ni se sustituya una identidad confirmada.
- Las pruebas de mantenimiento de misiones usan BuildWithRepairs; el flujo ordinario Build sigue sin modificar publicaciones anteriores. Las pruebas con misión vinculada usan diálogo Interactive; Simple continúa excluyendo misiones. Auto-return de prueba incluye coordenadas explícitas, conservando la guarda de coordenadas pendientes.
- Caché de artworks e iconos: expectativas ajustadas al contrato vigente, sin cambiar el formato productivo de caché.
- Paridad HD: comparación contra dimensiones lógicas de GfxHdLayout, sin cambiar geometrías ni gráficos. El mapa de prueba 10439 se lee desde su SQL fixture cuando la biblioteca solo conserva PNG.
- Biblioteca ampliable: conserva mínimos de la biblioteca base; no exige eliminar recursos añadidos para volver a los recuentos históricos.
- Exportación SWF: eliminada dependencia de la ruta personal de Rubén. Flasm/blank se resuelven en Library; los SQL de tests/fixtures/maps; referencias SWF existentes en biblioteca Astria local, biblioteca actual o RUFUS-ALEX hermano. Puede indicarse RUFUS_TEST_ASTRIA_ROOT. No se inventan metadatos. La prueba con espacios copia flasm.ini junto al ejecutable temporal.

## Alcance y pendientes
Las pruebas SWF son roundtrips de fixtures SQL utilizando metadatos de referencias existentes por ID, no certifican que todos los diseños de mapas coincidan visualmente con su versión histórica. La referencia de cliente 10420 tiene MapData diferente al SQL fixture; el informe comparativo lo muestra, no se sustituye ninguno. Los 30 fixtures exportan y se releen correctamente.

Permanece omitida deliberadamente Audit_confirmed_npc_gfx_sprite_coverage: auditoría manual/offline de 251 GFX, fuera de los 30 fallos. Persisten avisos previos de nulabilidad/analizadores y NU1902 de MySqlConnector; no se actualizan dependencias a ciegas.

Las fuentes están corregidas y probadas; no se ha reemplazado la instancia abierta de Admin. Queda comprobar visualmente el cambio de miniaturas en una próxima compilación/apertura de Admin. No se afirma comprobación en juego. Respaldo acotado exclusivamente local: back ups RUFUS/admin-tests-20261129.
