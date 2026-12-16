# Investigación visual del histórico vacacional

Fecha de revisión: 14/12/2026. Fuentes: artefactos locales de auditoría y corte; no se consultó producción.

## Etiquetas y fechas

- La búsqueda literal `2026-2026` en los artefactos CSV, Markdown, TXT y LOG disponibles no devolvió coincidencias. Las capturas originales no se pueden validar con el material local disponible.
- Los artefactos sí registran períodos `2026-2027` todavía abiertos al corte. Para Erick (6887), el corte muestra 0 días adquiridos y 28,67 truncas; para Patricia (13942), la línea 2026-2027 muestra 0 adquiridos, 6 truncas y 13,17 de saldo pendiente. Las fechas posteriores al corte corresponden al rango del período y no prueban por sí solas un error de fecha. La interfaz distingue los días en formación de los derechos adquiridos.
- Los derechos Buk futuros y filas Buk duplicadas de Erick aparecen en artefactos previos a la regularización. `artifacts/regularizacion-auditoria-prod-v2/RESULTADOS_CORTE_100.md` documenta que las filas futuras se excluyeron del derecho adquirido y que el duplicado se deduplicó. Esta implementación conserva esa evidencia en el detalle y no modifica ni reinterpreta los datos.

## Filas vacías y bolsas repetidas

- Los CSV de incorporación contienen bolsas técnicas `Legales_Vencidas` en períodos sin saldo para Erick y Patricia. Son filas persistidas de saldo cero, no períodos funcionales adicionales. La vista consolida por período y vínculo; las bolsas de las cuentas operativas siguen disponibles en el detalle.
- No hay evidencia local suficiente para decidir si las bolsas repetidas de las capturas son duplicados contables vigentes o filas técnicas. La vista muestra una fila funcional por período y mantiene la evidencia subyacente expandible y en auditoría.

## Resultado de producción registrado

`artifacts/reproyeccion_100_apply.log` registra 0 diferencias, 0 bloqueos y 0 hallazgos activos tras la postvalidación. Este resultado no se volvió a ejecutar ni se alteró durante el rediseño.

## Incidente del circuito Blazor y segunda iteración UX

Fecha de revisión: 14/12/2026. Evidencia: stack trace del servidor compartido por el usuario.

### Causa raíz

El circuito terminaba por una `ObjectDisposedException` al ejecutar `CancellationTokenSource.Cancel()` desde `VacationEmployeeSearch.Dispose()` (línea 140 en el log original). `SearchChangedAsync` cancelaba y liberaba el origen de cancelación anterior; si la nueva búsqueda quedaba por debajo del mínimo de caracteres, salía antes de sustituir el campo del componente. Al retirarse el componente, `Dispose()` volvía a cancelar la referencia al origen ya liberado y la excepción no controlada terminaba el circuito.

La corrección separa la referencia activa antes de cancelar. Cada operación asíncrona libera su propio origen en `finally`; resultados, errores y actualizaciones de interfaz solo se aplican si la operación sigue siendo la activa y el componente no se ha retirado. Las acciones de selección, limpieza, escape y cambio de colaborador invalidan la búsqueda pendiente. La carga del expediente y del panel de compras/convenios también usa identidad de solicitud y cancelación para impedir que una respuesta tardía del colaborador anterior sustituya el caso nuevo.

El aviso `Microsoft.EntityFrameworkCore.Query[10102]` sobre `Skip`/`Take` sin ordenamiento es independiente del `ObjectDisposedException`. El fragmento recibido no contiene una traza de consulta que permita asignarlo a un método concreto. No se modificó una consulta por conjetura; conviene rastrearlo con el log de EF completo si vuelve a aparecer.

### Presentación funcional

- Se estructuró el historial de operaciones en resumen, período, impacto con signo de origen y campos descriptivos; la evidencia original permanece en “Trazabilidad avanzada”.
- Los nombres técnicos visibles se presentan mediante `VacationUi`, manteniendo los valores originales en las secciones de auditoría.
- La composición del período reserva la terminología interna al detalle avanzado; el contenido operativo usa categorías y conceptos de Remuneraciones.
- La conciliación agrupa saldos de Buk y atribución/actualización, conservando la conversión de marcas de tiempo a hora de Perú.
- El buscador separa nombre y metadatos, con un único foco y un desplegable de resultados de menor elevación.

El cambio es de lectura, presentación y control de concurrencia de UI. No cambia el motor vacacional, las asignaciones, los saldos, el esquema ni los datos productivos. La validación de cero hallazgos registrada en producción corresponde al artefacto del corte citado arriba; no se ejecutó nuevamente durante esta iteración.
