# Auditoría y certificación de endpoints vacacionales

> **Actualización Fase 2 (14/12/2026): NO APTO.** La evidencia local confirma invariantes agregadas del corte, pero la autenticación SELECT a producción no está disponible y no se ejecutaron dos corridas en una copia con Buk/notificaciones bloqueados. El resultado detallado al final de este documento distingue configuración local de producción y establece los bloqueos pendientes.

Fecha: 14/12/2026. Alcance: código, migraciones históricas archivadas y documentación local. No se ejecutaron endpoints, jobs, consultas SQL ni escrituras contra Buk o producción.

## Dictamen

**NO APTO para certificar producción en esta iteración.** El corte 100 local de referencia registra 955/955 colaboradores reproyectados, cero diferencias, cero bloqueos y cero hallazgos activos (`artifacts/regularizacion-auditoria-prod-v2/RESULTADOS_CORTE_100.md` y `artifacts/reproyeccion_100_apply.log`). Esos son resultados del corte, no una medición posterior a estos cambios. No se habilitó ni ejecutó ningún proceso productivo.

La auditoría estática encontró y corrigió dos defectos de control: los fallos de descarga/procesamiento del feed de solicitudes y de conciliación de planes no elevaban el resultado de la corrida; además, una conciliación incompleta podía no recuperarse si la siguiente lectura Buk no cambiaba la solicitud. La certificación final requiere la secuencia controlada de la sección «Validación pendiente» y una comparación antes/después sobre una copia aislada del corte.

## Inventario de rutas HTTP

El API está hospedado en `Ibr.Web`; `Ibr.Api` es una biblioteca de controladores, no un host separado. Cada acción de API identificada tiene una política explícita.

| Ruta | Servicio | Acceso | Efecto vacacional |
|---|---|---|---|
| `GET /api/vacations/kpis`, `/requests`, `/employees`, `/employees/{id}` | `IVacationAdminService`, `IVacationTeamService` | `ControlVacaciones`; el controlador limita empleado/alcance | Solo lectura de solicitudes, empleados, saldos, períodos e indicadores. |
| `GET /api/vacaciones/dashboard`, `/saldos`, `/solicitudes`, `/periodos/{id}`, `/colaborador/{id}/resumen` | `IVacationTeamService` | `ControlVacaciones`; identidad y ámbito de equipo validados | Solo lectura de saldos, solicitudes, planes, períodos, movimientos y evidencia expuesta. |
| `GET /api/planificacion/matriz` | `IVacationTeamService` | `ControlVacaciones`; ámbito del usuario efectivo | Lectura de proyección de planificación. |
| `GET /api/remuneraciones/empleados`, `/periodos`, `/empleados/{id}/detalle` | `IRemuneracionesWorkbenchService` | `RemuneracionesRead`; empleado limitado a empresa 2 | Solo lectura del espejo Ledger y solicitudes. |
| `PUT /api/remuneraciones/ledger/{id}/celda` | `IRemuneracionesWorkbenchService` | `RemuneracionesWrite` y `IImpersonationWriteGuard` en servicio | Escritura manual auditada del Ledger; es una operación administrativa, no un proceso de sincronización. Debe permanecer fuera de la corrida ordinaria y requiere autorización operativa. |
| `GET /api/vacaciones/movimientos/{id}/saldo` | `IVacationMovementService` | `RemuneracionesRead` | Lectura calculada desde movimientos. |
| `POST /api/vacaciones/movimientos/{devengo,goce,traspaso,vencimiento,compensacion,apertura}` y `POST /{movementId}/anular` | `IVacationMovementService` | `RemuneracionesWrite` y guard de suplantación en servicio | Escrituras manuales, idempotentes por claves del servicio, auditadas y proyectadas por el lector oficial. `apertura` es una ruta sensible y no forma parte de sincronización ordinaria. |
| `GET /api/vacaciones/colaborador/{id}/auditoria-fifo` | Servicio de auditoría FIFO | `RemuneracionesRead` | Solo lectura de trazabilidad. |
| `GET/PUT /api/configuracion/vacaciones` | `IVacationSettingsService` | `EffectiveStaff` | Configuración operativa de alertas; no debe confundirse con una fuente de saldos. `PUT` modifica la configuración del servicio, no tablas del motor vacacional. |
| `POST /api/integrations/endpoints/{id}/run` | `IIntegrationRunner` | `IntegrationsAdmin`; respeta `AllowManualRun` | Despacha un job por proveedor+código y persiste `IntegrationRuns`. La ruta es genérica, por lo que su alcance real depende del endpoint seleccionado. |
| `POST /api/integrations/connections/{id}/test` | `IIntegrationConnectionTester` | `IntegrationsAdmin` y solo `Development` | Prueba conectividad; no es un proceso de conciliación. |

Rutas candidatas a retiro: **ninguna identificada en este análisis estático**. Las rutas de movimientos/apertura y edición de Ledger no son duplicados del sync, pero deben excluirse expresamente de cualquier automatización.

### Comparación del inventario

| Elemento | Antes | Después de esta entrega |
|---|---|---|
| Acciones HTTP de los controladores de vacaciones, planificación, Remuneraciones y runner de integración | 27 rutas/acciones identificadas en los controladores enumerados arriba | Se conservan las mismas 27; no se agregó ni retiró ruta pública. |
| Jobs conectados al motor de integraciones relacionados con vacaciones | 13 (`employees`, `employees-history`, `vacations`, `companies`, `vacation-definitions`, `vacation-employee`, `vacation-ledger`, `vacation-consolidation`, `indicators-snapshot`, `indicators-opening`, `vacation-alerts-generate`, `vacation-alerts-send`, `cache-refresh`) | Se conservan los mismos 13. Los errores de etapas de `vacations` ahora se contabilizan como fallos/éxito parcial y la conciliación puede recuperar solicitudes relevantes sin cambios. |
| Sincronizador global `vacations` | Feed de solicitudes o reconciliación podía fallar y quedar reportado como éxito; la reconciliación se limitaba a solicitudes modificadas | Ambas etapas generan señal de fallo en `IntegrationRuns`; la reconciliación incorpora las solicitudes relevantes aunque no hayan cambiado. |
| Ledger, FIFO, aperturas, migraciones y contratos HTTP | Fuentes y reglas vigentes | Sin cambios. |

El conteo de jobs es el conjunto de implementaciones registradas por `DependencyInjection`; no afirma que las 13 filas existan o estén habilitadas en la configuración actual de la base.

## Jobs, frecuencia conocida y datos

Los horarios vienen de `IntegrationEndpoints`, no del código. La tabla expresa el último horario documentado en el repositorio, no una lectura en vivo de su configuración actual.

| Proveedor / código | Frecuencia documentada / ejecución | Servicio y finalidad | Lecturas y escrituras principales | Compatibilidad / riesgo |
|---|---|---|---|---|
| `Buk/employees` | Configuración en BD; frecuencia actual no certificada en archivos locales | `BukEmployeesJob` → `IBukSyncService`; empleados, vínculos, áreas/cargos | Buk; `Empleados`, `Areas`, `Cargos`, identidad/sync y logs Buk | No proyecta vacaciones por sí mismo. Su cambio de vínculos puede afectar la resolución de identidad; requiere correr antes de `vacations` cuando haya altas/cambios. |
| `Buk/employees-history` | Manual o configuración en BD; no se encontró cron verificable | `BukEmployeesHistoryJob` → `IBukSyncService` | Historial de empleados y vínculos locales | Misma dependencia de identidad; revisar su configuración real antes de secuenciarlo. |
| `Buk/vacations` | `0 3,12,17 * * *`, `America/Lima`; 03:00 pasada completa, 12:00/17:00 incrementales, según `VacationSyncService` y documentación de capacidad | `BukVacationsJob` → `VacationSyncService` | `Vacaciones_ApiBuk`, evidencia/seguimiento de consolidación, solicitudes, asignaciones, movimientos, `Vacaciones_LedgerFinal`, saldos Buk en `Empleados`, planes y proyecciones; no actualiza indicadores gerenciales directamente | Flujo ordinario principal. Protege feeds vacíos con historial y grupos ambiguos; un error técnico por colaborador conserva evidencia y reporta excepción. Requiere seguimiento de errores a nivel de etapa, corregido en esta iteración. |
| `Buk/vacation-definitions` | Manual; sin cron fijo en el repositorio | `BukVacationDefinitionsJob` → catálogo de definiciones | Buk; `Vacaciones_Definitions` y caché de definiciones | Debe completar catálogo antes de procesos que clasifican tipos; la sincronización ordinaria no crea otro motor de reglas. |
| `Buk/vacation-employee` | Manual, un empleado desde `SettingsJson.employeeId` | `BukVacationEmployeeJob` → `SyncEmployeeWithRunAsync` | Evidencia earned-vacations, saldos Buk, solicitudes, cierres/movimientos, asignaciones, planes y proyección del empleado | Reintento dirigido recomendado para excepciones individuales. No debe usarse como reconstrucción global histórica. |
| `Buk/vacation-ledger` | Código registrado; horario/configuración actual no hallados en migraciones consultadas | `BukVacationLedgerJob` → `IVacationBukLedgerPostingService` | Solicitudes, asignaciones, reservas y movimientos; proyecto oficial según posting | Escritura condicionada por `Vacations:BukLedger:Enabled` y `DryRun`. El sync `vacations` también llama a `ProcessAllBukPostingAsync` cuando esa opción está habilitada; no programar ambos sin confirmar su idempotencia/configuración conjunta. |
| `Buk/vacation-consolidation` | `0 7 * * *`, `America/Lima`; migración 92 lo creó con `AutoRunEnabled=0`. El inventario de producción del 14/12 registra el EndpointID 11 como activo por cron/manual, por lo que existe diferencia que solo resuelve una lectura controlada de configuración en ese ambiente | `BukVacationConsolidationJob` → `VacationConsolidationOrchestrator` | Evidencia `earned_vacations`, `Vacaciones_Consolidacion_Seguimiento`, `Vacaciones_Consolidacion_Evidencia`, `Vacaciones_Cierres` y lectura oficial del Ledger | Consulta aniversarios y pendientes; no es el proyector general. No inferir la habilitación automática desde el cron. Confirmar `IsEnabled`, `AutoRunEnabled` y `AllowManualRun` en el ambiente de certificación antes de planearlo. |
| `Internal/indicators-snapshot` | Diario 05:00 `America/Lima` (migraciones 12/94) | `IndicatorsSnapshotJob` → `IIndicatorSnapshotService.CapturePendingAsync` | `Indicadores_Snapshot_Mensual` y detalle de necesidad/captura | Separado del sync Buk para no crear snapshots por cada sync. Captura mensual idempotente según ciclo/calendario; respeta baseline y bloqueos. |
| `Internal/indicators-opening` | Depende de fila/configuración en BD; no se encontró una frecuencia vigente confirmada | `IndicatorsOpeningJob` → `CaptureOpeningPendingAsync` | Fotografías de apertura/ciclo de indicadores | Debe respetar ciclos de apertura y no sustituir capturas certificadas. |
| `Internal/vacation-alerts-generate` | Día 15 06:00 `America/Lima`; `AutoRunEnabled=0` según documentación/migración 95 | `VacationAlertsGenerateJob` | Snapshots operativos, alertas, detalle y cola de notificaciones | Genera alerta/outbox, no envía; requiere habilitación separada. |
| `Internal/vacation-alerts-send` | Lunes 07:00; `AutoRunEnabled=0`, `AllowManualRun=0` y opción de envío apagada según documentación | `VacationAlertsSendJob` | Cola/estado de notificación y proveedor de correo | Sin envío automático habilitado. Fuera del flujo de conciliación. |
| `Internal/cache-refresh` | Solo manual; el job rechaza cualquier trigger distinto de `Manual` | `CacheRefreshJob` | Caché local funcional, caché de definiciones, política de días vencidos y señal de refresco | No sincroniza ni recalcula saldos; el sync vacacional notifica directamente su señal cuando hay cambios proyectados. |

Además, la app registra alertas de ciclo de vida de vacaciones dentro de `VacationSyncService` (onboarding, cierre y truncas) y conciliación de planes. No son endpoints autónomos. La generación de indicadores no debe activarse desde ese servicio.

## Secuencia real observada en código

```mermaid
flowchart TD
    A[employees / employees-history<br/>maestros y vínculos] --> B[vacations<br/>earned_vacations]
    B --> C[validación, deduplicación e identidad]
    C --> D[onboarding, cierre V2 y truncas<br/>servicios oficiales de movimientos]
    D --> E[feed de solicitudes + estado approved]
    E --> F[upsert idempotente y verificación de ausencias]
    F --> G[conciliación de solicitudes y planificación]
    G --> H[posting Buk V2<br/>solo si Enabled]
    H --> I[proyección V2 oficial → LedgerFinal]
    I --> J[actualización de saldo informado Buk<br/>solo en pasada completa]
    I --> K[indicators-snapshot<br/>job diario separado]
    B --> L[vacation-consolidation<br/>job separado, cron según configuración]
```

`IntegrationRunner` verifica endpoint/conexión, `AllowManualRun`, exclusión de sync vacacional y corrida `Running` única; crea `IntegrationRuns`; ejecuta el job y cierra como `Success`, `PartialSuccess` o `Failed`. El índice único de corrida activa complementa la comprobación previa. La cancelación/fallo intenta cerrar la bitácora con un token independiente.

## Actualización aplicada

- Los fallos de lectura/upsert de solicitudes Buk y de conciliación de planificación se reflejan ahora en `VacationSyncResult` y se convierten en `Failed` en `IntegrationJobResult`; dejan de terminar artificialmente como éxito cuando las excepciones se habían registrado solo en logs.
- Los bloqueos devueltos por la proyección oficial se incorporan a los colaboradores fallidos de la corrida, además del log estructurado.
- La reconciliación considera solicitudes relevantes aunque Buk no haya cambiado sus campos. Así una segunda ejecución puede reparar una escritura parcial del espejo de planificación.
- Si el upsert de solicitudes falla luego de iniciar escrituras por lotes, la misma ejecución fuerza una reconciliación de los empleados locales elegibles, intentando reparar el estado parcial.
- No se alteraron `VacationOfficialLedgerProjection`, `VacationLedgerFinal`, FIFO, los servicios de movimientos, sincronización de maestros, SQL ni datos productivos. No se agregaron migraciones.

## Protección e idempotencia revisadas

- **LedgerFinal:** la proyección lee el lector oficial V2, valida identidad, bloquea evidencia/duplicados ambiguos, usa transacción serializable por empleado y no archiva filas simplemente ausentes de una proyección.
- **Buk y respuestas incompletas:** el sync conserva saldos previos ante respuesta de balance nula/mal formada; no interpreta un error HTTP como saldo cero. HireDate futura se omite por elegibilidad, no se reporta como fallo.
- **earned_vacations vacío:** si ya hay evidencia local se conserva el espejo y se omiten motores contables para ese colaborador.
- **Solicitudes:** feeds principal y approved se combinan/deduplican por ID; transiciones/cancelaciones se verifican antes de marcar ausencias; la rutina de planes es idempotente y no elimina planes originales del jefe.
- **Concurrencia:** `IntegrationRunner` bloquea una ejecución activa por endpoint; `VacationPlanningGate` evita cruce entre sync y escrituras de planificación; coordinador de feed serializa por empleado; plan reconciler usa gate; proyección usa transacción serializable.
- **Snapshots:** el sync no invoca `CapturePendingAsync`; la captura vive en job separado y el servicio de indicadores protege ciclos y aperturas.
- **Vínculos retroactivos:** la ruta manual puede escanear el feed completo de un empleado, pero no existe autorización para reabrir conciliación. Los casos ambiguos/de corte quedan preservados y deben mantenerse en revisión.

## Riesgos y compatibilidad

1. La configuración actual de endpoints (cron, zona horaria, `IsEnabled`, `AutoRunEnabled`, `AllowManualRun`, IDs de conexión) no puede certificarse solo con el código y difiere entre documentos históricos y el inventario de producción. No se hizo lectura SQL en esta intervención.
2. `VacationSyncService.SyncCoreAsync` trata empleados de forma aislada, pero sus etapas generales son parcialmente persistentes. Los nuevos contadores dejan visible un fallo; no convierten toda la corrida en una transacción global porque eso prolongaría bloqueos y no es compatible con el diseño por empleado/lotes.
3. La conciliación global tras un upsert parcial usa los empleados locales de la compañía; medir duración en QA antes de aumentar su frecuencia. La conciliación de solicitudes sin cambios se limita a empleados con solicitudes seleccionadas por la ventana de relevancia.
4. `vacation-ledger` y el posting condicional dentro de `vacations` pueden solicitar el mismo consumidor. No se confirmó si el endpoint independiente está registrado/habilitado ni su cron actual. Mantener deshabilitado hasta comprobar clave e idempotencia en el ambiente controlado.
5. La evidencia de corte 100 tiene cero hallazgos, pero no se ejecutó un dry-run posterior. No declarar que las nuevas corridas mantienen cero hallazgos por inferencia.
6. `employees`/`employees-history` mantienen su propia sincronización y política de omisión/circuit breaker; las corridas de vacaciones dependen de que la identidad contractual local ya esté actualizada.

## Validación ejecutada y pendiente

Ejecutado localmente, sin servicios externos ni base de datos real:

- `VacationSyncServiceTests`: **73 pruebas aprobadas**, incluidos el error de feed reportado como fallo y la recuperación de un plan espejo cuando la solicitud permanece sin cambios.
- Compilación dirigida de las dependencias `Domain`, `Application`, `Infrastructure`, `Api` y compilación de `Ibr.Tests`; se evitó reemplazar DLL bloqueadas por una instancia local de `Ibr.Web` que permanecía ejecutándose.
- Una advertencia CS9124 en `VacationAlertOrchestratorServiceTests.cs`, ajena a los archivos de esta corrección.

Antes de declarar APTO, ejecutar en una copia aislada restaurada desde el corte certificado:

1. Capturar conteos/sumas/hash por `EmployeeID`, `VinculoLaboralId`, `EarningPeriodId` de LedgerFinal, movimientos vigentes, asignaciones, API Buk, cierres, evidencias, planes y snapshots certificados.
2. Correr dry-run/diagnóstico oficial del motor disponible; confirmar cero diferencias y bloqueos iniciales.
3. Probar `vacations` con fixtures de respuesta completa, feed vacío con historial, error 404, respuesta mal formada, ambigüedad, solicitud nueva/aprobada/rechazada/cancelada/modificada/cruzando períodos, múltiples asignaciones, solicitud sin período atribuible y fallo parcial/reintento.
4. Probar `vacation-employee` y `vacation-ledger` con `DryRun=true`; no activar escrituras de posting en producción.
5. Correr dos veces cada job en esa copia. Comparar movimientos, referencias, filas certificadas, planes e indicadores: segunda corrida sin duplicados ni cambios no explicados.
6. Ejecutar `indicators-snapshot` solo en la ventana/ciclo de prueba y verificar que las capturas históricas no cambien.
7. Verificar estados y contadores `IntegrationRuns` para éxito, éxito parcial, fallo, cancelación, bloqueo y retry; reconciliar conteos con logs por `IntegrationRunId`.
8. Emitir comparación firmada antes/después y revisar cualquier feed retroactivo ausente o modificado como excepción, sin aplicar reconstitución automática.

No hay procedimiento de rollback de datos necesario para estos cambios de código porque no se ejecutaron escrituras ni se alteró el esquema. En el entorno de certificación, ante diferencias o fallos se debe detener el siguiente job automático, conservar `IntegrationRuns`/logs y la copia de evidencia, corregir la configuración o el código y repetir desde una copia limpia; no editar LedgerFinal directamente. El rollback de publicación es volver al artefacto anterior y mantener jobs nuevos deshabilitados hasta diagnóstico.

## Fase 2 — certificación definitiva (14/12/2026)

### Dictamen

**NO APTO para certificar ni habilitar una configuración definitiva en producción.** La copia local conserva las invariantes cuantitativas del corte 100, pero no se ejecutaron jobs sobre ella: la aplicación tiene credenciales locales que apuntan a producción y no se demostró un host de pruebas aislado de Buk y notificaciones. La consulta productiva de solo lectura tampoco fue posible: la conexión configurada usa `Active Directory Default`; `sqlcmd` intentó `ActiveDirectoryIntegrated` y Entra respondió `InteractionRequired` antes de ejecutar el SELECT. No se solicitaron permisos, no se cambiaron configuraciones y no se ejecutaron endpoints.

Este dictamen no reabre ni altera la reconstrucción histórica. Las 73 pruebas aprobadas y el corte documentado siguen siendo la línea de partida. La certificación definitiva requiere completar los bloqueos de la sección final.

### Configuración real: alcance de la evidencia

La única configuración consultada fue la de `localhost / ibr_management_fase2`, por SELECT. **No es una lectura de la configuración actual de producción.** `docs/database/17-normalizacion-fase2-despliegue-y-validacion.md` registra que esta base provino de una copia BACPAC local, conservó los datos del corte y tuvo reproyección con cero diferencias/bloqueos antes de la adopción de esquema 101. La consulta actual confirma invariantes agregadas, no hashes ni identidad por vínculo/período.

La cadena local apunta al servidor productivo `sql-ibrmanagement-prod.database.windows.net` y base `sqldb-ibrmanagement`; por seguridad no se inició la aplicación ni se invocó ningún job con esa configuración. En los secretos locales solo se inspeccionaron nombres de configuración de conexión, token Buk y scheduler; no se imprimieron valores. No se pudo consultar configuración efectiva de posting en Key Vault ni verificar el destino de correo.

| Métrica del clon local | SELECT observado | Corte de referencia | Lectura |
|---|---:|---:|---|
| LedgerFinal | 2.290 filas; 955 colaboradores; saldo pendiente 17.120,3323 | 2.290; 955; 17.120,3323 | Coincide en agregado. |
| Duplicados por `(EmployeeID, Periodo, Tipo)` | 0 grupos | 0 reportados | Coincide en esta clave agregada; no sustituye hash por vínculo/período. |
| Movimientos | 15.380 total: 14.374 `Vigente`, 1.006 `Anulado` | 15.380: 14.374/1.006 | Coincide. |
| Solicitudes / asignaciones | 5.276 / 537 | Sin hash de referencia incorporado a este corte | Conteos observados, equivalencia no certificada. |
| Cierres | 1.216 | Sin hash incorporado | Conteo observado. |
| Evidencia / seguimiento consolidación | 584 / 67 | Sin hash incorporado | Conteos observados. |
| Fotografías mensuales | 9.218 | Sin hash incorporado | Conteo observado; inmutabilidad no probada en esta fase. |
| Planificación | 315 | Sin hash incorporado | Conteo observado. |

La reproyección inicial de esta fase no se ejecutó; por tanto, los «cero diferencias, cero bloqueos y cero hallazgos» son los del informe del corte, no una repetición actual.

### Endpoints configurados en el clon

Las siguientes filas son una fotografía local de `IntegrationEndpoints` e `IntegrationRuns`, no de producción. La duración promedio usa todas las corridas terminadas del clon. `Última` corresponde a `StartedAt`; cron indica `America/Lima`.

| ID / código | Cron local | Enabled / AutoRun / Manual | Última corrida local (resultado; duración) | Promedio | Evaluación funcional |
|---|---|---|---|---:|---|
| 1 `companies` | — | Sí / Sí / Sí | Sin corridas | — | Maestro requerido por identidad empresarial; horario real no probado. |
| 2 `vacation-employee` | — | No / No / Sí | Sin corridas | — | Reintento dirigido por empleado; mantener manual. |
| 3 `vacations` | `0 3,12,17 * * *` | Sí / No / Sí | 14/12 08:13; `PartialSuccess`, 391,17 s | 383,93 s (12) | Sincronización vacacional principal. |
| 4 `vacation-definitions` | — | Sí / Sí / Sí | Sin corridas | — | Catálogo; manual/eventual salvo cambios. |
| 5 `indicators-snapshot` | `0 5 * * *` | Sí / No / Sí | 11/12 04:11; `Failed`, 15,49 s | 28,42 s (9) | Separado del sync; fallo reciente requiere diagnóstico. |
| 6 `employees` | `0 4 * * *` | Sí / No / Sí | 14/12 08:00; `Success`, 785,64 s | 799,58 s (12) | Maestro y vínculos; tarda ~13 min. Confirmar secuenciación con vacaciones. |
| 7 `employees-history` | — | Sí / Sí / Sí | Sin corridas | — | Historial de vínculos; no asumir dependencia diaria sin medir. |
| 8 `vacation-alerts-generate` | `0 6 15 * *` | Sí / No / Sí | Sin corridas | — | Genera alertas/outbox; validar calendario y snapshots antes de programar. |
| 9 `vacation-alerts-send` | `0 7 * * 1` | Sí / No / No | Sin corridas | — | No se validó proveedor ni destino; no habilitar envío. |
| 10 `ceses-autosync` | `0 8,13,18 * * *` | Sí / Sí / Sí | 14/12 18:00; `Success`, 0,28 s | 0,28 s (26) | Puede afectar elegibilidad; revisar orden respecto a sync. |
| 11 `vacation-consolidation` | `0 7 * * *` | Sí / No / Sí | 14/12 12:00; `Success`, 17,84 s | 19,22 s (7) | Evidencia/cierres separado; no certifica el flujo principal. |
| 12 `indicators-opening` | `0 5 * * *` | Sí / No / Sí | 11/12 06:27; `Failed`, 19,49 s | 19,49 s (1) | Flujo de apertura; fallo observado impide certificar automatización. |
| 13 `cache-refresh` | — | Sí / No / Sí | 12/12 20:26; `Success`, 0,55 s | 0,36 s (3) | Mantenimiento de caché; manual en este clon. |

`vacation-ledger` está registrado en el código, pero **no tiene fila entre los 13 endpoints configurados en el clon**. No se infiere su presencia o estado en producción. En las últimas 5 corridas locales de `vacations`, 4 fueron `PartialSuccess` (las 3 más recientes y 1 de las 2 anteriores), con 6 fallos reportados en cada corrida parcial; no se atribuye causa sin el detalle por `RunID`. `indicators-snapshot` falló en 2 de sus últimas 5 corridas; `indicators-opening` falló en su única corrida.

El SELECT de `IntegrationFlows`/`IntegrationFlowSteps` del clon devuelve un flujo `Sincronización integral Buk`: `IsEnabled=1`, `AutoRunEnabled=0`, cron `0 3 * * *`, zona `America/Lima`, política `Stop`, continuación `SuccessOnly`. Sus dos pasos habilitados son `employees` y luego `vacations`, con dependencia explícita de `vacations` respecto de `employees`. Por eso, en esta copia el cron del flujo no está activo y las corridas `TriggerType=Flow` no prueban ejecución automática. Producción sigue sin observarse.

### Evaluación y flujo

- `vacations` ya llama `ProcessAllBukPostingAsync` después de conciliar solicitudes cuando `Vacations:BukLedger:Enabled=true`; el job independiente `vacation-ledger` invoca `ProcessAsync` sobre el mismo servicio de posting. Son dos disparadores del consumidor y programar ambos puede evaluar/publicar el mismo conjunto dos veces. La idempotencia está diseñada en posting, pero no se midió el costo ni se probó concurrencia. Recomendación: conservar el job en código, no programarlo automáticamente hasta verificar configuración efectiva, solapamiento y una corrida controlada; elegir un solo disparador automático.
- `vacation-consolidation` consulta evidencia/aniversarios y pendientes, mientras `vacations` hace el flujo general y la proyección. El propósito es distinto; conservarlo separado. La hora local observada (`07:00`) no coincide con registros `StartedAt` a las `12:00`; confirmar zona efectiva y semántica del scheduler.
- `employees` precede a `vacations` en el flujo documentado. El promedio local es 13 min 19,58 s y `vacations` 6 min 23,93 s. El espacio nominal del cron no prueba dependencia temporal: el flujo debe esperar al maestro cuando cambien vínculos o demostrar que termina a tiempo. No aumentar la frecuencia sin datos de completitud e impacto.
- Mantener `indicators-snapshot` separado del sync para preservar fotografías, con la cadencia diaria solo después de resolver fallos y validar la ventana/ciclo. `indicators-opening` debe ser manual/controlado en ventana de apertura, no repetición diaria permanente sin ciclo válido.
- Generación y envío de alertas deben seguir separados. No habilitar `vacation-alerts-send` hasta certificar proveedor, destinatarios de prueba y supresión de envíos externos.
- Posting efectivo, `DryRun`, `OpeningRunId`, flags de alertas, credenciales y destinatarios no se leyeron en producción. Valores predeterminados de código/documentación no prueban los de Key Vault o BD.

```mermaid
flowchart LR
    A[employees / history / ceses] -->|vínculo y elegibilidad| B[vacations]
    B --> C[solicitudes y planes]
    B --> D[posting Buk V2 si Enabled]
    D --> E[proyección oficial a LedgerFinal]
    B --> F[consolidation independiente: evidencia y cierres]
    E --> G[indicators-snapshot en ventana propia]
    H[indicators-opening controlado] -. ciclo de apertura .-> G
    I[alerts-generate] --> J[outbox]
    J --> K[alerts-send separado; deshabilitado hasta certificar destino]
```

### Matriz propuesta (no aplicada)

La configuración productiva está **no observada**. “Actual” refleja solo el clon local; las recomendaciones no autorizan cambios.

| Endpoint | Actual en clon | Recomendación de horario/modo | Dependencias | Decisión propuesta | Riesgo pendiente |
|---|---|---|---|---|---|
| Flujo `Sincronización integral Buk` | Diario 03:00 configurado, `AutoRunEnabled=0`; pasos `employees` → `vacations` | Un único flujo diario tras validar fallos y ventana; evaluar 12:00/17:00 solo con benchmark y necesidad de frescura | `employees` debe finalizar correctamente antes de `vacations` (`SuccessOnly`, `Stop`) | Conservar; habilitación automática pendiente de certificación | Los cron de endpoints no se ejecutan automáticamente en el clon; producción desconocida. |
| `employees` | Diario 04:00; AutoRun no | Conservar diario y completar antes de `vacations` | Buk y cambios de vínculo | Conservar | SLA ~13 min; secuencia no medida. |
| `employees-history` | Sin cron; AutoRun sí | Manual/bajo demanda para cambios retroactivos | `employees` | Conservar manual; revisar AutoRun | Sin corridas locales. |
| `ceses-autosync` | 08:00, 13:00, 18:00; AutoRun sí | Conservar provisionalmente y ordenar antes de sync | Maestro de colaboradores | Conservar | Interacción no evaluada. |
| `vacations` | 03:00, 12:00, 17:00; AutoRun no | Mantener patrón provisional; serializar y condicionar a maestros | `employees`, vínculos, Buk | Conservar con criterio de salida | 4/5 últimas corridas locales parciales. |
| `vacation-ledger` | Sin fila en clon | Sin cron paralelo; elegir como único disparador solo con cambio aprobado que quite posting del flujo `vacations` y prueba | Feed y posting | Conservar en código; no configurar/retirar todavía | Doble disparador y flag efectivo desconocido. |
| `vacation-consolidation` | Diario 07:00; 7 ejecuciones | Mantener separado; confirmar zona y necesidad diaria | Evidencia, cierres y Ledger | Conservar provisionalmente | Cron y `StartedAt` no concuerdan. |
| `vacation-definitions` | Manual; AutoRun sí | Manual al cambiar catálogo | Buk | Conservar manual; alinear flags | Sin corridas locales. |
| `vacation-employee` | Deshabilitado; manual sí | Reintento puntual, nunca global | `vacations` | Conservar manual/deshabilitado | Sin corridas locales. |
| `indicators-snapshot` | Diario 05:00; AutoRun no | Separado; diario solo tras aprobar ventana y resolver fallos | Proyección/calendario | Conservar, revisar automatización | 2 fallos entre últimas 5; hashes ausentes. |
| `indicators-opening` | Diario 05:00; AutoRun no | Manual en apertura aprobada; no diario permanente | Ciclo de apertura | Actualizar a controlado/manual | Su única corrida local falló. |
| `vacation-alerts-generate` | Día 15 06:00; sin corridas | Separado; probar outbox en modo controlado | Snapshots/configuración | Conservar deshabilitado hasta prueba | Salida no observada. |
| `vacation-alerts-send` | Lunes 07:00; manual no | Deshabilitado hasta validar sink, destinatarios y supresión | Outbox y correo | Conservar deshabilitado | Riesgo de notificación externa. |
| `cache-refresh` | Manual | Manual o bajo demanda por señal | Caché de aplicación | Conservar manual | Poca evidencia de frecuencia necesaria. |

No se propone retirar endpoints en esta fase. Cualquier cambio productivo requiere lectura y aprobación en una ventana independiente.

### Pruebas, rendimiento e idempotencia

| Requisito | Resultado de fase 2 |
|---|---|
| Dos ejecuciones controladas con payload Buk idéntico | No ejecutadas: no se confirmó mock integral con persistencia ni aislamiento de Buk/notificaciones. |
| Hash/conteo antes/después de Ledger, movimientos, aperturas, solicitudes/asignaciones, planes, cierres, evidencias y snapshots | Solo conteos iniciales agregados del clon; no hay estado final porque no corrieron jobs. |
| Duplicados nuevos, diferencias, histórico/aperturas/fotos | No medido en esta fase. Los ceros del corte anterior no se extrapolan. |
| Success / PartialSuccess / Failed, fallo parcial y retry | Las pruebas unitarias ya aprobadas cubren reporte de error del feed y recuperación de plan sin cambio de Buk. El clon muestra estados anteriores; la matriz del runner no se ejecutó sobre copia. |
| Concurrencia | Guardas y serialización están documentadas en código; ejecución concurrente no probada en copia. |
| Completa, incremental y reconciliación sin cambios | Promedio local de `vacations`: 383,93 s; los datos no distinguen completa/incremental ni aíslan etapas. No hay benchmark después del cambio. |
| Consultas, escrituras y reprocesamiento | No instrumentados; los contadores del run no informan SQL ni empleados por etapa. |
| Posting, indicadores y alertas efectivos | Desconocidos fuera del clon; no se ejecutó el clon. |

No se afirma idempotencia de ejecución, cero nuevas diferencias, recuperación integral, rendimiento antes/después ni preservación de fotografías tras corrida. No se ejecutó ningún proceso productivo ni se modificó configuración/dato productivo.

### Bloqueos para cerrar certificación

1. Proveer identidad de solo lectura para producción o un extracto firmado por SELECT con endpoints, últimas corridas, dependencias y flags efectivos, sin secretos. La conexión actual falla antes de ejecutar consulta.
2. Preparar una copia restaurada desde el artefacto del corte 100 con SQL local único, Buk simulado por fixtures, sink de correo/outbox, Key Vault inaccesible y guardas que rechacen hosts externos. Verificar esas barreras antes de correr jobs.
3. Incorporar manifiesto/hash por claves funcionales del estado inicial y volver a ejecutar diagnóstico oficial de diferencias/bloqueos.
4. En esa copia, ejecutar dos veces payload idéntico y fixtures de cambio/fallo; medir consultas, escrituras y etapas; comparar hashes y probar solicitudes, derechos, vínculos, planificación y concurrencia.
5. Leer errores por `IntegrationRunId` de las corridas parciales y explicar los 6 fallos antes de proponer frecuencia definitiva. Confirmar orden real del scheduler y discrepancia entre cron y `StartedAt`.
6. Leer flags de posting y alertas desde configuración segura, sin imprimir secretos; probar notificaciones solo contra sink controlado.

Hasta completar esos pasos, la configuración productiva se considera desconocida y el dictamen permanece **NO APTO**. No inferir equivalencia operativa desde el clon ni desde los éxitos del corte.

## Fase 3 — certificacion ejecutable (2026-12-14)

### Aislamiento y limites

Se reutilizo la copia SQL local `ibr_vacation_cert_68dbbe17752b4b40a5455bf7e73460d2`, restaurable desde un backup local. El test exige servidor local conocido, nombre de base con prefijo `ibr_vacation_cert_` y autenticacion integrada; no crea scheduler hospedado, cliente HTTP real, resolvedor de secretos ni dispatcher de correo. Buk fue reemplazado por un fixture reproducible formado desde las tablas locales de empleados, `Vacaciones_ApiBuk` y solicitudes. Posting usa `Enabled=true, DryRun=true`. Los jobs se invocan manualmente con el runner; no hay cron activo durante la prueba. Produccion no fue objetivo de ninguna escritura ni ejecucion.

La copia parte del estado local equivalente al corte ya documentado: LedgerFinal 2.290 filas, 955 colaboradores y 17.120,3323 dias; movimientos 15.380 (14.374 vigentes, 1.006 anulados); fotografias 9.218. No se volvio a reconstruir ni conciliar el historico.

### Ejecucion observada

El test ejecutable `VacationPhase3LocalCopyCertificationTests` corrio el flujo real `employees -> vacations` mediante `IntegrationFlowRunner`, con el sync vacacional real y el fixture indicado. Dos ejecuciones consecutivas con la misma entrada finalizaron como `PartialSuccess` y tuvieron la misma huella por fila para LedgerFinal y movimientos; solicitudes, asignaciones, planes, cierres y fotografias de indicadores tambien tuvieron huellas iguales entre la primera y segunda ejecucion. No aparecieron grupos duplicados en la clave de Ledger ni claves de posting vigentes duplicadas. Posting se mantuvo DryRun y sin movimientos publicados por ese consumidor.

La comparacion antes/despues no fue neutra. La cifra de 1.620 no representa filas nuevas de la prueba: el estado inicial ya contenia 844 ajustes del proceso productivo del 14/12 (+69,1100 dias); la prueba local agrego 776 (+/−) por -373,3300 dias, totalizando 1.620 filas y -304,2200 netos. El fixture copia el espejo local `Vacaciones_ApiBuk`, no una respuesta Buk real. El analisis focalizado de la seccion siguiente determina que esos 776 ajustes reproducen diferencias entre ese espejo y los valores objetivo escritos por la corrida productiva. La convergencia de dos pasadas no prueba correccion contable.

En la primera ejecucion integral, el test se detuvo al detectar cambio en la huella EF de fotografias antes de llegar a recuperacion, ledger independiente y consolidacion. Una comparacion SQL directa de todas las columnas de `Indicadores_Snapshot_Mensual` entre la base fuente local y el clon dio cero filas distintas (9.218 filas en ambos, mismo maximo SnapshotID y ActualizadoEn); la contradiccion indica un defecto/inestabilidad en el fingerprint del test y debe corregirse antes de reusar ese control. En un segundo intento desde restauracion limpia, la captura inicial de filas completas agoto el timeout a los 40 s, antes de ejecutar jobs. La prueba actual queda bloqueada por el capturador y no certifica recuperacion ni consolidacion.

No se obtuvo medicion valida de queries/escrituras por etapa: el interceptor cuenta comandos cuando el flujo llega a ejecutarse, pero la corrida util no completo la captura final ni emitio el manifiesto de metricas. Tampoco se completo benchmark incremental, concurrencia o escenario controlado de cambio de solicitudes/derechos/vinculos. La duracion de 2 min 32 s de la primera prueba incluye flujo y snapshots EF, por lo que no representa tiempo puro de sincronizacion.

### Configuracion real de produccion, solo SELECT

Se consulto la base productiva mediante identidad Entra ya disponible localmente y `Active Directory Default`; no se imprimieron credenciales ni secretos. Hubo 13 endpoints configurados. `vacation-ledger` no tiene fila productiva, aunque su job existe en codigo. Configuracion observada:

| Endpoint | Actual (cron, America/Lima) | Enabled / AutoRun / Manual | Ejecucion reciente observada |
|---|---|---|---|
| `vacations` | `0 3,12,17 * * *` | Si / No / Si | 12 corridas; promedio 383,927 s; mas reciente 14/12 08:13, PartialSuccess, 6 fallos |
| `employees` | `0 4 * * *` | Si / No / Si | 12; promedio 799,578 s; mas reciente 14/12 08:00, Success |
| `vacation-consolidation` | `0 7 * * *` | Si / Si / Si | 7; promedio 19,215 s; mas reciente 14/12 12:00, Success |
| `indicators-snapshot` | `0 5 * * *` | Si / No / Si | 9; promedio 28,417 s; mas reciente 11/12, Failed |
| `indicators-opening` | `0 5 * * *` | Si / No / Si | 1; 19,49 s; Failed |
| `vacation-alerts-generate` | `0 6 15 * *` | Si / No / Si | Sin ejecuciones |
| `vacation-alerts-send` | `0 7 * * 1` | Si / No / No | Sin ejecuciones |
| `ceses-autosync` | `0 8,13,18 * * *` | Si / Si / Si | 26; promedio 0,283 s; Success |
| `companies` | Sin cron | Si / Si / Si | Sin ejecuciones |
| `vacation-employee` | Sin cron | No / No / Si | Sin ejecuciones |
| `vacation-definitions` | Sin cron | Si / Si / Si | Sin ejecuciones |
| `employees-history` | Sin cron | Si / Si / Si | Sin ejecuciones |
| `cache-refresh` | Sin cron | Si / No / Si | 3; promedio 0,357 s; Success |

El flujo productivo `Sincronizacion integral Buk` esta habilitado, AutoRun habilitado, diario `0 3 * * *` America/Lima; politica Stop/SuccessOnly y pasos `employees` antes de `vacations`. Esto difiere del clon local y confirma dependencia secuencial del flujo. El cron diario de `employees` a las 04:00 y el de `vacations` a las 03:00 son disparadores independientes: el flujo a las 03:00 impone el orden, pero no se demostro que el proceso de empleados concluya antes de ese horario. No se consulto contenido de secretos. El posting efectivo desde la configuracion segura no pudo corroborarse con el resultado SELECT; queda pendiente inspeccionar solo nombres/valores no secretos mediante el mecanismo autorizado de configuracion.

### Evaluacion de consumidores y propuesta (no aplicada)

| Proceso | Configuracion real | Recomendacion | Decision propuesta | Evidencia / riesgo |
|---|---|---|---|---|
| Flujo `Sincronizacion integral Buk` | Diario 03:00, automatico; employees -> vacations | Conservar y usar como secuencia canonica solo despues de corregir el orden/ventana para garantizar maestros completos | Conservar, revisar horario | Dependencia explicita; sin evidencia de SLA a las 03:00 |
| `employees` | Diario 04:00, automatico desactivado | Asegurar que termine antes del flujo vacacional; evitar dos sincronizaciones completas solapadas | Actualizar horario tras medicion | Promedio historico 13,3 min; hoy cron es posterior al flujo |
| `vacations` | Tres horarios; AutoRun desactivado; tambien invocado por flujo | Un solo mecanismo automatico y serializado; no habilitar ambos sin una politica de solapamiento | Conservar, definir un unico disparador | Produccion tiene partial success reciente; el flujo diario se solapa potencialmente con sus cron si se activan |
| `vacation-ledger` | Sin endpoint configurado; posting se invoca desde vacations si flag habilitado | No crear ni programar mientras posting permanezca dentro de vacations | Conservar job en codigo; no configurar | Prueba independiente no se alcanzo; posting del flujo en DryRun en clon |
| `vacation-consolidation` | Diario 07:00, AutoRun activo | Mantener separado; verificar serializacion y ventana despues de sync de empleados/vacaciones | Conservar provisionalmente | Finalidad distinta (evidencia/cierre), pero ejecucion no certificada en clon |
| `indicators-snapshot` | Diario 05:00, AutoRun inactivo | Mantener despues de proyeccion estable; resolver fallos antes de automatizar | Actualizar solo tras diagnostico de fallos | Dos fallos entre las ultimas cinco ejecuciones observadas |
| `indicators-opening` | Diario 05:00, AutoRun inactivo | Ejecutar solo en ventana de apertura aprobada | Actualizar a manual/controlado | Unica ejecucion observada fallo |
| Alertas generate/send | Generar dia 15; enviar lunes; AutoRun inactivo y manual no en send | Mantener separados y sin habilitar envio hasta probar sink/destinatarios | Conservar, no habilitar | Sin corridas; notificacion real bloqueada en certificacion |

### Dictamen

**NO APTO para certificacion definitiva / cambio de automatizacion.** Hubo ejecucion real del flujo en copia aislada e idempotencia relativa entre dos pasadas identicas, pero se observaron deltas de truncas aun no verificados individualmente, el control de fotografias por huella EF no es fiable y se agotaron los timeouts antes de completar recuperacion/consolidacion. No se certificaron concurrencia, clasificacion de fallo parcial en todos los casos, costo SQL ni cambios simulados independientes. La configuracion productiva se leyo, pero no se modifico. No se reabrieron datos historicos ni se ejecuto ningun endpoint productivo.

Para cerrar: reparar el fingerprint/capturador para comparar columnas persistidas sin cargar entidades completas ni bloquear la base; generar fixture Buk firmado y reproducible con expectativas por empleado-vinculo-periodo; validar los 1.620 ajustes; despues repetir desde restauracion limpia incluyendo retry, consolidacion dos veces y concurrencia; registrar comandos/duracion por etapa; y confirmar posting efectivo sin exponer secretos. No se requiere repetir autenticacion Entra: la consulta SELECT ya funciono con la sesion Entra existente. Fabrizio solo necesita intervenir si el equipo de identidad/configuracion no concede lectura de los flags efectivos de posting; se requiere permiso SELECT del valor no secreto o extracto que muestre Enabled/DryRun, sin secreto.

## Investigacion focalizada — ajustes de truncas (2026-12-14)

La certificacion integral queda pausada. Este analisis usa SELECT sobre produccion y sobre la copia local; no ejecuta jobs, no cambia datos ni reabre la reconstruccion del corte 100.

### Composicion exacta de las 1.620 filas

| Grupo | Filas | Colaboradores | Positivas | Negativas | Neto |
|---|---:|---:|---:|---:|---:|
| Ya existian antes de la prueba: corrida productiva del 14/12 | 844 | 844 | 844 | 0 | +69,1100 |
| Insertadas por la prueba con fixture local | 776 | 776 (dentro de esos 844) | 4 (+2,0800) | 772 (-375,4100) | -373,3300 |
| Estado observado despues de la prueba | 1.620 | 844 | 848 | 772 | -304,2200 |

Los 844 asientos iniciales tienen `CreadoEl` entre 08:13:09 y 08:14:43 UTC, `Fecha=2026-12-14` y claves Buk. El SELECT productivo identifica `IntegrationRunId=168`, endpoint `vacations`, inicio 08:13:08, fin 08:19:39 UTC, estado `PartialSuccess`, seis fallos; el patron temporal coincide con esos asientos. La tabla local replica esos 844 registros antes de la prueba. Por ello, 1.620 es el total combinado, no la cantidad insertada por la prueba.

### Diferencia Buk/runtime vs espejo local vs delta

El servicio que genera los asientos es `VacationBukTruncasPosting.ApplyAsync`, llamado por `VacationSyncService` despues de resolver el periodo de aniversario y procesar la evidencia `earned_vacations`. Por colaborador, vinculo y etiqueta del periodo:

1. `esperado` = suma de `EarnedDays` de las filas proporcionales elegibles de la respuesta recibida en esa ejecucion, redondeada a 4 decimales.
2. `reconocido` = suma con signo de movimientos vigentes reconocidos como truncas, incluyendo la apertura `Opening:Truncas`.
3. `delta` = `esperado - reconocido`, redondeado a 4 decimales. Solo omite diferencias de hasta 0,00005 dias. Si ya existe derecho consolidado, no publica el ajuste.

La respuesta Buk usada en la prueba fue **simulada**, no HTTP real ni fixture congelado de una respuesta Buk: `SnapshotBukApiClient.CreateAsync` construye `BukEarnedVacation` leyendo `Empleados`, `Vacaciones_ApiBuk` y solicitudes de la base local. La fecha del reloj de prueba fue 14/12. La consulta SELECT productiva de los mismos 844 asientos encontro 837 valores proporcionales en `Vacaciones_ApiBuk` (7 ausentes); 61 coincidian con el objetivo guardado por la corrida y 776 diferian. De esas 776 diferencias, 772 eran inferiores al objetivo (-375,4100 de delta simulado) y 4 superiores (+2,0800); el efecto neto -373,3300 coincide exactamente con las filas nuevas del test. La diferencia absoluta fue 377,4900 dias. El espejo abarca sincronizaciones entre 08/12 y 14/12, mientras la prueba sustituye la respuesta runtime por lo persistido en esas tablas. En el camino exitoso de `VacationSyncService`, `UpsertApiPeriodsAsync(... classifyOnly: true)` clasifica ambiguedad sin refrescar esas filas; por eso `Vacaciones_ApiBuk` no es un fixture de respuesta actual garantizado.

La comparacion cuantitativa de los 844 objetivos registrados por la corrida productiva contra la evidencia proporcional local arrojo:

- Espejo local disponible para 837 colaboradores; 7 no tenian fila proporcional.
- Entre los 837 comparables, 61 valores coinciden y 776 difieren.
- Las 776 diferencias se traducen exactamente en los 776 asientos insertados por la prueba: 772 deltas negativos por -375,4100 y 4 positivos por +2,0800; neto -373,3300. La discrepancia absoluta suma 377,4900 dias.
- Los 7 sin fila y 61 coincidentes no generan esos 776 asientos.

Casos representativos:

| Caso | Valor objetivo de la corrida 14/12 | Espejo `Vacaciones_ApiBuk` local | Efecto de fixture | Lectura |
|---|---:|---:|---:|---|
| EmployeeID 6682, negativo | 18,58 (`SourceRecordKey=BukTruncas:2026-2027:18.58`) | 18,08; `SincronizadoEl=08/12 06:29` | -0,50 | Actualiza al valor congelado de seis dias antes, no refleja la respuesta runtime del 14/12. |
| EmployeeID 17743, positivo | 18,42 | 19,09; espejo del 08/12 | +0,67 | La respuesta simulada excede el objetivo runtime guardado. |
| EmployeeID 6682, multiples | 17,42 de apertura certificada + incrementos diarios | Objetivo crece 17,75 (04/12), 17,83 (05/12), 17,92 (06/12), 18,08 (08/12), 18,25 (10/12), 18,33 (11/12), 18,42 (12/12), 18,50 (13/12), 18,58 (14/12) | El sincronizador guarda cada delta, no reemplaza la fila anterior. | Nueve ajustes reales en dias distintos suman 1,16; 17,42 + 1,16 = 18,58. Son actualizaciones sucesivas del objetivo, no nueve derechos adicionales. |

La multiplicidad es esperable en el patron incremental: del 04/12 al 14/12 hay 7.429 asientos Buk de truncas en 855 colaboradores; 848 tienen mas de uno y el maximo es 10. Cada asiento guarda el delta de un nuevo objetivo diario; la clave incluye empleado, vinculo, periodo, valor objetivo y fecha. En el replay, un valor obsoleto distinto para la misma fecha genera otra clave y puede insertar otro delta aunque la primera pasada haya sido idempotente frente a ese mismo fixture.

### Corte 100 y precision

Para 6682, el periodo se resuelve por aniversario: inicio 02/05 y etiqueta `2026-2027`. La apertura `Opening:Truncas` del `OpeningRunId=847` es 17,42. La corrida productiva registro como objetivo 18,58 y el ledger observado antes de las operaciones del corte tenia ese valor. Las fechas del asiento son 14/12 y corresponden al reloj del proceso. El modelo de delta contra el derecho de apertura es coherente con la proyeccion V2 del corte; la prueba no recalcula dias por una formula propia.

La diferencia de 0,50 dias de 6682 y el bruto de 377,49 dias no son ruido de cuatro decimales: exceden ampliamente la tolerancia 0,00005. Los incrementos reales de 0,08/0,09 observados por dia son variaciones del objetivo de Buk, no prueba de un error de redondeo.

Hay un caso que debe interpretarse con el corte, no contra el estado previo: EmployeeID 17245 tenia un componente `C4Evidence:Truncas` vigente por 0,33 antes del corte. La corrida del 14/12 sumo +0,09 y registro objetivo 1,17. A las 16:12, el corte 100 anulo ese componente C4 (motivo: par C4 sin derecho economico); el saldo vigente de ledger quedo en 0,84, igual a movimientos reconocidos vigentes. Esto explica por que el objetivo historico de la corrida y el saldo certificado posterior difieren 0,33. No se considera autorizacion para reponerlo: el corte prevalece sobre esa evidencia C4.

### Conclusion funcional

La causa raiz de los **776 asientos de la prueba** esta identificada: el fixture sustituyo la respuesta Buk actual por el espejo local de `Vacaciones_ApiBuk`, que para esos empleados representaba valores distintos y, en casos como 6682, estaba sincronizado seis dias antes. El motor calculo el delta esperado para ese payload, pero el payload no era representativo del estado Buk que produjo la corrida 168. Los 776 asientos no constituyen evidencia de un error contable de la corrida productiva y no deben promoverse a datos oficiales. No fueron escritos en produccion.

Los **844 asientos previos** si pertenecen a la corrida productiva 168, con 844 incrementos positivos por +69,1100 y objetivos anotados en claves idempotentes. La tabla no conserva la respuesta HTTP original, asi que el objetivo solo puede auditarse indirectamente con el asiento y el log de corrida, no volver a probarse contra el payload crudo. El caso 17245 demuestra ademas que los valores previos al corte no deben compararse sin considerar las anulaciones certificadas de C4.

No se cambio el servicio, el ledger, la configuracion ni los datos. Se detiene la ejecucion integral hasta sustituir el fixture por payloads Buk capturados y fechados, o por respuestas controladas que correspondan exactamente al corte/estado inicial que se va a probar. La raiz de las 776 diferencias queda resuelta como defecto del fixture; la correccion posterior del capturador y las demas pruebas de certificacion siguen pendientes.

## Certificacion funcional focalizada previa a produccion (2026-12-14)

Se detuvo la certificacion integral y se limito esta iteracion a obtener evidencia de origen, validar el defecto del fixture y corregir la prueba de metricas. No se reconstruyo el historico ni se escribio en produccion.

### Respuestas Buk congeladas

El 14/12/2026 entre 19:19 y 19:23 hora de Lima se consulto la API Buk de produccion exclusivamente con `GET`, limitada al host HTTPS `ibrlatam.buk.pe` y a las rutas de derechos, saldos y solicitudes. Se obtuvieron respuestas de los 890 colaboradores elegibles de la copia local: 890/890 sin fallos HTTP, 2.608 filas `earned_vacations`, 887 filas proporcionales por 10.678,98 dias, y 108 paginas de solicitudes. Los balances 404 se conservaron como respuestas de origen; no se reemplazaron por datos locales. La evidencia cruda y las respuestas de solicitudes se guardaron fuera del repositorio en `%LOCALAPPDATA%\iBr\Ekos\certification\buk-read-20261214`; `manifest.json` registra SHA-256 por respuesta de colaborador. La copia estable de la carpeta contiene las 890 respuestas y se verifico que el hash del manifiesto coincide con la captura temporal. SHA-256 del manifiesto: `C603FE946289F4E6E329DB15C85CF4403D7E5B1CE14BBE9082B490CE8B68B9D0`.

La captura prueba que hoy hay respuestas Buk recientes y reproducibles disponibles para armar el fixture. No prueba que el sincronizador las interprete correctamente, ni que representen el estado exacto a las 03:00 del 14/12: fueron capturadas despues de la corrida 168. Los archivos estan en almacenamiento temporal local y deben preservarse/exportarse a un artefacto controlado antes de desaparecer; no contienen credenciales, pero si datos laborales y no se incorporan al repositorio.

### Prueba corregida

Se restauro en `BukJobs.cs` la nota `Fallidos earned_vacations` calculada excluyendo los fallos identificados por etapa en solicitudes y reconciliacion de planes. Asi se mantienen las expectativas para el colaborador cuyo earned y balance fallan a la vez, sin etiquetar como earned los fallos de otras etapas. Ejecucion focalizada de `BukVacationsJobMetricsTests`: 4/4 aprobadas, incluida `counts_a_collaborator_once_when_both_stages_fail`; no se quitaron expectativas. La compilacion aislada emitio una advertencia CS9124 preexistente en `VacationAlertOrchestratorServiceTests.cs`, fuera de estos cambios.

### Estado de certificacion y release

La prueba `VacationPhase3LocalCopyCertificationTests` aun construye su cliente Buk simulado desde `Empleados`, `Vacaciones_ApiBuk` y solicitudes locales; por tanto, no consume el nuevo paquete congelado. Ademas, `IBR_VACATION_CERT_CONNECTION` no esta configurada en esta sesion, de modo que no se ejecuto ninguna sincronizacion sobre la copia aislada con las respuestas actuales. No hay evidencia funcional todavia de saldo antes/despues con datos temporalmente coherentes, ausencia de ajustes por colaborador, preservacion de fotografias/indicadores, recuperacion ni ejecucion de endpoints modificados. No se usa convergencia entre dos corridas como criterio de correccion contable.

La version estable de referencia para excluir los cambios no certificados es `83a57244fe6d43c971424096b6a696c57bf84011` (`release/gerencial-vacaciones-20261210`). El manifiesto de Database v2.0 nombra expresamente ese commit como base de aplicacion compatible con el contrato EF del esquema normalizado 101. Esta compatibilidad de codigo/esquema no equivale a autorizacion para aplicar v2.0: el propio expediente de release conserva NO-GO integrado por worktree multifrente sucio, diagnosticos y respaldo/restauracion productivos pendientes, autorizaciones operativas pendientes y certificacion vacacional incompleta. Excluir los cambios no certificados exige compilar y congelar el commit estable en un checkout limpio; no desplegar el worktree actual.

**Dictamen de esta iteracion: NO-GO para produccion.** La captura Buk y la prueba unitaria corregida no certifican el endpoint de sincronizacion. Mantener fuera del release los cambios no certificados de `VacationSyncResult`, `BukJobs` y `VacationSyncService` hasta ejecutar la prueba focalizada contra la copia aislada usando las respuestas congeladas, comparar el estado inicial/final por empleado-vinculo-periodo y conservar indicadores e historico. El release integrado sigue sujeto, ademas, a cerrar los bloqueadores de Database v2.0 ya documentados.

## Cierre ejecutable focalizado (14/12/2026)

### Aislamiento y entrada reproducible

Se restauró una copia SQL local desechable desde respaldo `COPY_ONLY` verificado mediante `RESTORE VERIFYONLY WITH CHECKSUM`: base fuente `ibr_vacation_cert_68dbbe17752b4b40a5455bf7e73460d2` y replay final `ibr_vacation_cert_replay8_20261214`. `IBR_VACATION_CERT_CONNECTION` se configuró solo en el proceso de prueba. El test rechaza servidores fuera de la lista local, bases sin prefijo `ibr_vacation_cert_` y autenticación no integrada. No se ejecutaron jobs productivos, scheduler alojado, cliente HTTP Buk ni notificaciones. El posting quedó en `DryRun`.

`VacationPhase3LocalCopyCertificationTests` consume los payloads reales de `%LOCALAPPDATA%\iBr\Ekos\certification\buk-read-20261214`; ya no construye respuestas desde `Vacaciones_ApiBuk`. Verifica el SHA-256 del manifiesto `C603FE946289F4E6E329DB15C85CF4403D7E5B1CE14BBE9082B490CE8B68B9D0`, de los 890 archivos de empleados y de `requested-vacations.json` (`81EF13FD0EFE1AF7906631D5E66D34F8F6D47056C45D22053F5F868D7502C458`). El manifiesto registra 890/890 capturas, 2.608 derechos, 887 registros proporcionales y 10.678,98 días. El reloj quedó fijado en `2026-12-15T00:23:44Z` (19:23 del 14/12, Lima), al cierre de la captura.

La captura es posterior a la corrida productiva 168 y al corte 100; el replay aplica ese estado Buk posterior sobre la copia certificada. No reconstruye el estado Buk del instante del corte ni autoriza reponer componentes anulados. Los payloads no se incorporaron al repositorio.

### Comparaciones y ejecuciones

La captura usa consultas SQL ordenadas por claves estables y SHA-256 por fila/tabla, leyendo columnas persistidas con `SqlDataReader`, sin materializar entidades EF completas. Se compararon LedgerFinal, movimientos, espejo Buk, solicitudes, asignaciones, planes, cierres, seguimiento/evidencias de consolidación, fotografías y detalle de indicadores. Se añadieron comprobaciones de procedencia y reconocimiento oficial de truncas.

Anclas iniciales: 2.290 filas LedgerFinal, 955 colaboradores, 17.120,3323 días; 15.380 movimientos (14.374 vigentes y 1.006 anulados); 9.218 fotografías. Además: 5.276 solicitudes, 537 asignaciones, 299 planes, 1.216 cierres, 584 evidencias y 67 seguimientos. Grupos duplicados de LedgerFinal y claves de posting vigentes duplicadas: cero.

| Medición | Primera pasada | Segunda pasada, payload y reloj idénticos |
|---|---:|---:|
| Estado | `PartialSuccess`, 0 pasos fallidos | `PartialSuccess`, 0 pasos fallidos |
| Duración | 17,05 s | 9,28 s |
| Comandos SQL observados | 8.023 | 6.035 |
| LedgerFinal / saldo | 2.293 / 17.161,7523 | Idéntico a primera |
| Movimientos | 15.422: 14.416 vigentes, 1.006 anulados | Idéntico a primera |
| Solicitudes / asignaciones | 5.288 / 537 | Idéntico a primera |
| Planes / cierres / evidencias / seguimiento | 308 / 1.216 / 637 / 67 | Idéntico a primera |
| Fotografías | 9.218; hash SQL igual al inicial | Hash SQL igual al inicial |
| Duplicados LedgerFinal / claves posting | 0 / 0 | 0 / 0 |

La primera pasada añadió 42 movimientos Buk `Onboarding`, por 41,4200 días, todos cotejados con filas `earned_vacations`; añadió cero ajustes `BukTruncas`. Las 15.380 filas iniciales de movimientos mantuvieron sus hashes, incluidas las anuladas por el corte. El incremento de saldo LedgerFinal (+41,4200) coincide con los movimientos nuevos. El test compara cualquier ajuste de truncas contra la respuesta congelada menos el reconocimiento oficial; el conjunto de ajustes en esta ejecución fue vacío. El posting `DryRun` evaluó 5.029 casos en ambas pasadas con contadores iguales.

En las filas `IntegrationRuns`, `vacations` quedó `PartialSuccess` con 53 fallos en la primera ejecución y 47 en la segunda; `employees` aparece `Success`, pero ese endpoint fue atendido por el stub de certificación, no por `BukEmployeesJob`.

Las huellas de todas las tablas comparadas fueron idénticas entre la primera y segunda pasada. El contador del interceptor no clasifica de forma fiable sus comandos `Other` como escrituras; por eso los conteos SQL anteriores no se presentan como número de escrituras ni como benchmark.

### Defectos encontrados y corregidos en la ejecución

Una ejecución sobre copia descartable detectó que el reconciliador de planes eliminaba elementos mientras iteraba la colección (`Collection was modified`). Se corrigió recorriendo una copia estable. También se movió la conciliación de planes después del posting y la proyección oficial V2: el orden anterior cambiaba asignaciones FIFO de planes entre la primera y segunda pasada. Con ambos cambios, la prueba focalizada terminó estable en `replay8` (1/1). `BukVacationsJobMetricsTests` aprobó 4/4, preservando la expectativa del colaborador que falla en earned y saldo simultáneamente.

### Dictamen

**NO-GO para certificar el flujo completo `employees → vacations` o aprobar estos cambios vacacionales para producción.** El replay certifica idempotencia contable del estado persistido con la entrada congelada, preservación de las 9.218 fotografías y los movimientos históricos, y trazabilidad de los movimientos nuevos. No certifica todavía el alcance completo del lanzamiento:

- `employees` fue sustituido por `SnapshotEmployeeJob`, un stub que informa los colaboradores locales. El job real de empleados y la dependencia entre cambios de vínculo y vacaciones no se ejecutaron.
- Ambas corridas vacacionales terminaron `PartialSuccess`; `IntegrationRuns` registró 53 fallos en la primera y 47 en la segunda. Persistieron avisos de `PendingReview` y bloqueos de proyección V2 por evidencia incompleta, identidad ambigua o baja confianza. Los logs se sanitizaron y no se atribuyeron uno por uno esos fallos a evidencia Buk; tampoco se certificó que los seis resultados recuperados correspondan a reintentos correctos.
- Solicitudes, planes y evidencias quedaron estables en la segunda pasada, pero no se completó una explicación fila por fila de todos sus cambios iniciales contra el payload Buk.
- La captura es posterior al corte. Este resultado no certifica sincronización de maestros, configuración efectiva de producción ni la integración de release con Database v2.0.

No hace falta intervención de Fabrizio para repetir el replay aislado. Para reconsiderar el dictamen se requiere una ejecución del job real `employees` antes de `vacations` en copia aislada, atribuir cada uno de los 47 resultados pendientes y explicar los deltas iniciales de solicitudes, planes y evidencias. Hasta entonces: excluir del release los cambios no certificados o mantener **NO-GO**; no habilitar los jobs productivos con base únicamente en estas corridas.

## Cierre de bloqueadores restantes para release (14/12/2026)

### Clasificación de 53 / 47 incidencias

Los `IntegrationRuns` 173 y 175 reportan `vacations` en `PartialSuccess`, con `Failed=53` y `Failed=47`. En ambos replays, el logger de `VacationSyncService` emitió exactamente 100 avisos de “Ledger V2 no se reproyectó”; no aparecieron excepciones de HTTP, persistencia ni del reconciliador. El código agrega las claves de `BlockedEmployees` del lector oficial al contador de incidencias. La causa común de etapa está confirmada: **bloqueo de proyección Ledger V2**, con severidad operativa alta para esas filas (no se proyecta ni se sobrescribe su saldo; requieren evidencia/revisión antes de automatizar).

La consulta SQL sobre el estado certificado inicial confirmó que, de los identificadores visibles en las notas históricas, los 52/53 del primer corte y 46/47 del segundo ya carecían de movimientos vigentes y de saldo LedgerFinal positivo antes del replay. Ninguno de esos identificadores visibles tenía un movimiento marcado `Revision` ni saldo LedgerFinal de confianza `Baja`. Son condiciones preexistentes de datos sin evidencia contable vigente, no nuevos movimientos erróneos ni regresiones del sincronizador. No se puede probar que esos casos sean recuperables automáticamente; la regla vigente los mantiene bloqueados.

La clasificación interna del lector histórico agrupa evidencia incompleta, vínculo ambiguo y baja confianza bajo un único motivo. Además, `IntegrationRuns.ErrorMessage` admite 1.000 caracteres y las notas antiguas repetían las listas de IDs; por ello no es posible reconstruir retrospectivamente los dos identificadores no visibles ni asignarles una subcausa individual. En el primer replay se añadieron 53 evidencias de Buk `NoEvidence` (50 respuestas completas sin derecho reconocido y 3 feeds vacíos); esto prueba que el flujo de earned conservó evidencia de esa captura, pero no sustituye la atribución faltante por colaborador para las filas de proyección. Los avisos de política `PendingReview` fueron 14 eventos aparte; son excepciones de política, no parte del conteo 53/47 ni autorización para inferir un derecho.

**Errores contables confirmados: 0.** La proyección bloqueada no escribe sobre esos casos; no se crearon truncas nuevas, no se duplicaron claves y se conservaron los movimientos históricos. **Excepciones de datos: 100 bloqueos de proyección agregados** (53 y 47 en las dos pasadas) y avisos de política separados. **Defecto operativo confirmado:** las notas confundían bloqueos V2 con fallos `earned_vacations` y duplicaban los IDs, con riesgo de truncamiento.

Los seis colaboradores que dejaron de aparecer entre listas no fueron recuperados contablemente: cada uno tuvo una solicitud cuyo estado/campos cambiaron en la primera pasada, no tiene movimiento ni saldo vigente, y no fue reintentado por la etapa de evidencia earned. La misma entrada dejó esas solicitudes sin cambios para la segunda pasada; como el sincronizador solo añade a la proyección los colaboradores cuyas solicitudes cambian, esos seis no volvieron a ser objetivos de proyección. La segunda ejecución estable demuestra idempotencia, no recuperación de estos bloqueos.

### Comparación SQL de deltas funcionales

Se ejecutaron comparaciones SQL de solo lectura entre la copia limpia y el replay por `VacationID` para solicitudes, `Id`/origen/solicitud para planes, y clave de evento (`IntegrationRunID`, empleado, vínculo, período, evaluación y huella) para evidencia. Los cambios comprobados fueron:

| Datos | Deltas iniciales | Comprobación funcional |
|---|---:|---|
| Solicitudes | 12 agregadas, 593 cambiadas, 0 retiradas | Las 605 filas agregadas/cambiadas están en el payload Buk capturado y coinciden en colaborador, fechas, días calendario/hábiles, estado, tipo y marcas de auditoría. Desajustes: 0. |
| Planificación | 10 agregadas, 2 cambiadas, 1 retirada | Las 10 nuevas son `BukEspejo`; todas enlazan a una solicitud Buk y sus fechas/días coinciden. La retirada corresponde a una solicitud ahora rechazada. Un plan `BukEspejo` cambió su desglose FIFO de 8,92 + 6,08 a 7,9167 + 7,0833 días (total 15,00) al actualizarse el saldo oficial; el otro plan modificado es manual `Aprobador` y solo normalizó la representación decimal del JSON (3,00 → 3). |
| Evidencias de consolidación | 53 agregadas, 0 retiradas/cambiadas | 50 `CompleteValid/NoEvidence` y 3 `Empty/NoEvidence`, todas asociadas a la primera corrida; no se convirtieron en movimientos contables. |

La segunda pasada dejó las huellas de solicitudes, planes y evidencias idénticas. Esto explica los cambios de primera pasada con Buk/reglas vigentes y conserva la distinción entre evidencia de consulta y derecho contable.

### Sincronizador real de empleados y esquema

En `ibr_vacation_cert_replay10_20261214`, restaurada limpia desde el respaldo verificado, ejecuté el `BukSyncService` real con `IBukApiClient` controlado construido del snapshot local; no se abrió conexión HTTP, no se leyeron credenciales y no se usó producción. El endpoint recibió 913 empleados, guardó 913, reportó cero errores técnicos, no activó el circuit breaker y conservó los anclajes de LedgerFinal, movimientos, solicitudes, asignaciones, cierres, evidencias y fotografías. Es evidencia de ejecución del sincronizador y su escritura sobre el esquema; no certifica una captura externa del endpoint `employees` de Buk.

El replay vacacional aprobado previamente sigue en `replay8`; no repetí la certificación completa. La prueba focalizada de métricas, ahora con la clasificación corregida, pasó **5/5**; `VacationSyncServiceTests` pasó **73/73**. La compilación conserva solo el aviso CS9124 preexistente de `VacationAlertOrchestratorServiceTests.cs`.

El esquema local usado por ambas copias tiene 71 tablas de usuario contando `SchemaMigrations` (70 tablas operativas); las 31 tablas candidatas están ausentes y `Vacaciones_LedgerFinal.LoteOrigen` también está ausente. La búsqueda de las 31 tablas candidatas y `LoteOrigen` en `.cs`/`.razor` bajo `src` dio cero referencias. El flujo real de empleados y el replay de vacaciones ejecutaron sobre esa forma normalizada sin depender de esos objetos: compatibilidad local con el contrato Database v2.0 / versión 101 comprobada; esto no es una lectura del esquema de producción.

### Corrección de observabilidad

`VacationSyncResult` separa ahora fallos earned de bloqueos de proyección V2 y conserva sus listas de IDs por categoría. `BukVacationsJob` ya no etiqueta como fallo earned un bloqueo del lector oficial; informa “Ledger V2 bloqueado por evidencia/identidad/confianza”. Se eliminó la repetición de la lista completa en el resumen de incidencias para mantener la nota por debajo del límite de 1.000 caracteres. La prueba de métricas verifica los 53 IDs completos y la capacidad del campo sin retirar expectativas previas. No cambia reglas contables, feeds, posting ni proyección.

### Dictamen final de alcance

**GO con exclusión condicionada de automatización vacacional.** Puede publicarse el código compatible con el esquema normalizado 101 y el flujo de empleados validado en copia aislada. La última lectura de configuración productiva documentada muestra `Sincronización integral Buk.AutoRunEnabled=1` con los pasos `employees → vacations`; antes de la puesta se debe deshabilitar el paso `vacations` (`IntegrationFlowSteps.IsEnabled=0`) y su ejecución manual (`IntegrationEndpoints.AllowManualRun=0`), manteniendo habilitado `employees`. El endpoint `vacations` ya tenía `AutoRunEnabled=0`, pero eso no detiene el flujo que lo invoca. No cambié la configuración productiva. Si esos dos flags no quedan deshabilitados y verificados por el responsable operativo, el dictamen operativo para mañana es **NO-GO**. Mantener también `vacation-ledger` fuera de programación independiente; el posting permanece dentro del flujo vacacional. Las filas que el lector V2 marca como bloqueadas deben seguir sin escritura automática; no deben “regularizarse” con saldos alternativos.

Alcance probado: compatibilidad de código con esquema 101, sync de empleados con respuesta local controlada, y replay vacacional idempotente con captura Buk congelada. Alcance excluido: activar el flujo vacacional en producción y afirmar resolución por persona de todos los bloqueos históricos. **No se modificó producción, Azure, migraciones ni datos productivos.**

## Resolución focalizada de bloqueos por elegibilidad (14/12/2026)

### Identificación y causa

Se recuperaron los **47 IDs completos** del `IntegrationRun` 175; el campo `ErrorMessage` estaba truncado en su nota duplicada, pero la lista inicial anterior a «Feeds earned_vacations» conserva los 47. En la copia `ibr_vacation_cert_replay8_20261214`, los 47 pertenecen a la empresa 2: **46 inactivos y 1 pendiente**. No hay ninguno activo. Los 47 carecen de `EmpleadoPeriodos`, movimientos vigentes y filas vigentes de LedgerFinal; tienen 71 solicitudes locales. Tampoco existe evidencia de consolidación del run 175 para ellos.

Buk contestó HTTP 200 a `GET employees/{id}` para los 47, entre 2026-12-15 03:03:43Z y 03:03:56Z (14/12, hora de Lima). Los estados actuales fueron **44 inactivos y 3 pendientes** (15310, 15635 y 19289); todos tenían `current_job` en el detalle, sin que eso los convierta en activos elegibles. No se solicitó `earned_vacations` ni `vacations_available` para ellos, conforme al criterio operativo de omitir a no activos. El archivo por colaborador conserva la respuesta de detalle y su SHA-256. Manifiesto SHA-256: `FD53E2BD87AF2F03C95CA2AE6C2359EA0236B16C58037A12A321ECEA77EB53E1`. La evidencia nueva está en `tests/Ibr.Tests/bin/Debug/net10.0/certification/buk-read-blockers-20261214-followup/`; cada hash de archivo fue verificado y dio cero discrepancias. La captura anterior `buk-read-20261214` permanece intacta.

La ausencia de los 47 en el paquete inicial es coherente con su alcance: había 913 colaboradores locales activos, se omitieron 23 ingresos futuros y se capturaron exactamente los **890 elegibles** (activos con fecha de ingreso no futura). Los 47 no eran activos elegibles. La etapa `earned_vacations` los omitió correctamente; la etapa global de solicitudes aún considera IDs locales de todos los estados.

El bloqueo V2 no fue una comparación entre truncas y stock ni un feed Buk vacío. `VacationSyncService` unía `requestEmployeeIds` con los objetivos de proyección sin volver a aplicar elegibilidad. Así, cambios de solicitudes de colaboradores no activos los enviaban al lector. Para ellos el lector hallaba cero movimientos, cero Ledger vigente, cero vínculos y ninguna evidencia de earned; `validEmptyObservation` tampoco aplica porque exige colaborador activo y vínculo/período actuales. El lector bloqueó correctamente una identidad que no podía proyectar. El defecto fue de selección/orquestación, no contable ni del lector.

Las 3 respuestas `earned_vacations` vacías válidas de colaboradores activos observadas en el replay anterior no pertenecen a este grupo: tenían filas Ledger históricas y ninguna solicitud; fueron aceptadas como `NoEvidence` y no generaron bloqueos. No se cambió la política contable para feeds vacíos.

### Correcciones y validación

- `VacationSyncService` vuelve a intersectar los IDs de solicitudes y posting con el conjunto elegible antes de reproyectar. También limita la conciliación de planes al mismo conjunto. Las solicitudes históricas pueden seguir reflejándose, pero un empleado inactivo o pendiente no dispara un cálculo V2 ni se reporta como fallo vacacional.
- `FrozenBukApiClient` ya no convierte un ID sin archivo en `earned_vacations=[]` o `vacations_available=null`. Distingue no capturado (`InvalidDataException`), HTTP 200 con array vacío, HTTP 404 y otros errores HTTP; la ausencia de cuerpo tras un 200 también falla explícitamente. Los detalles de empleado no capturados se clasifican como no capturados, nunca como 404.
- Prueba focalizada SQLite `SyncAsync_does_not_project_requests_for_inactive_employees`: aprobada. Verifica que la solicitud se preserve, no se llame earned para ese empleado, no se proyecte ni se creen movimientos.
- Prueba fixture `Frozen_fixture_distinguishes_empty_not_found_error_and_missing_response`: aprobada para respuesta vacía 200, ausencia de captura, 404 y 503, tanto en earned como en balances.
- Prueba de solo lectura sobre `replay8`, `Historical_blocker_ids_fail_v2_only_because_they_have_no_eligible_identity_or_ledger_evidence`: aprobada. Revalidó estados, ausencia de vínculos/movimientos/Ledger/evidencias y los 47 bloqueos del lector; no escribió en la copia.
- Captura Buk opt-in `Capture_blocker_employees_from_buk_with_get_only`: aprobada; 47 GET de detalle, cero GET de endpoints vacacionales por no haber activos. Solo utilizó HTTPS al host permitido, metadatos de conexión leídos desde la copia local y autenticación configurada; ningún job, endpoint de sincronización ni escritura productiva se ejecutó.

La prueba focalizada queda con el aviso preexistente CS9124 en `VacationAlertOrchestratorServiceTests.cs`; no se introdujeron dependencias ni cambios de esquema. El replay integral certificado anteriormente no se repitió ni se alteraron sus huellas.

### Dictamen actualizado

**GO condicionado para `vacations` respecto de este hallazgo:** los 47 casos no son trabajadores activos elegibles y la selección corregida evita que solicitudes globales los conviertan en fallos de proyección. Los colaboradores activos siguen bajo la lectura earned y las validaciones V2 existentes; no se fuerza `Success` ocultando excepciones de activos. No hace falta deshabilitar el endpoint vacacional por estos 47.

Este cierre focalizado no representa una nueva ejecución integral de `employees → vacations` ni una certificación de consumidores distintos. Antes de declarar GO del release completo debe publicarse el cambio de selección, comprobarse que la ruta activa usa ese artefacto y conservarse la configuración de producción sin deshabilitar `vacations`. No se escribió en producción ni se cambió configuración. La recomendación anterior de excluir o deshabilitar sincronización vacacional por estos 47 queda **supersedida** por este hallazgo y corrección; cualquier otra exclusión de release debe evaluarse por su propio bloqueo.

## Validación final integral pendiente — entradas temporales no compatibles (14/12/2026)

### Evidencia disponible y cobertura

Para cerrar la brecha del job `employees`, se obtuvo por HTTPS y únicamente con GET la respuesta paginada actual de áreas, cargos y `employees/active` de Buk, usando la conexión guardada en la copia local solo para resolver el cliente. La captura se hizo el 15/12/2026 03:29:42 UTC (14/12, 22:29 en Lima), conserva 268 áreas, 432 cargos y 923 empleados, y sus tres archivos verifican contra el manifiesto SHA-256 `A8854A4538BFFB6E22CD70712967BD6AC4964FAB097CAF21E5D60A755A486E75`. Está en `tests/Ibr.Tests/bin/Debug/net10.0/certification/buk-read-employees-20261214-followup/`; no sobrescribe los paquetes Buk previos. No se ejecutó ningún sincronizador con esa captura.

Al reloj de referencia del 14/12, el feed contiene 916 empleados activos de empresa 2; 18 tienen fecha de ingreso futura y 898 serían elegibles para earned/proyección. El paquete vacacional congelado previamente contiene 890 respuestas: solo 885 de los 898 IDs coinciden; 13 elegibles actuales no tienen earned/saldo capturado. Cinco respuestas del paquete anterior pertenecen a colaboradores que ya no están en ese conjunto elegible. La copia base registra 913 activos y 23 ingresos futuros. La diferencia 23→18 demuestra que los maestros del nuevo GET y las respuestas de vacaciones antiguas no representan el mismo corte; no se asumió que el conteo previo siguiera siendo correcto ni se rellenó ninguna ausencia como respuesta vacía.

La carencia también alcanza al sincronizador de empleados. Antes de ejecutarlo, la consulta SQL local identifica 1.278 filas que `BukSyncService.BackfillEmployeeDetailsAsync` consultaría con GET individual: 913 activas, 363 inactivas y 2 pendientes. El paquete recién capturado contiene la lista, no las respuestas `employees/{id}` requeridas por ese backfill. Entre las filas inactivas locales hay 38 con movimientos vigentes ligados y 42 con derechos Ledger ligados; deben conservarse y no se consideraron descartables por su estado. Sin las respuestas necesarias no se puede probar que la reconciliación de empleados preserve esos casos al correr sobre la copia.

### Base, flags y decisión

La base local `ibr_vacation_cert_replay10_20261214` tiene versión de esquema 101 y 71 tablas. Los anclajes que se deben conservar son 15.380 movimientos históricos y 9.218 fotografías. En su configuración de endpoints local, `employees`, `vacations` y `vacation-ledger` aparecen habilitados, con auto-run apagado y ejecución manual permitida. La prueba vacacional anterior fija explícitamente `Vacations:BukLedger:Enabled=true` y `DryRun=true`; estos valores de prueba no acreditan los flags efectivos de la aplicación que se pretende habilitar en producción. La configuración productiva no se consultó ni se modificó en esta ejecución.

**Dictamen definitivo de esta validación: NO-GO para habilitar el flujo integral Buk.** No se ejecutaron `employees → vacations` porque el fixture disponible no cubre 13 empleados elegibles del feed actual ni los detalles individuales que requiere el sincronizador real. Ejecutarlo con ausencia de captura convertiría cobertura faltante en errores operativos o mezclaría estados Buk de cortes distintos. Tampoco es posible afirmar aquí que los 23 ingresos futuros permanecen omitidos tras una actualización de empleados, ni que el modo `DryRun` probado coincide con el posting configurado para producción. No se alteró la copia, el motor, el histórico, los flags, la base productiva ni el esquema.

Para reconsiderar GO se requiere una captura Buk congelada, fechada y con hashes, coherente para este corte, que incluya los maestros/empleados, los detalles GET que el backfill demanda y earned/saldos para el conjunto elegible resultante; además, evidencia de los flags efectivos no secretos `Enabled/DryRun` del artefacto de aplicación que se publicará. La prueba debe correr desde una restauración nueva, ejecutar ambos jobs reales en orden y comparar los hashes iniciales/finales de movimientos y fotografías, además de solicitudes y proyección. La captura de lista actual aprobó como operación GET, pero no sustituye esa prueba.
## Certificación integral final con paquete Buk congelado (15/12/2026)

### Dictamen

**GO para habilitar el flujo integral employees → vacations con el modo de posting comprobado.** La ejecución real de ambos jobs sobre una restauración limpia de la copia local normalizada (esquema 101 / Database v2.0) completó dos corridas consecutivas con el mismo paquete Buk y el mismo reloj de referencia. Ambas terminaron Success, con 0 pasos fallidos. La segunda no cambió ninguna de las huellas persistidas comprobadas ni creó movimientos/postings adicionales. No se ejecutó ninguna escritura en producción ni se cambió configuración productiva.

Este GO cubre el flujo y configuración probados en la copia aislada. No equivale a despliegue ni autoriza cambios de base, ni reabre el corte 100.

### Paquete integral y cobertura

Se capturó una sola entrada reproducible mediante HTTPS/GET autorizado desde ibrlatam.buk.pe, entre 2026-12-15T03:49:12.967Z y 2026-12-15T03:55:02.552Z (14/12, hora de Lima). La captura incluye:

- 923 filas de empleados y hashes antes/después idénticos para el feed; 268 áreas y 432 cargos.
- 1.278 detalles individuales requeridos por el backfill: 1.276 HTTP 200, 2 HTTP 404 y 0 errores de transporte. Los dos 404 corresponden a identidades inactivas fuera del conjunto vacacional elegible.
- 903 respuestas earned_vacations HTTP 200, 0 HTTP 404 y 0 errores; 921 respuestas vacations_available HTTP 200, 0 HTTP 404 y 0 errores.
- Solicitudes: feed completo HTTP 200 con 10.779 filas; feed aprobado HTTP 200 con 10.287 filas.
- Elegibilidad estable durante la captura (eligibilityStable=true). La lista congelada distingue los 903 IDs con respuesta de derecho del conjunto maestro y no transforma respuestas ausentes en arreglos vacíos.

El manifiesto SHA-256 es D397725746272630EC5BF09772ECFA03944C6521136F4FE756BF6A4C225A6EE5; se verificaron sus nueve hashes de payload antes del replay. Ruta local de evidencia: tests/Ibr.Tests/bin/Debug/net10.0/certification/buk-integral-20261214-001. El paquete no reemplazó capturas anteriores. El reloj del replay coincide con finishedAtUtc del manifiesto.

### Copia, orden y resultados

La prueba restauró un respaldo local desechable, pasó RESTORE VERIFYONLY WITH CHECKSUM y ejecutó los jobs reales BukEmployeesJob y BukVacationsJob en ese orden, mediante el flujo configurado Sincronización integral Buk. No se creó scheduler, cliente HTTP vivo de Buk ni despacho de notificaciones. La copia es ibr_vacation_cert_integral07_20261214; SchemaMigrations reporta versión 101. El estado de origen al inicio fue:

| Datos | Inicial |
|---|---:|
| LedgerFinal | 2.290 filas / 955 colaboradores / 17.120,3323 días |
| Movimientos | 15.380 (14.374 vigentes, 1.006 anulados) |
| Solicitudes / asignaciones | 5.276 / 537 |
| Planes | 299 |
| Cierres / evidencias / seguimiento | 1.216 / 584 / 67 |
| Fotografías de indicadores | 9.218 |
| Grupos LedgerFinal / claves posting duplicados | 0 / 0 |

| Resultado persistido | Inicial | Tras 1.ª corrida | Tras 2.ª corrida |
|---|---:|---:|---:|
| LedgerFinal | 2.290 / 17.120,3323 días | 2.328 / 17.084,7523 días | Idéntico a 1.ª |
| Movimientos | 15.380 | 15.514 | Idéntico a 1.ª |
| Solicitudes / asignaciones | 5.276 / 537 | 5.288 / 597 | Idéntico a 1.ª |
| Planes | 299 | 308 | Idéntico a 1.ª |
| Cierres / evidencias / seguimiento | 1.216 / 584 / 67 | 1.216 / 640 / 67 | Idéntico a 1.ª |
| Fotografías de indicadores | 9.218 | 9.218, misma huella | 9.218, misma huella |

Los 134 movimientos nuevos se explican por evidencia Buk y el posting habilitado: 42 onboarding de truncas por +41,4200 días; 59 movimientos Buk de goce por -253 días; y 33 reatribuciones/reversiones del corte por +176 días, cada una vinculada a la reversión Buk y su solicitud. No se insertó ajuste BukTruncas. El delta neto de movimientos (-35,5800) coincide exactamente con el cambio del saldo LedgerFinal. Las 15.380 filas históricas iniciales, incluidas las anuladas, conservaron sus huellas.

El posting evaluó 5.031 casos en ambas corridas. En la primera: 58 publicados, 0 revertidos por el posting, 22 reservados, 122 en revisión y 4.829 omitidos; en la segunda: 0 publicados/revertidos, 22 reservados, 122 en revisión y 4.887 omitidos. Ambas ejecuciones tuvieron DryRun=false; la segunda no publicó de nuevo. La prueba confirmó igualdad de tablas comparadas entre primera y segunda corrida, cero duplicados de Ledger/posting y conservación íntegra de las 9.218 fotografías. Los contadores del interceptor SQL clasifican ciertos comandos como Other; no se interpretan como un conteo fiable de escrituras.

### Casos de preservación y excepciones

- Los 42 empleados inactivos con derechos Ledger y los 38 con movimientos vigentes del baseline se identificaron antes de correr; todas sus filas de Ledger y movimiento mantuvieron exactamente las mismas claves y hashes después de ambas ejecuciones. El job real de empleados no borró ni reconstituyó derechos históricos por estado laboral.
- Los 47 IDs de bloqueos V2 anteriores permanecieron sin nuevas filas Ledger ni movimientos; sus solicitudes históricas existentes continuaron presentes. El flujo terminó con 0 fallos de etapa y no generó proyecciones indebidas para ellos.
- Los 23 ingresos futuros del baseline no tuvieron llamadas de earned_vacations. Después de sincronizar empleados, el feed registró 25 IDs futuros y el job de vacaciones informó su omisión explícita; por tanto, los dos nuevos IDs del feed también quedaron fuera del devengo.
- Empleados conservó el histórico de solicitudes. La corrida añadió 12 solicitudes, 60 asignaciones, 9 planes y 56 evidencias; esas incorporaciones quedaron estables en la segunda ejecución.
- Quedaron excepciones de revisión no bloqueantes: 14 avisos PendingReview y 12 Unknown sobre política anual heredada sin valor, además de 122 casos de posting en revisión. Se conservan para revisión funcional; no se resolvieron inventando derechos ni movimientos. No hubo fallos de job.
- Los 3 registros con detección de inactividad quedaron pendientes de revisión de Cese y Liquidación por no existir confirmación de cese/revocación; no se aplicó desactivación destructiva.

### Flags efectivos y alcance

La configuración efectiva consultada en lectura para el App Service de producción muestra Vacations:BukLedger:Enabled=true, DryRun=false y MaxRequests=250; no se encontraron overrides de Key Vault para esos flags. El replay usó exactamente Enabled=true, DryRun=false, MaxRequests=250. Los secretos y valores ajenos a esos flags no se consultaron ni divulgaron. El proceso de captura Buk fue solo GET; los dos flujos y todo posting ocurrieron exclusivamente en la copia SQL local.

**Conclusión:** no se encontraron defectos funcionales bloqueantes en employees → vacations con el paquete capturado. Las escrituras iniciales están explicadas por respuestas Buk y reversas enlazadas, no por duplicación; la segunda ejecución demostró idempotencia, el histórico certificado y las fotografías permanecieron intactos y las excepciones restantes están clasificadas como revisión operativa. Se recomienda habilitar el flujo con la configuración comprobada, manteniendo el seguimiento de casos PendingReview, Unknown y revisión de posting. No se ejecutó ni autorizó un despliegue.
