# 03 · Auditoría de consultas EF Core y SQL

> Revisión estática de candidatos, no perfil de producción. La presencia de un patrón no acredita lentitud. Confirmar con Query Store/planes y trazas de aplicación antes de modificar.

## Patrones por área

| Área y evidencia | Lo que el código ya hace bien | Oportunidad/hipótesis a validar | Dependencias y riesgo |
|---|---|---|---|
| Remuneraciones: `RemuneracionesWorkbenchService.cs`, `RemuneracionesService.cs` | Lecturas mayormente `AsNoTracking`; filtros por empleado/estado visibles. | Comparar cantidad de roundtrips del workbench (empleado, ledger, solicitudes, movimientos) y proyección/materialización; consolidar consultas solo si plan y consistencia temporal lo permiten. | UI requiere conjuntos distintos y reglas del ledger. Un join amplio puede duplicar filas o materializar JSON/columnas innecesarias. |
| Indicadores: `IndicatorSnapshotService.cs`, `IndicatorQueries.cs` | Lecturas no tracking y snapshots persistidos. | Medir reconstrucciones/pasadas mensuales y consultas repetidas al cargar página; comprobar si se regenera snapshot aunque fuente no cambió. | Política y cierre mensual definen fecha de corte; no invalidar snapshots sin pruebas de equivalencia. |
| Vacaciones: `PlanificacionEnvioService.cs`, servicios de planning/ledger | Varios repositorios/servicios usan `AsNoTracking`; commits recientes incorporan ledger V2, atomización e idempotencia. | Perfilar N+1 y carga masiva por colaborador/período; proyectar solo columnas consumidas; asegurar filtros/paginación SQL en pantallas de catálogos/historial. | Cambiar orden FIFO, identidad de vínculo, evidencia, vigencia o transacción cambia resultado financiero/operativo. |
| Consolidación: `VacationConsolidationOrchestrator.cs`, `VacationConsolidationStateService.cs` | Consultas no tracking; comentarios/documentación reconocen execution strategy y reintentos; evidencia y estado persisten. | Bucle con `AnyAsync` por empleado puede producir N+1 (ver bloques de empleados, cierres, tracking); agrupar claves y consultas en batch si plan confirma. | Reintentos requieren idempotencia/atomicidad; modificación puede romper evidencia C3/C4 o duplicar escritura. |
| Integraciones/scheduler: `IntegrationSchedulerService.cs`, `IntegrationRunner.cs`, `IntegrationFlowRunner.cs` | Scheduler duerme en memoria entre ocurrencias; SQL revalida y claim previene duplicados; `AsNoTracking` para lecturas. | Medir consultas por job, tamaño de lotes y `SaveChanges` dentro de ciclo. Evitar reducir persistencia de run-step/evidencia sin reglas de auditoría. | Automatizaciones deben conservar `IntegrationRuns`, recuperación y límites externos. No revertir scheduler. |
| Ceses/Zoho: `CesadoService`, `ZohoKardexSyncService`, historiales | Lecturas con proyección y diversos índices migrados. | Revisar actualizaciones ciegas donde payload no cambió y cargas por expediente; estimar tamaño de JSON e historial. | No omitir auditoría, preservación histórica ni desactivación de activos. |
| Maestros y UI: servicios de `GestionMaestros`, componentes portal | Caché en memoria compartida para portales/maestros; lecturas selectivas en servicios. | Instrumentar roundtrips por navegación, filtros que cargan toda tabla y polling de vistas administrativas. | Caché puede mostrar valores obsoletos; la página de automatización tiene temporizador UI de 3 s, distinto del scheduler y potencial fuente de solicitudes. |

## Consultas y N+1 priorizadas para inspección con planes

1. `VacationConsolidationOrchestrator`: consultas `AnyAsync` dentro de iteración de empleados (closures/tracking); comprobar cardinalidad real y roundtrips por corrida.
2. Workbench/remuneraciones: capturar trace por apertura de colaborador y contar consultas por empleado/período; revisar filtros de estado/fecha contra índices reportados.
3. Planning y matriz: capturar pantalla completa con carga inicial y acciones; comprobar consultas repetidas a balances/disponibilidad y proyecciones de ledger.
4. `IndicatorSnapshotService`: capturar vista de indicadores y job de snapshot por separado; comparar cache/snapshot contra recomputación.
5. Carga de historiales/evidencias y conciliación: verificar límites/paginación y tamaño de JSON; no materializar evidencia si solo se requiere conteo/estado.
6. Flujos de sincronización: medir lecturas previas + upserts por lote, porcentaje de filas sin cambios y transacciones/SaveChanges.

## Criterios de optimización (no cambios autorizados)

- Read-only: `AsNoTracking` está presente en numerosas rutas; usar DTO/select antes de `ToListAsync` donde el caller consume pocos campos. No repetir `AsNoTracking` mecánicamente.
- Paginación: llevar filtros, orden estable y `Take` a SQL; usar keyset para históricos grandes si UX lo admite. Preservar conteo total solo si requerido.
- N+1: reemplazar por consulta agrupada o batch por claves; verificar plan y tamaño intermedio. Evitar `Include` de colecciones grandes.
- Escrituras: comparar valores normalizados y marcar solo cambios reales; agrupar `SaveChanges` solo si la unidad atómica y las restricciones lo permiten.
- Transacciones: acotar duración; no hacer HTTP externo dentro de transacción SQL. Con retries, usar execution strategy y operación idempotente.
- SQL Server: registrar Query Store, plan, lecturas lógicas, CPU, esperas, bloqueo y parámetros. Evitar extrapolar desde datos locales.
- Seguridad/dominio: mantener `EnsureCanWriteAsync` en escritura, identidad efectiva, filtros globales, constraints, unicidad/idempotencia y evidencia. Este informe no propone relajar ninguna regla.

## Formato de evidencia para cada cambio futuro

Guardar `query_id`/hash de consulta, ventana, parámetros anonimizados, plan estimado/real, duración y percentiles, CPU/lecturas, filas leídas/devueltas, llamadas por pantalla/job, tasa de escrituras y resultado funcional. Aceptación y umbrales se fijan antes del cambio con el dueño funcional; no hay porcentaje objetivo inventado en este diagnóstico. Rollback: revertir query/cambio individual y verificar reconciliación funcional.
