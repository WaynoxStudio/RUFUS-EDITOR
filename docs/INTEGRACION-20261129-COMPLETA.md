# Integración de cliente completo y Rufus Admin —29/11/2026

Aplicado únicamente en los checkouts personales de Alex. Cliente Rubén 0af45635c06b0e036abf7e943665a0b8da94cbec y Editor db1499a8494b100588fd2cb841a1066668ba9763. Sin push, servidor, BD, web, restart ni cierre de aplicaciones. Cliente habitual intacto.

Aplicados 12297 archivos de recursos/soporte del cliente y 51378 archivos del editor/biblioteca. El catálogo objects.xml combina12744IDs únicos; conserva las entradas propias y los anclajes de3178/3209. UTF8sinBOM para el lector real XDocument.Parse(string). Nuevos mapas sin conflicto incluyen paquetes completos.

Conflictos preservados:66paquetes completos de mapas(incluidos7411,31039,10337), proyectos VULKA/WEST, gráficos3178/3209 deArbres frenteaArboles, sprites3060,3061,3062,3063,3065,3066, y arranque D1ElectronLauncher.html/config.xml/loader.swf/rufus-own-main.js. .gitignore conserva protecciónlocal. Dependenciasnode_modules no reemplazadas. Ambas versiones entrantes siguen recuperables desde Git refs citadas; anteriores modificados, en respaldo exclusivamente local.

Core nuevo2cf791dc no se aplicó: elimina rootVipLoyalty y15tagsVIP; además cambia encuadre10337/31484 y remates retirando ganchos de catálogo. Se conserva core integradof117e1d3 y JARaefa1e46. Esto evita perder VIP, filtro de regalos y Pase sinMisiones. Resolver esos comportamientos por partes antes de reemplazar core/loader. No se afirma que el core completo de Rubén esté integrado en esta segunda fase.

QA:63675hashes coinciden,45205PNG/14119SWF/2088JSON válidos,218rutas retenidas intactas. Cero errores de integridad. No acredita visualización ni partida. Admin compila0errores y12pruebas aisladas pasan. Primera compilación falló al copiar DLLs bloqueadas por Admin28008; no se cerró. Build válido separado disponible en artifacts/integracion-20261129/admin. La aplicación abierta conserva sus DLLs; activación queda pendiente. Una primera prueba de mundos falló por ruta de fixtures al cambiar salida; repetida con estructura correcta, pasa.

Lector real de biblioteca carga11858recursos y12744anclajes. Persisten avisos de catálogo:254duplicados(imágenes previas tenían242),2003entradasXML sinimagen,7imágenessin anclaje,21nombresnoID y1solapamientoentre categorías. No se inventaron imágenes ni anclajes. Ningún IDnuevo deimagen instalado sustituye unIDdeimagen previa porotra ruta;3178/3209 se retuvieron. Estos avisos y la prueba visual real quedan pendientes, no llamar a la biblioteca impecable.

Instalación local no equivale a publicación ni a recarga del cliente/Editor abierto. Respaldo: C:/Users/alex_/Desktop/RUFUS/back ups RUFUS/integracion-completa-20261129.
