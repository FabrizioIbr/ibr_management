# 04 · Matriz de dependencias entre código y tablas

Una tabla puede usarse de **cuatro formas**; ignorar cualquiera de ellas produce falsos «sin uso»:

| Modo | Significado | Cómo se detecta |
|---|---|---|
| **D** — Directo | `db.<DbSet>` (LINQ o navegación) | grep del DbSet |
| **G** — Genérico | `db.Set<TEntity>()` desde el catálogo Maestros; la tabla se resuelve por metadatos EF | `MaestrosCatalogRegistry` + `CatalogDefinition` |
| **R** — SQL crudo | Texto SQL concatenado con el nombre de la tabla o vista | grep de literales SQL |
| **N** — Ninguno | No hay consumidor en el repositorio | intersección de los anteriores |

> El acceso **G** es el que hace fallar los análisis ingenuos: `Permissions`, `Positions`, `Roles`,
> `PortalSections` y `Users` **no tienen ninguna llamada `db.X`** y aun así se leen y escriben desde la
> UI de Maestros (`db.Set<TEntity>()` + `EF.Property<>`).

## 1. Matriz principal (tablas mapeadas por EF)

`Refs` = número de referencias directas al `DbSet` en `src/` (excluye `bin/obj`).

| Tabla | Refs | Modo | ¿Escribe? | Consumidores principales | Evidencia |
|---|---:|---|---|---|---|
| `Empleados` | 58 | D, R | Sí | `BukSyncService`, `VacationTeamService`, `VacationQueueService`, `PlanificacionEnvioService`, `ImpersonationService`, `ReporteExcelImportService`, `TeamHierarchy` | `BukSyncService.cs:477`; `TeamHierarchy.cs:22-34` (CTE recursivo) |
| `Solicitudes_Vacaciones` | 43 | D, R | Sí | `VacationSyncService`, `VacationTeamService`, `VacationQueueService`, `VacationAdminService`, `VacationConciliationService` | `VacationSyncService.cs:597,711` |
| `Vacaciones_LedgerFinal` | 39 | D | Sí (intensivo) | `VacationLedgerConsolidatorService`, `VacationTeamService`, `VacationPeriodRollover`, `VacationHistoryService`, `IndicatorSnapshotService`, `RemuneracionesWorkbenchService` | `VacationTeamService.cs:270,671,2062`; `Consolidator:851,878` |
| `Planificacion_Vacaciones` | 33 | D | Sí | `VacationTeamService`, `VacationPlanReconciler`, `PlanificacionEnvioService`, `PlanningCoverageReader`, `VacationConciliationService` | `VacationTeamService.cs:808,1490` |
| `Vacaciones_Movimientos` | 29 | D | Sí | `VacationMovementService`, `VacationQueueService`, `VacationPreviewService`, `VacationPeriodRollover`, `VacationHistoryService`, `VacationActionService`, `VacationFifoProposalService`, `VacationMatrixService`, `VacationSyncService` | `VacationMovementService.cs:118,410,532,675,769` |
| `Usuarios` | 14 | D, G | Sí | `AuthService`, `AppUserDirectory`, `UserSessionValidator`, `ImpersonationService`, `PortalService`, `PortalAccessService`, `BukSyncService`, `DatabaseWarmupService` | `AuthService.cs:41`; `BukSyncService.cs:1210` |
| `Acuerdos_Compra` | 13 | D | Sí | `RemuneracionesService`, `RemuneracionesWorkbenchService`, `VacationMovementService`, `VacationLedgerConsolidatorService` | `RemuneracionesService.cs:254,307` |
| `Convenios_Acumulacion` | 12 | D | Sí | ídem | `RemuneracionesService.cs:163,290` |
| `Log_Impersonation` | 10 | D | Sí | `ImpersonationService` (start/renovar/cerrar); lectura en `BukSyncService.cs:975` | `ImpersonationService.cs:92-246` |
| `Vacaciones_Conciliacion` | 10 | D | Sí | `VacationLedgerConsolidatorService`, `RemuneracionesWorkbenchService` | `Workbench:504,526` |
| `Vacaciones_ReporteExcel` | 10 | D | Sí | `ReporteExcelImportService` (C1), `VacationLedgerConsolidatorService` | `ReporteExcelImportService.cs:103` |
| `Vacaciones_AsignacionBorrador` | 9 | D | Sí | `VacationDraftService`, `VacationPreviewService`, `VacationMovementService` | `VacationDraftService.cs:146-182` |
| `Indicadores_Snapshot_Mensual` | 8 | D | Sí | `IndicatorSnapshotService`, `VacationAlertGenerationService` | `IndicatorSnapshotService.cs:80,118` |
| `Vacaciones_Definitions` | 8 | D | Sí | `VacationSyncService`, `VacationTeamService`, `VacationAdminService`, `IndicatorSnapshotService`, `Consolidator` | `VacationSyncService.cs:540` |
| `Solicitud_Asignaciones` | 7 | D | Sí | `VacationMovementService`, `VacationQueueService`, `VacationMatrixService`, `VacationHistoryService`, `VacationPeriodRollover` | `VacationMovementService.cs:415,537,680` |
| `Vacaciones_ApiBuk` | 6 | D | Sí | `VacationSyncService` (borra+inserta), `Consolidator` | `VacationSyncService.cs:262-279` |
| `EmpleadoPeriodos` | 6 | D | Sí | `BukSyncService`, `VacationQueueService`, `VacationPreviewService`, `VacationMatrixService`, `VacationPeriodRollover`, `VacationFifoProposalService` | `BukSyncService.cs:515` |
| `IntegrationConnections` | 6 | D, G | Catálogo | `ConnectionSecretResolver`, `IntegrationClientFactory`, `IntegrationConnectionTester`, `RemuneracionesWorkbenchService` | `IntegrationClientFactory.cs:24` |
| `Areas` | 5 | D, G | Sí | `BukSyncService`, `VacationTeamService` | `BukSyncService.cs:1259,1268` |
| `IntegrationEndpoints` | 5 | D, G | Catálogo | `IntegrationSchedulerService`, `IntegrationRunner`, `PlanificacionEnvioService`, `VacationConciliationService` | `IntegrationSchedulerService.cs:74` |
| `IntegrationRuns` | 5 | D | Sí | `IntegrationRunner`, `StaleIntegrationRunsCleanup` | `IntegrationRunner.cs:64,107` |
| `Vacaciones_Alertas` | 4 | D | Sí | `VacationAlertGenerationService`, `VacationAlertQueryService` | `VacationAlertGenerationService.cs:300` |
| `Planificacion_Envios` | 4 | D | Sí | `PlanificacionEnvioService` | `:334` |
| `Cargos` | 3 | D, G | Sí | `BukSyncService`, `VacationTeamService` | `BukSyncService.cs:1323` |
| `SyncBukLog` | 3 | D | Sí | `BukSyncService` | `:182,202,227` |
| `MPAV_Periodos` | 3 | D | Sí | `MpavService` | `:28,474,598` |
| `MPAV_Config` | 3 | D | Sí | `MpavService` | `:554,558` |
| `Companies` | 2 | D, G | Sí | `CompanySyncService` | `:28,41` |
| `Planificacion_Conciliacion_Log` | 2 | D | Sí | `VacationConciliationService` | `:58,195` |
| `Portals` | 2 | D, G | Catálogo | `PortalService`, `PortalConfiguration` (join) | `PortalService.cs:67,76` |
| `MPAV_Bloques` | 2 | D (navegación) | Sí | `MpavService` | `:187,399` |
| `MPAV_Auditoria` | 2 | D | Sí | `MpavService` | `:483,615` |
| `Vacaciones_Notificaciones` | 1 | D, G | Sí (por navegación) | `VacationAlertGenerationService.cs:287` (escribe), `VacationAlertQueryService`, `BukSyncService.cs:998` (lee) | ver nota ¹ |
| `Planificacion_Envios_Detalle` | 1 | D (navegación) | Sí | `PlanificacionEnvioService` | `:495` |
| `Users` | 1 | D, G | Catálogo | `UserService.GetActiveAsync` → `GET /api/users` | `UserService.cs:13` |
| `Vacaciones_Alertas_Detalle` | 0 | D (navegación) | Sí | `VacationAlertGenerationService.cs:272` (`alert.Detalles.Add`) | — |
| `Permissions` | 0 | **G** | Catálogo | Maestros → catálogo `permisos` | `MaestrosCatalogRegistry.cs:43` |
| `PortalSections` | 0 | **G** | Catálogo | Maestros → catálogo `secciones` | `:181` |
| `Roles` | 0 | **G** | Catálogo | Maestros → catálogo `roles`; navegaciones de `Users`/`AppUser` | `:34` |
| `Positions` | 0 | **G** | Catálogo (no publicado) | Maestros → catálogo `posiciones`; `UserService` lo navega | `:148` |
| `Vacaciones_Movimientos_Auditoria` | 0 | **N** | No | ninguno (solo tests) | `VacationActionServiceTests.cs:100` |
| `Vacaciones_Cierres` | 0 | **N** | No | ninguno | — |
| `Vacaciones_Periodos` | 0 | **N** | No | ninguno (tipo en memoria, no tabla) | `VacationTeamService.cs:254` |
| `Vacaciones_MasterSnapshot` | 0 | **N** | No | ninguno | — |
| `Vacaciones_MasterState` | 0 | **N** | No | ninguno | — |
| `Auditoria_Discrepancias` | 0 | **N** | No | ninguno | — |

¹ El análisis inicial de solo-grep concluyó que `Vacaciones_Notificaciones` no tenía productor. Es
**falso**: se escribe por navegación (`alert.Notificaciones.Add`), patrón que un grep de `db.X` no ve.
Queda registrado como ejemplo de por qué esta matriz no se apoya solo en conteos.

## 2. Tablas sin entidad EF

| Tabla | Modo de uso | Evidencia |
|---|---|---|
| `Remapeo_Lotes` y 5 `*_Temp` | **N** hoy, uso planificado | `db/ANALISIS-ESQUEMA.md:11-26`; scripts 47 y 49 |
| `Vacaciones_StgLote`, `_StgReporteExcel`, `_StgMapeoSolicitudes` | **N** | scripts 31/33; 0 referencias |
| `Vacaciones_EstadoEmpleado` | **N** desde su creación | script 38; 0 referencias |
| `CesadoProceso`, `TrasladoActivos*`, `ZohoKardex*`, `ZohoSync*`, `PortalExterno*` | **N** en este repositorio | scripts 56, 70–73; único uso detectado en `db/operaciones/ceses_backfill_expediente_clave.sql` |
| `Vacaciones_Periodos_Bak_20261114` | **R** (dependencia de script) | `19:25-28` |
| `Empleados_Historico_Backup_20261127` | **N** | `55:357-367` |

## 3. SQL crudo (inventario completo)

Solo hay **tres** consultas crudas en producción, todas por ADO.NET o `ExecuteSqlRaw`:

| # | Ubicación | Objeto | Texto |
|---|---|---|---|
| 1 | `HealthController.cs:29` | ninguno | `SELECT 1` |
| 2 | `TeamHierarchy.cs:22-34` | `Empleados` | CTE recursivo `Jerarquia` con `COALESCE(BossIDMap, BossID)`; límite de profundidad 50 |
| 3 | `VacationLedgerConsolidatorService.cs:671-676` | **`vw_Solicitudes_Vacaciones_Limpio`** | `SELECT EmployeeID, SUM(CAST(WorkingDays AS decimal(10,2))) … WHERE TipoSolicitud='Actual' AND Status='approved' AND ISNULL(RequiereAuditoria,0)=0` |

No hay `FromSqlRaw`, `ExecuteSqlInterpolated`, `Dapper`, `sp_`, `EXEC`, ni `SqlCommand` en `src/`.

> **Riesgo R4:** la única vista del sistema **no está versionada** y de ella depende el cálculo del
> consumo API en C4. Si cambia de nombre o de columnas, la consolidación devuelve ceros **sin error**.

## 4. Referencias dinámicas e indirectas

Estas son las vías por las que una tabla se usa **sin que aparezca el nombre en una consulta**:

| Mecanismo | Archivo | Qué resuelve |
|---|---|---|
| Catálogo de maestros | `MaestrosCatalogRegistry.cs:15-239` | 13 catálogos `slug → CatalogDefinition<TEntity>` → tabla vía EF |
| Acceso genérico | `CatalogDefinition.cs:347-349` | `db.Set<TEntity>()`, `EF.Property<DateTime?>(entity, SoftDeleteField)` |
| Navegación por string | `CatalogDefinition.cs:129-133,164,266,280` | `Include(many.Name)`, `FindSkipNavigation(field.Name)` |
| Metadatos EF | `MaestrosService.cs:44-56` | `db.Model.FindEntityType(...)` + `GetContainingForeignKeys()` |
| Despacho por string | `IntegrationRunner.cs:69-73` + `BukJobs.cs` | `Provider` + `Endpoint.Code` deciden **qué tablas** escribe el job |
| Configuración JSON | `IntegrationEndpoint.SettingsJson` | parámetros del job (`{"employeeId": 1234}`) |
| Mapa Excel→columnas | `ReporteExcelImportService.cs:216,239-259` | 21 encabezados → columnas de C1 |
| Clasificación sin whitelist | `BukDefinitionBag.cs:25-38` | bolsa por nombre de definición de Buk (fallback id 16) |
| Propiedades por nombre | `SchemaForm.cs:39-43`, `SchemaFormDialog.razor:194` | binding dinámico de formularios |
| Entidades sombra en tests | `BukSyncServiceTests.cs:72,98` | `Set<Dictionary<string,object>>("CargoArea")` / `("UserPortal")` |

**Cobertura del catálogo Maestros** (13 catálogos): `usuarios`(User), `roles`, `permisos`, `empresas`,
`empleados`, `usuarios-app`(AppUser), `areas`, `cargos`, `posiciones`, `portales`, `secciones`,
`conexiones`, `endpoints`. Todos son **lectura y escritura** salvo `posiciones`, marcado como no publicado.

> Hallazgo colateral (fuera del alcance de BD): `CatalogGrid.razor:30,54` invoca
> `PropertyAccess.GetDynamicPropertyExpression(...)`, símbolo **no definido en el repositorio**. Si esa
> vista se compila, el proyecto no compila. Se registra en [06-riesgos.md](06-riesgos.md#r12) para que
> no se pierda, sin inferir consecuencias sobre el esquema.

## 5. Tareas programadas y su huella en tablas

| Job | Disparo | Tablas que toca |
|---|---|---|
| `StaleIntegrationRunsCleanup` | arranque | `IntegrationRuns` (UPDATE) |
| `DatabaseWarmupService` | arranque (timeout 60 s) | `Usuarios`, `Portals`, `PortalSections`, `UserPortals` (SELECT) |
| `IntegrationSchedulerService` | cada 60 s (`PeriodicTimer`) | `IntegrationEndpoints` (SELECT), `IntegrationRuns` (INSERT/UPDATE) |
| `BukEmployeesJob` (`employees`) | cron de BD | `Areas`, `Cargos`, `Empleados`, `EmpleadoPeriodos`, `Usuarios`, `UserPortals`, `SyncBukLog` |
| `BukEmployeesHistoryJob` (`employees-history`) | manual | `Empleados` (+ ceses) |
| `BukVacationsJob` (`vacations`) | **`0 3,12,17 * * *`** America/Lima | `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, `Vacaciones_Definitions`, `Vacaciones_LedgerFinal` |
| `BukCompaniesJob` (`companies`) | cron de BD | `Companies` |
| `BukVacationDefinitionsJob` (`vacation-definitions`) | manual | `Vacaciones_Definitions` |
| `BukVacationEmployeeJob` (`vacation-employee`) | manual | `Empleados`, `Vacaciones_*` del empleado |
| `IndicatorsSnapshotJob` (`indicators-snapshot`) | **`0 5 * * *`** America/Lima | `Indicadores_Snapshot_Mensual` |

**El cron vive en la BD, no en el código** (`IntegrationEndpoints.CronExpression` + `TimeZoneId`). Los
valores anteriores solo son válidos si los scripts 12 y 68 se aplicaron. Sin SQL Agent, sin Hangfire,
sin Quartz: **una sola instancia** puede ejecutar el scheduler (el `_lastFired` es en memoria).

## 6. Integraciones externas y su huella

| Integración | Servicio | Lee | Escribe |
|---|---|---|---|
| **Buk API** | `BukApiClient`, `BukSyncService`, `VacationSyncService`, `CompanySyncService` | — | `Empleados`, `EmpleadoPeriodos`, `Areas`, `Cargos`, `Companies`, `Usuarios`, `UserPortals`, `SyncBukLog`, `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, `Vacaciones_Definitions`, `Vacaciones_LedgerFinal` |
| **Buk** (lectura desde la app) | `BukSyncService` | `Log_Impersonation`, `Vacaciones_Notificaciones` | — |
| **Zoho** | `ZohoAuthService` (solo token OAuth) | — | **ninguna tabla** (no hay cliente de datos) |
| **Microsoft Graph** | `GraphMailService` | — | `Planificacion_Envios` (registro del envío) |
| **Entra ID** | OIDC + `AuthService`/`UserSessionValidator` | `Usuarios` | `Log_Impersonation` |
| **Excel** | `ReporteExcelImportService` | `Empleados` | `Vacaciones_ReporteExcel` |
| **Excel (export)** | `PlanificacionEnvioDocumentBuilder` | `Planificacion_Vacaciones`, `Solicitudes_Vacaciones` | — |
| **SMTP** | — | — | **no existe** |

## 7. Conclusión de la matriz

1. **Ninguna tabla «sin referencias» puede declararse obsoleta por ese solo hecho**: 5 de ellas se usan
   por el catálogo genérico y 2 por navegación.
2. Las **7 tablas realmente sin consumidor** son: `Vacaciones_Movimientos_Auditoria`, `Vacaciones_Cierres`,
   `Vacaciones_Periodos`, `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState`, `Auditoria_Discrepancias`
   y `Vacaciones_EstadoEmpleado`. De las siete, **cuatro ya no existen** (script 19) y una es de otro
   consumidor potencial. Ver [08](08-candidatos-eliminacion.md).
3. El **acoplamiento real** está en `Empleados` + `Solicitudes_Vacaciones` + `Vacaciones_LedgerFinal`:
   140 referencias directas concentradas en 3 tablas. Cualquier cambio de esquema ahí es de alto riesgo.
