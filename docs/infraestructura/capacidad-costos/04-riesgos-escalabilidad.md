# 04 · Riesgos de escalabilidad, procesamiento y pausa

> Basado en código, configuraciones y migraciones. Los efectos reales de CPU/RAM/pausa requieren
> métricas de producción (`05-metricas-azure-requeridas.md`). Leyenda: **[CÓDIGO]**, **[ESTIMADO]**,
> **[PENDIENTE]**.

---

## 1. Inventario de procesamiento automático

### 1.1 Servicios hospedados (host-lifetime)

| Servicio | Cuándo corre | Toca SQL | Evidencia |
|---|---|---|---|
| `StaleIntegrationRunsCleanup` | **Una vez al arrancar**; marca corridas `Running` huérfanas como `Failed` | Sí, al inicio | `StaleIntegrationRunsCleanup.cs:13-83`; `Program.cs:80-83` |
| `DatabaseWarmupService` | **Una vez al arrancar**; precompila consultas de portales | Sí, al inicio | `DatabaseWarmupService.cs:22-53`; `Program.cs:84` |
| `IntegrationSchedulerService` | Duerme hasta el próximo cron (tope 1 día); **sin sondeo por minuto**; recarga por señal/reinicio; revalidación opcional (por defecto **0**) | Solo al cargar y al ejecutar jobs | `IntegrationSchedulerService.cs:30-119,125-272,613-629`; `appsettings.json:8-12` |

> **Corrección documental [CÓDIGO]:** `README.md:240` y
> `docs/arquitectura/presentacion/IBR_MANAGEMENT_ARQUITECTURA_Y_OPERACION.md:420` todavía dicen
> "revisa cada minuto". El código vigente **no** lo hace; la fuente de verdad es
> `IntegrationSchedulerService.cs` y `docs/modulos/administracion/optimizacion-planificador-serverless.md`.

### 1.2 Jobs ejecutados por el scheduler o manualmente

| Job / código | Cadencia | Auto-run | Escribe | Evidencia |
|---|---|---|---|---|
| `vacations` | **`0 3,12,17 * * *`** (3×/día) | Sí | `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, ledger, movimientos, saldos, trackings | `68_*.sql:26`; `BukJobs.cs:135-233` |
| `indicators-snapshot` | **`0 5 * * *`** (diario) | Sí | `Indicadores_Snapshot_Mensual` (5 pasadas) | `12_*.sql:27`; `IndicatorsSnapshotJob.cs:11-28` |
| `employees` | Cron en la fila de BD (**no sembrado en migraciones**) | Según fila | `Empleados`, `Areas`, `Cargos`, `Usuarios`, `EmpleadoPeriodos`, `SyncBukLog` | `BukJobs.cs:10-69`; `docs/integraciones/motor-conexiones-diagnostico-y-propuesta.md:69-80` |
| `companies` | Cron en la fila de BD (**no sembrado**) | Según fila | `Companies` | `BukJobs.cs:236-254` |
| `employees-history` | `NULL` (manual) | No | Historial/ceses | `53_*.sql:13-24` |
| `vacation-definitions` | `NULL` (manual) | No | `Vacaciones_Definitions` | `05_*.sql:27-31` |
| `vacation-employee` | Manual (1 empleado) | No | Ledger/solicitudes de 1 empleado | `BukJobs.cs:279-342` |
| `vacation-consolidation` | `0 7 * * *` | **No** (`AutoRunEnabled=0`) | Cierres, trackings, evidencias | `92_*.sql:52-82` |
| `vacation-alerts-generate` | `0 6 1 * *` | **No** | Alertas, detalle, notificaciones | `80_*.sql:154-159` |
| `vacation-alerts-send` | `0 7 * * 1` | **No** (y sin manual) | Estado de notificaciones | `80_*.sql:166-171` |
| `ceses-autosync` | `0 * * * *` | **No**; además `CesesAutoSync:Enabled=false` | Zoho, ceses, activos | `80_*.sql:177-182`; `appsettings.json:32-38` |

**Conclusión [CÓDIGO]:** hoy la carga automática real y garantizada es **`vacations` 3×/día +
`indicators-snapshot` 1×/día**; el resto de jobs pesados está apagado. La cadencia de `employees` y
`companies` es **[PENDIENTE]** (vive solo en la BD).

---

## 2. ¿Estos procesos impiden la pausa automática de Azure SQL Serverless?

**Veredicto: sí, hoy es altamente probable que la pausa automática no ocurra o sea muy corta**, por dos
causas independientes:

### 2.1 Causa decisiva: `MinPoolSize = 5` **[CÓDIGO]**

- `appsettings.json:105-110`: `"MaxPoolSize": 200, "MinPoolSize": 5`.
- `DatabaseOptions.cs:17-23` lo describe como "conexiones que el pool mantiene abiertas desde el arranque".
- `DependencyInjection.cs:74-79` lo aplica a la cadena real.
- El propio análisis lo señala como limitación nº 1 para la pausa
  (`docs/modulos/administracion/optimizacion-planificador-serverless.md:76-78`).

Una conexión **abierta** (aunque ociosa) mantiene el motor despierto. Con `MinPoolSize=5`, la base no
alcanza el estado de pausa. **Recomendación de solo lectura/operación:** `MinPoolSize=0` en producción y
validar con Azure Monitor. **No se cambió nada.**

### 2.2 Causa secundaria: actividad periódica y sondeos

| Factor | Evidencia | Efecto en pausa |
|---|---|---|
| `vacations` 3×/día | `68_*.sql:26` | Despierta la base a 03:00, 12:00 y 17:00 |
| `indicators-snapshot` diario 05:00 | `12_*.sql:27` | Despierta la base a diario |
| `employees`/`companies` cron desconocido | filas no sembradas | **[PENDIENTE]**; podría ser horario/diario |
| Health check de App Service contra `/health` | `HealthController` hace `SELECT 1`; `docs/.../optimizacion...:79-81` | Si está configurado, despierta cada minuto |
| Usuarios en horario laboral | `optimizacion...:82-83` | Actividad legítima continua |
| Heartbeat del scheduler | `IntegrationSchedulerService.cs:726-762` | Solo al arrancar y tras jobs; **no** cada minuto |
| Revalidación periódica | `RevalidationMinutes=0` | Desactivada por defecto |

**Ningún bucle consulta SQL cada minuto** (`IntegrationSchedulerService.cs:70-91,613-629`). El problema de
pausa es **conexiones abiertas + jobs + posible health check**, no un polling del scheduler.

### 2.3 Condiciones para que la pausa sea viable

1. `Database__MinPoolSize=0`.
2. Health check de App Service **sin SQL** (o desactivado).
3. Aceptar que `vacations`/`indicators` despiertan la base 4 veces/día.
4. Confirmar que `employees`/`companies` no corren con alta frecuencia.
5. "Always On" del App Service **no** mantiene despierta la base por sí solo; mantiene el **proceso**.

> Aun cumpliendo lo anterior, la pausa es *best-effort* y depende de Azure SQL Serverless
> (`optimizacion...:87-92`).

---

## 3. Riesgos de CPU, RAM y concurrencia

| # | Riesgo | Evidencia | Impacto |
|---|---|---|---|
| P1 | **Una sola instancia B1** para UI + API + jobs | `optimizacion...:96`; `despliegue.md:17` | Un sync pesado degrada la UI; no hay aislamiento |
| P2 | **Buk paralelismo 5 (hasta 16)** y 4 páginas concurrentes | `BukOptions.cs:31`; `appsettings.json:72`; `BukApiClient.cs:84,273-279` | Picos de CPU/red y de conexiones SQL |
| P3 | **Feeds completos en memoria** (`List<T>`, hasta 1000 páginas) | `BukApiClient.cs:79-84,245-294` | Presión de GC/LOH en B1 |
| P4 | **Snapshot de indicadores: 5 pasadas/día**, carga todo en memoria | `IndicatorSnapshotService.cs:54-97,710-731` | Pico diario de CPU/RAM y lecturas masivas |
| P5 | **Pool 200 + MARS + 16 workers** | `appsettings.json:105-110`; `DependencyInjection.cs:76-108` | Riesgo de agotar límites de Azure SQL |
| P6 | **N+1 en Zoho** (SaveChanges por fila) | `ZohoTrasladoSyncService.cs:54-97`; `ZohoKardexSyncService.cs:47-87,113-145` | Latencia y muchas round-trips si se activa |
| P7 | **N+1 en generación de alertas y consolidación** | `VacationAlertGenerationService.cs:50-161`; `VacationConsolidationOrchestrator.cs:200-248` | Coste O(empleados) por corrida |
| P8 | **Bloqueos por transacciones largas de sync** | `README.md:343` | Timeouts en UI (30–35 s) |
| P9 | **Planificador asume una instancia** | `despliegue.md:196` | Escalar horizontalmente duplica intentos; el segundo falla |
| P10 | **`App_Data` local** para configuración de vacaciones | `despliegue.md:193-195` | Con >1 instancia, configuraciones divergentes |
| P11 | **Cron en BD no versionado** (`employees`, `companies`) | `motor-conexiones-diagnostico...:69-80` | Imposible garantizar frecuencia desde el repo |

**Escalabilidad de cómputo:** el diseño actual escala **vertical** (subir plan) o **todo junto**
(`despliegue.md:17`). Escalar horizontalmente exige sacar scheduler y configuración local a un servicio
externo o a BD (`despliegue.md:196`).

---

## 4. Riesgos de almacenamiento y crecimiento

| # | Riesgo | Evidencia | Impacto |
|---|---|---|---|
| A1 | **Sin retención** en `IntegrationRuns`, `SyncBukLog`, `ZohoSyncLog`, `Planificacion_Envios`, `Vacaciones_Notificaciones`, `PortalExternoConsultaLog`, `Log_Impersonation` | `docs/database/09-indices-y-mantenimiento.md:187-190` | Crecimiento monótono; backups más grandes |
| A2 | **Evidencia de consolidación append por run** | `VacationConsolidationStateService.cs:53-349` | Puede dominar el crecimiento (ver `02`, §5) |
| A3 | **Historial temporal** de fraccionamiento por cada guardado | `89_*.sql:74,160`; `VacationFractionationAttributionService.cs:130-146` | Write amplification + espacio |
| A4 | **Ledger sin archivar filas obsoletas** | `VacationOfficialLedgerProjection.cs:196-223` | Crecimiento por período×empleado |
| A5 | **Reimportación completa del Excel** (sin dedup) | `ReporteExcelImportService.cs:96-135` | Hasta 4.271 filas por importación |
| A6 | **Staging/remapeo y respaldos protegidos** | `05-ciclo-vida.md:67-114` | Espacio que no se libera por diseño |
| A7 | **JSON duplicado en envíos** | `PlanificacionEnvioService.cs:351,367` | ×2 del payload de correo |
| A8 | **Soft delete de planes** | `VacationTeamService.cs:1998-2009` | Las filas "borradas" permanecen |

---

## 5. Matriz de riesgos priorizada

| ID | Riesgo | Prob. | Impacto | Prioridad | Mitigación (sin ejecutar en esta auditoría) |
|---|---|---|---|---|---|
| **S1** | Pausa de Azure SQL impedida por `MinPoolSize=5` | Alta | Alto (costo) | **P1** | `MinPoolSize=0`; medir vCore-s y auto-pausas |
| **S2** | Health check con `SELECT 1` despierta la base | Media | Alto | **P1** | Ruta de liveness sin SQL / desactivar sondeo |
| **S3** | Pico diario 03:00/05:00 degrada UI en B1 | Alta | Medio | **P1** | Escalar vertical; mover jobs a Worker/Function; ventanas |
| **S4** | Crecimiento no acotado de evidencias/bitácoras | Media | Medio/Alto | **P2** | Política de retención por antigüedad |
| **S5** | Saturación de conexiones (pool 200/16 workers) | Media | Alto | **P2** | Bajar concurrencia; medir sesiones |
| **S6** | Escalado horizontal rompe scheduler/config local | Media | Alto | **P2** | Externalizar scheduler y configuración |
| **S7** | Reimportación Excel duplica datos | Baja | Medio | **P3** | Dedup/replace por lote (API ya retirada) |
| **S8** | Entidades EF sobre tablas inexistentes | Baja | Medio | **P3** | Retirar mapeos (Fase 2 de `10-plan-limpieza`) |
| **S9** | Scripts destructivos versionados | Baja | Crítico | **P1** | No ejecutar; salvaguardas (R2/R9 de `06-riesgos`) |
| **S10** | Sin baseline de esquema | Alta | Medio | **P2** | Generar baseline (Fase 0) |

---

## 6. Disparadores de escalabilidad hasta 2030 (criterios, no predicciones)

| Señal medida | Umbral sugerido | Acción |
|---|---|---|
| `avg_cpu_percent` sostenido > 70 % en horario | 2 semanas | Subir App Service o mover jobs |
| `avg_data_io_percent` > 70 % | 2 semanas | Revisar índices/consultas; escalar SQL |
| vCore-segundos/mes crecientes sin usuarios | mes a mes | Revisar jobs/pausa |
| `Vacaciones_Movimientos` > 5–10 M filas | — | Revisar índices/compresión/particionado |
| Cualquier tabla > 50 GB | — | Revisar retención/archivo |
| Sesiones concurrentes cerca del límite | pico | Reducir pool/workers |
| Necesidad de 2+ instancias | — | Externalizar scheduler + config |

---

## 7. Qué falta medir para confirmar o descartar estos riesgos

1. `avg_cpu_percent`, `avg_data_io_percent`, `avg_log_write_percent`, `avg_memory_usage_percent`,
   `max_worker_percent`, `max_session_percent` por hora/día (ver `05`).
2. Nº de auto-pausas y duración de reanudación (Azure Monitor / Activity Log).
3. `MinPoolSize` efectivo y `healthCheckPath` del App Service desplegado.
4. Conteo y tamaño por tabla (`03` §2) y crecimiento mensual (`03` §5).
5. Frecuencia real de `employees`/`companies` (`SELECT Code, CronExpression, AutoRunEnabled FROM IntegrationEndpoints`).
6. Tamaño real de `CuerpoHtml`/`SnapshotJson`/`EvidenciaJson` (`03` §9).
7. Filas de `Vacaciones_Consolidacion_Evidencia`, `Planificacion_Envios` y `Vacaciones_Movimientos`.
