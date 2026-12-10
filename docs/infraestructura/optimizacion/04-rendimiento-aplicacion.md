# 04 · Rendimiento de aplicación y capacidad operativa

## Base conocida

El encargo reporta App Service B1 Linux de una instancia, 1 núcleo/1.75 GB, memoria media app 181.7 MB y pico cercano a 270 MB, CPU acumulada 1.54 h, 52,970 solicitudes/30 días, latencia media 164 ms, uso productivo sin adopción multiusuario. Son métricas reportadas, no verificadas aquí. El margen observado de memoria parece amplio frente al límite nominal, pero concurrencia y definición del contador no están confirmadas. La media de respuesta no describe percentiles, circuitos ni latencia de reanudación de SQL.

## Análisis por dimensión

| Dimensión | Evidencia de repositorio | Hallazgo/prioridad | Validación y aceptación |
|---|---|---|---|
| CPU y carga conjunta | Web, API y jobs co-residen; App Service de producción reportado B1. | P1: medir solapamiento de cron, sincronizaciones y requests antes de ampliar plan o aislar worker. Un núcleo hace plausible contención, no la demuestra. | App Service CPU por minuto correlacionada con `IntegrationRuns`, endpoint, duración y errores; prueba QA con jobs + navegación. Aceptar solo contra SLO acordado. |
| Memoria/circuitos | Blazor Server mantiene circuitos; reportes iniciales indican 181.7/270 MB. | P2: medir working set y tasa por circuito/concurrencia, GC, reconnects; revisar objetos retenidos solo si tendencia existe. | App Insights/runtime counters por número de sesiones; concurrencia representativa, sin crecimiento sostenido ni desconexiones fuera del umbral acordado. |
| Latencia | Media reportada 164 ms, sin distribución. SQL serverless puede pausar. | P1: separar tiempo app, SQL, HTTP externo y cold resume. Primera operación tras inactividad puede exceder UI timeout o reintentos. | p50/p95/p99 por ruta y primer query tras pausa; registrar cancelaciones, 5xx y retries. Aceptar según objetivos acordados. |
| Consultas y materialización | Lecturas EF suelen ser no tracking en servicios; workbench, indicadores, planning y consolidación tienen flujos complejos. | P1: trazas SQL y muestreo de consultas lentas; comprobar N+1 y lecturas vs filas devueltas. | Query Store + dependencias App Insights; mejoras sin cambio de resultado/calidad. |
| Sincronización incremental | Scheduler y ciclos de Buk/Zoho, `IntegrationRuns`, claims idempotentes; historial de optimización documentado. | P1: comparar filas recibidas, cambiadas, ignoradas, tiempo CPU/SQL y overlap con usuarios. Mantener scheduler snapshot/espera y claims atómicos. | Corridas representativas; sin omisiones/duplicados ni incremento de errores. |
| Escrituras/no-op | Entidades históricas y sync generan upserts; no se afirma que todas las rutas comparen valores. | P2: medir actualizaciones donde valores no cambian y logs/historial append-only antes de reducir escrituras. | Auditoría de muestra y conteo SQL UPDATE; reglas de vigencia/historial idénticas. |
| Caché/snapshots | `AddMemoryCache`; snapshots mensuales en SQL; invalidación de portales/maestros. | P2: medir hit ratio, duplicados/reconstrucciones y datos obsoletos. | Log de hit/miss, edad e invalidación; contenido igual a fuente y menor trabajo repetido. |
| UI y circuitos | Componentes Radzen/Blazor; deuda estructural en `docs/operaciones/deuda.md`; cambios recientes en planificación locales. | P2: no refactorizar a ciegas. Capturar renders, requests y memoria del circuito. Revisar temporizadores de componente por impacto de UI, no confundir con polling del scheduler. | Browser trace QA autenticado + métricas de servidor; misma interacción y menos trabajo redundante. |
| Jobs simultáneos | Scheduler único, posibilidad de flujos/jobs y acciones humanas concurrentes. | P1: mapear cron real, concurrencia y locks. No cambiar cron/funcionalidades para ahorro artificial. Evaluar throttling/serialización solo con pruebas. | Timeline por job, SQL waits/locks y p95 UI. Mantener periodicidad funcional; cero duplicados y sin deadlocks nuevos. |

## Optimizaciones ya implementadas que deben preservarse

- El scheduler no consulta SQL cada minuto; usa snapshot en memoria, espera próxima ocurrencia y se recarga por señales/revalidación opcional. Ver `docs/modulos/administracion/optimizacion-planificador-serverless.md` y `IntegrationSchedulerService.cs`.
- Claim de `LastFiredAt`, índice/prevención de corridas duplicadas y recuperación de ocurrencias se mantienen.
- Warm-up inicial es best-effort, timeout 60 s y no debe demorar el inicio por cold SQL (`DatabaseWarmupService.cs`, commit `e9c3f7a`).
- Servicios de lectura ampliamente usan `AsNoTracking`; `AddDbContextFactory` da contextos independientes por operación Blazor.
- Ledger V2 mantiene idempotencia, unicidad, evidencia y transacciones con execution strategy. No optimizar removiendo consistencia o auditoría.

## Riesgos pendientes

La latencia promedio y conteo de solicitudes no permiten estimar concurrencia ni headroom. Falta perfil de circuitos SignalR, picos, errores HTTP, cold SQL, tiempos de proveedores externos, GC, CPU por job y plan SQL. El costo de un worker separado no se estima sin SKU/horas; debe confirmarse con la tarifa real de Claro/Azure. No se ejecutaron pruebas ni benchmarks.
