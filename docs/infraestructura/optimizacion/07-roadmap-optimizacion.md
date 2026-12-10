# 07 · Roadmap de optimización guiado por evidencia

> Diagnóstico/planificación únicamente. Sin cambios de código, configuración, índice o datos. Las prioridades ordenan la recolección y decisión, no autorizan despliegues.

## Fases

| Fase / prioridad | Actividades | Evidencia requerida y criterio de salida | Riesgo, costo y rollback |
|---|---|---|---|
| 0 · P0 · Baseline y alcance | Confirmar configuración Azure/Claro, exportar costos 6–12 meses, identificar resource IDs, obtener métricas App/SQL, scheduler y Query Store. Congelar ventana de referencia y tráfico. | Dataset consistente con fechas UTC, recursos/costos atribuibles, percentiles/errores, SQL CPU/IO/sesiones, auto-pause y cron real. Sin ello no hay cambios. | Solo lectura; costo de consulta/exportación bajo pero verificar ingestión/retención. No aplica rollback. |
| 1 · P1 · UX de SQL serverless | Medir cold resume en inactividad controlada; confirmar health path, pool y telemetría. Comparar primera lectura, escritura segura, p95 y errores. | Resume latency p50/p95/p99, porcentaje de pausas, intentos/fallos, UX observada; definir SLO antes de elegir. | Riesgo de lentitud/fallo inicial; costo adicional no estimable. Revertir la variable experimental (p. ej. pool) y/o mantener SQL despierto si incumple SLO. Mantener Always On. |
| 2 · P1 · Consultas e índices | Correlacionar top queries Query Store con rutas/jobs, comparar DDL productivo con EF/migraciones, investigar las recomendaciones entregadas. Corregir primero proyección/paginación/N+1 si evidencia. | Plan + query_id, costo total por frecuencia, pruebas representativas, tamaño y write overhead. Cambio individual solo con aceptación funcional/performance definida. | Índices aumentan storage/escritura; cambios de query pueden alterar reglas. Script idempotente/transaccional solo tras aprobación; rollback preparado y probado. |
| 3 · P1 · Contención jobs/UI | Timeline App Insights/Monitor de corridas, CPU, SQL waits y latencia. Verificar solapamientos y una instancia. | Correlación repetible job→degradación; prueba QA bajo concurrencia representativa. | No deshabilitar jobs ni integraciones. Ajustes de concurrencia pueden demorar procesos; rollback a scheduling/serialización previa. Worker separado solo con business case. |
| 4 · P2 · Escrituras e históricos | Contar filas sin cambio, JSON/HTML, tablas temporales, logs y snapshots; revisar política de retención con dueños de datos. | Distribución por tabla/tamaño y regla legal/operativa de retención; comparar actualizaciones y costo. | Riesgo de perder evidencia/historia; no borrar ni archivar sin autorización, retención formal y recuperación verificada. |
| 5 · P2 · Caché/UI/circuitos | Instrumentar hit/miss/invalidación, queries por navegación, render y circuitos. Inspeccionar sólo pantallas con costo comprobado. | Trace autenticado reproducible con salida funcional equivalente; conteo solicitudes/queries/memoria por sesión. | Datos obsoletos o estados inconsistentes; rollback de una optimización por pantalla/clave de caché. |
| 6 · P3 · Arquitectura y capacidad | Reevaluar SKU B1, SQL serverless vs provisionado, aislamiento workers o escalado horizontal solo con 30–90 días de tendencia y escenarios de adopción. | Modelo costo/SLO con factura, crecimiento y carga multiusuario de QA; aprobación TI/Finanzas/Claro. | Costo recurrente y complejidad. Cambios reversibles en ventana aprobada, con plan de capacidad y retorno. |

## Registro por iniciativa

Antes de implementar llenar: hallazgo y prioridad; evidencia exacta (query_id, archivo:método, resource ID); motivo histórico; causa demostrada; alternativa; beneficio esperado medible; riesgo funcional; costo marginal/ahorro calculado; dependencias; validación/aceptación; estrategia de rollback; responsable y ventana. Comparar baseline y resultado en igual carga/ventana y registrar también resultados negativos.

## Puertas de decisión

1. **P0:** no existe modificación hasta obtener baseline y confirmar que configuración reportada coincide con el entorno.
2. **P1:** cada cambio se presenta y evalúa de forma independiente; no agrupar `MinPoolSize`, health checks, Always On, retries e índices en una misma liberación.
3. Ninguna optimización reduce autorización, guard de escritura, suplantación read-only, integridad, idempotencia, ledger, trazabilidad o funcionalidad.
4. No cambiar sincronizaciones, cron, endpoints o características para crear ahorro aparente.
5. No se inventan porcentajes: el beneficio se calcula solo después de baseline.
6. Cambios de esquema requieren autorización específica y migración SQL revisada; esta fase no incluye DDL ejecutable.

## Paquete mínimo de datos para cerrar diagnóstico

- SQL: `06-diagnostico-produccion.sql` + métricas Azure Monitor/Activity Log 30 días + facturación por recurso 6–12 meses.
- Aplicación: App Insights o logs estructurados con sampling documentado; requests, dependencias, excepciones, CPU/memoria y corridas.
- Configuración: App Service, SQL, health probes, WebSockets/affinity, variables efectivas sin secretos y estado Query Store/Automatic Tuning.
- Funcional: empleados activos, frecuencia/volumen de jobs y escenario de usuarios simultáneos esperado.
- Comercial: Claro confirma qué incluye tarifa base, soporte, región, descuentos, retención/ingesta y cargos variables.
