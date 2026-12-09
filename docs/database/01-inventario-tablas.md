# 01 · Inventario completo de tablas

Inventario de **76 tablas + 1 vista** de `ibr_management`. La columna «Estructura» indica de dónde
sale la definición: `DDL` = creada por un script del repositorio; `Externa` = preexistente, sin
`CREATE TABLE` en el repositorio (la app la mapea o la usa por SQL crudo); `EF` = mapeada por
`IbrDbContext`.

> **Filas y tamaño no se pudieron medir** (sin acceso a la instancia). Donde el repositorio declara un
> conteo, se cita como evidencia textual. Para el conteo real ejecutar
> [`verificacion/01_conteo_y_tamano.sql`](verificacion/01_conteo_y_tamano.sql).

## Resumen por clasificación

| Clasificación | Tablas | IDs |
|---|---:|---|
| **Activa** | 41 | T01–T13, T17–T30, T33–T38, T43–T50 |
| **Preparada para implementación** | 14 | T61–T72 + T75, T76 (Centro de Notificaciones Empresariales) |
| **Staging o remapeo** | 9 | T51–T59 |
| **Histórica** | 5 | T14, T15, T31, T32, T60 |
| **Respaldo** | 2 | T73, T74 |
| **Obsoleta** | 4 | T39–T42 |
| **Sin verificar** | 1 | T16 |
| **Total** | **76** | |

V01 (`vw_Solicitudes_Vacaciones_Limpio`) se lista aparte en §14: no es tabla y queda **Sin verificar**
hasta extraer su definición.

## 1. Identidad, seguridad y organización

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T01 | `Areas` | Áreas y jerarquía importadas de Buk | Externa + EF | — (preexistente) | **Activa** | `AreaConfiguration.cs:11`; sync `BukSyncService`; catálogo `areas` (`MaestrosCatalogRegistry.cs:114`) |
| T02 | `Cargos` | Cargos y familia de rol | Externa + EF | — | **Activa** | `CargoConfiguration.cs:11`; catálogo `cargos` (`:129`) |
| T03 | `Cargos_Areas` | Puente N:N Cargo↔Área | Externa + EF (join) | — | **Activa** | `CargoConfiguration.cs:33` (`join.ToTable`) |
| T04 | `Companies` | Empresas; `CompanyID = 2` = IBR Perú | Externa + EF | — | **Activa** | `CompanyConfiguration.cs:11`; FK desde `Empleados`; sync `CompanySyncService` |
| T05 | `Empleados` | Núcleo de personas; 35+ columnas | Externa + EF | alterada por 13, 24, 53–61 | **Activa** | `EmployeeConfiguration.cs:11`; `db/LEEME.md:109` dice que la llena el sync de Buk |
| T06 | `Usuarios` | Cuenta real de la app (Entra ID) | Externa + EF | 24 | **Activa** | `AppUserConfiguration.cs:11`; `AuthService`; catálogo `usuarios-app` (`:98`) |
| T07 | `Usuarios_Roles` | Puente AppUser↔Role | Externa + EF (join) | — | **Activa** | `AppUserConfiguration`; `db/LEEME.md:110` |
| T08 | `Roles` | Roles de autorización | Externa + EF | — | **Activa** | `RoleConfiguration.cs:11`; políticas `PortalPolicies`; catálogo `roles` (`:34`) |
| T09 | `Permissions` | Catálogo de permisos | Externa + EF | — | **Activa (catálogo)** | Solo catálogo `permisos` (`MaestrosCatalogRegistry.cs:43`); **ninguna** lógica de autorización lo consulta → ver [07](07-consolidacion.md#c3) |
| T10 | `Portals` | Portales del dashboard | Externa + EF | 27 (`Code`) | **Activa** | `PortalConfiguration.cs:11`; catálogo `portales` (`:159`) |
| T11 | `PortalSections` | Secciones/rutas de cada portal | Externa + EF | — | **Activa** | `PortalSectionConfiguration.cs:12`; catálogo `secciones` (`:181`) |
| T12 | `UserPortals` | Puente Portal↔AppUser (acceso) | Externa + EF (join) | — | **Activa** | `PortalConfiguration.cs:29-48`; `PortalAccessService` |
| T13 | `Log_Impersonation` | Auditoría del modo Camaleón | DDL | 10 (+28, 29) | **Activa (auditoría)** | `ImpersonationLogConfiguration.cs:11`; **sin FK a propósito** (`docs/historico/diccionario-datos.md:88`); `AGENTS.md` §4 prohíbe tocarla |
| T14 | `Users` | Identidad legacy (nombre/apellido/cargo) | Externa + EF | — | **Histórica (uso residual)** | `UserService.cs:13` la lee para `GET /api/users`; `IUserSessionValidator.cs:9`: «datos legacy. Ya no autentica» |
| T15 | `UserRoles` | Puente legacy User↔Role | Externa + EF (join) | — | **Histórica (escritura por catálogo)** | `UserConfiguration.cs:35`; `.Many(nameof(User.Roles))` en catálogo `usuarios` (`:29`) sigue escribiendo |
| T16 | `Positions` | Cargos legacy | Externa + EF | — | **Sin verificar** | `MaestrosCatalogRegistry.cs:145`: «la instalación actual **no tiene** la tabla Positions», pero `Users.PositionID` tiene FK hacia ella y `/api/users` la usa en un `JOIN` ([R6](06-riesgos.md#r6--positions-existencia-contradictoria)) |

## 2. Integraciones y bitácoras técnicas

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T17 | `IntegrationConnections` | Conexiones externas + **nombre** del secreto | DDL | 03 (+04) | **Activa** | `IntegrationConnectionConfiguration.cs:11`; catálogo `conexiones` (`:198`) |
| T18 | `IntegrationEndpoints` | Endpoints, cron y `SettingsJson` | DDL | 03 (+12, 65, 68) | **Activa** | `IntegrationEndpointConfiguration.cs:11`; `IntegrationSchedulerService` lee `CronExpression` |
| T19 | `IntegrationRuns` | Bitácora de corridas | DDL | 03 | **Activa (bitácora)** | `IntegrationRunner`; `StaleIntegrationRunsCleanup.cs:19` |
| T20 | `SyncBukLog` | Bitácora del sync de empleados | DDL | 25 (+26) | **Activa (bitácora)** | `BukSyncService.cs:182` escribe; `:202` lee |

## 3. Organización laboral y catálogo de definiciones

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T21 | `EmpleadoPeriodos` | Vínculos laborales por empleado (alta/cese) | DDL | 30 (+70) | **Activa** | `EmployeePeriodConfiguration.cs:11`; `VacationPeriodRollover.cs:34`, `VacationFifoProposalService.cs:40`, `VacationMatrixService.cs:31` |
| T22 | `Vacaciones_Definitions` | Tipos de vacaciones de Buk | DDL | 05 | **Activa** | `VacationDefinitionConfiguration.cs:11`; `VacationAdminService.cs:154` |

## 4. Solicitudes, planificación y comunicación

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T23 | `Solicitudes_Vacaciones` | Solicitudes (evidencia de Buk) | Externa + EF | alterada por 32, 35, 43, 44 | **Activa** | `VacationRequestConfiguration.cs:11`; `VacationSyncService.cs:579` |
| T24 | `Planificacion_Vacaciones` | Planes propuestos por el colaborador | DDL | 01 (+63, 65, 66, 69) | **Activa** | `VacationPlanConfiguration.cs:11`; borrado lógico (63) |
| T25 | `Planificacion_Envios` | Envíos de planificación por correo | DDL | 67 | **Activa** | `PlanificacionEnvioConfiguration.cs:11`; `PlanificacionEnvioService` |
| T26 | `Planificacion_Envios_Detalle` | Snapshot por plan comunicado | DDL | 67 | **Activa** | `PlanificacionEnvioConfiguration.cs:54`; `PlanificacionEnvioService.cs:495` |
| T27 | `Planificacion_Conciliacion_Log` | Decisiones de conciliación plan↔solicitud | DDL | 66 (+67) | **Activa** | `VacationConciliationService.cs:195` escribe; **⚠ script 66 dice «NO ejecutar hasta confirmación»** → ver [R3](06-riesgos.md#r3) |

## 5. Libro de vacaciones (modelo v2, migración 36)

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T28 | `Vacaciones_Movimientos` | Libro de asientos (devengo, goce, traspaso, compensación, cierre) | DDL | 36 (+37, 41, 42) | **Activa** | `VacationMovementConfiguration.cs:11`; 40+ lecturas/escrituras en 12 servicios |
| T29 | `Solicitud_Asignaciones` | Detalle bolsa/periodo de cada solicitud | DDL | 36 (+38, 43) | **Activa** | `VacationRequestAssignmentConfiguration.cs:11`; `VacationMovementService.cs:415` |
| T30 | `Vacaciones_AsignacionBorrador` | Borrador de asignaciones (sin efecto en saldos) | DDL | 38 | **Activa** | `VacationDraftService.cs:37,146,152`; `VacationPreviewService.cs:48` |
| T31 | `Vacaciones_Movimientos_Auditoria` | Auditoría de la etiqueta «Acumulada» | DDL | 37 | **Histórica (sin escritura)** | `VacationMovementAudit` solo aparece en **tests** (`VacationActionServiceTests.cs:100`); la acción `MarcarAcumulada` salió del flujo (script 40 la declaraba eliminable) |
| T32 | `Vacaciones_Cierres` | Cierre de saldo por corte | DDL | 36 | **Histórica (sustituida)** | `VacationClosure` sin una sola consulta en `src/`; el rollover escribe movimientos `ReferenceType='Cierre'` (`VacationPeriodRollover.cs:104`) |

## 6. Cadena Excel C1–C4 y remuneraciones (modelo anterior, **en uso**)

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T33 | `Vacaciones_ReporteExcel` | **C1** — Excel maestro crudo (una fila por DNI×Periodo×Tipo) | DDL | 19 | **Activa** | `ReporteExcelImportService.cs:103` escribe; `VacationLedgerConsolidatorService.cs:32,143` lee; UI `BaseMaestra.razor`. **Script 40 la declara eliminable → obsoleto** ([R2](06-riesgos.md#r2)) |
| T34 | `Vacaciones_ApiBuk` | **C3** — espejo de `earned_vacations` de Buk | DDL | 19 | **Activa** | `VacationSyncService.cs:262-279` (borra y reinserta); `VacationLedgerConsolidatorService.cs:185` |
| T35 | `Vacaciones_LedgerFinal` | **C4** — saldo consolidado por empleado×periodo×tipo | DDL | 18 (**variante A**, no la de 19) +34 | **Activa** | `VacationLedgerFinalConfiguration.cs:13-34`; tabla **más leída del portal** (14 archivos) |
| T36 | `Vacaciones_Conciliacion` | **Auditoría** — cruce C1/C2/C3 por concepto | DDL | 19 (+33) | **Activa** | `VacationConciliationService`; panel `RemuneracionesConciliaciones.razor`; reemplaza a `Auditoria_Discrepancias` (`VacationAdminService.cs:311`) |
| T37 | `Convenios_Acumulacion` | **C2** — días acumulados por convenio | DDL | 13 (+11, 38) | **Activa** | `RemuneracionesService.cs:35,163`; `VacationLedgerConsolidatorService.cs:231` |
| T38 | `Acuerdos_Compra` | **C2** — días comprados | DDL | 13 (+11, 38) | **Activa** | `RemuneracionesService.cs:66,254`; `VacationLedgerConsolidatorService.cs:224` |

## 7. Legacy del esquema de 4 capas anterior (retirado por script 19)

| ID | Tabla | Estado real | Estructura | Script | Clasificación | Evidencia decisiva |
|---|---|---|---|---|---|---|
| T39 | `Vacaciones_Periodos` | **No existe** | DDL (borrada) | creada fuera + 19 DROP | **Obsoleta** | `VacationAdminService.cs:128`: «RESET 4 CAPAS: Vacaciones_Periodos y Vacaciones_MasterState **ya no existen**»; test `PlanificacionCommunicationTests.cs:699`: «Envio_funciona_sin_la_tabla_obsoleta_Vacaciones_Periodos» |
| T40 | `Vacaciones_MasterSnapshot` | **No existe** | DDL (borrada) | 16 → 19 DROP | **Obsoleta** | `VacationMasterCutoff.cs:6`: «fueron eliminadas» |
| T41 | `Vacaciones_MasterState` | **No existe** | DDL (borrada) | 16 → 19 DROP | **Obsoleta** | `VacationAdminService.cs:128`; `VacationMasterCutoff.cs:6` |
| T42 | `Auditoria_Discrepancias` | **No existe** | DDL (borrada) | 17 → 19 DROP | **Obsoleta** | `VacationAdminService.cs:311`: «fue eliminada (la reemplaza Vacaciones_Conciliacion)» |

> Las cuatro siguen mapeadas en `IbrDbContext.cs:11,23,24,25` y tienen configuración EF. Son
> **entidades zombi**: no rompen porque ningún servicio las consulta, pero cualquier consulta futura
> fallará con *Invalid object name*. Ver [R1](06-riesgos.md#r1).

## 8. Alertas e indicadores

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T43 | `Vacaciones_Alertas` | Alertas de riesgo por periodo/aprobador | DDL | 52 | **Activa** | `VacationAlertConfiguration.cs:11`; `VacationAlertGenerationService.cs:300` |
| T44 | `Vacaciones_Alertas_Detalle` | Colaboradores de cada alerta | DDL | 52 | **Activa** | `VacationAlertGenerationService.cs:272` (`alert.Detalles.Add`) |
| T45 | `Vacaciones_Notificaciones` | Correos de alerta (idempotentes) | DDL | 52 | **Activa** | `BukSyncService.cs:998`; panel `VacationAlerts.razor` |
| T46 | `Indicadores_Snapshot_Mensual` | Foto mensual de indicadores | DDL | 07 (+51) | **Activa** | `IndicatorSnapshotConfiguration.cs:11`; `IndicatorsSnapshotJob` (cron 05:00) |

## 9. MPAV (motor de planificación adaptativa)

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T47 | `MPAV_Periodos` | Periodo adaptativo por empleado (centavos) | DDL | 62 (+64) | **Activa** | `MpavConfigurations.cs:11`; `MpavService.cs:28` |
| T48 | `MPAV_Bloques` | Bloques del plan (fraccionamiento) | DDL | 62 | **Activa** | `MpavConfigurations.cs:40`; `MpavService.cs:187` |
| T49 | `MPAV_Config` | Configuración única (`Id = 1`) | DDL | 62 (seed) | **Activa** | `MpavConfigurations.cs:67`; `MpavService.cs:554` |
| T50 | `MPAV_Auditoria` | Auditoría de acciones MPAV | DDL | 62 | **Activa** | `MpavConfigurations.cs:88`; `MpavService.cs:483` |

## 10. Staging y remapeo histórico — **PROTEGIDAS, no eliminar**

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T51 | `Remapeo_Lotes` | Lote de remapeo por empleado (máquina de estados) | DDL | 47 | **Staging (en espera)** | Sin referencias en `src/`; `db/ANALISIS-ESQUEMA.md:18` lo marca «**NO ELIMINAR**» |
| T52 | `Vacaciones_Movimientos_Temp` | Movimientos propuestos del remapeo | DDL | 47 | **Staging** | FK a `Remapeo_Lotes`; `db/ANALISIS-ESQUEMA.md:19` |
| T53 | `Solicitud_Asignaciones_Temp` | Asignaciones propuestas del remapeo | DDL | 47 | **Staging** | FK a `Remapeo_Lotes` y a `Solicitudes_Vacaciones` |
| T54 | `Convenios_Acumulacion_Temp` | Convenios en staging | DDL | 49 | **Staging** | `db/ANALISIS-ESQUEMA.md:21` |
| T55 | `Acuerdos_Compra_Temp` | Compras en staging | DDL | 49 | **Staging** | `db/ANALISIS-ESQUEMA.md:22` |
| T56 | `Vacaciones_LedgerFinal_Temp` | Ledger C4 en staging | DDL | 49 | **Staging** | `db/ANALISIS-ESQUEMA.md:23` |
| T57 | `Vacaciones_StgLote` | Cabecera del asistente de importación | DDL | 31 | **Staging (sin uso)** | 0 referencias en `src/`; script 40 la declaraba eliminable, **no aplicado** |
| T58 | `Vacaciones_StgReporteExcel` | Filas crudas del Excel en staging | DDL | 31 (+33) | **Staging (sin uso)** | ídem |
| T59 | `Vacaciones_StgMapeoSolicitudes` | Mapa SolicitudID↔empleado/periodo | DDL | 31 | **Staging (sin uso)** | ídem |
| T60 | `Vacaciones_EstadoEmpleado` | Modo Normal/Reconstrucción por empleado | DDL | 38 | **Histórica / nunca usada** | 0 referencias en `src/` ni en tests; script 40 la declaraba eliminable |

> **Consideración especial del encargo:** T51–T56 son el soporte del **proceso activo de reconstrucción
> y remapeo histórico**. Su baja no se propone en ninguna fase de este plan
> (§ [08](08-candidatos-eliminacion.md#4-staging-y-remapeo--excluidas-por-diseño)).

## 11. Portal externo, ceses y Zoho (otro consumidor de la misma base)

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia clave |
|---|---|---|---|---|---|---|
| T61 | `CesadoProceso` | Expediente de cese | DDL | 56 (+57, 70) | **Preparada** | 0 referencias en `src/**/*.cs`; `db/operaciones/ceses_backfill_expediente_clave.sql:26` la consulta |
| T62 | `TrasladoActivos` | Solicitudes de traslado (espejo Zoho) | DDL | 56 (+58, 72) | **Preparada** | ídem; `Zoho:Modules:TrasladoActivos` en `appsettings.json:34` |
| T63 | `TrasladoActivosHistorial` | Historial de estados del traslado | DDL | 56 | **Preparada** | ídem |
| T64 | `ZohoSyncEstado` | Cursor de sincronización por módulo | DDL | 56 (+71) | **Preparada** | ídem |
| T65 | `ZohoSyncLog` | Bitácora de sync de Zoho | DDL | 56 (+71) | **Preparada** | ídem |
| T66 | `PortalExternoAcceso` | Accesos de un solo uso al portal externo | DDL | 56 (+74) | **Preparada** | ídem; script 74 «**NO ejecutar todavía**» |
| T67 | `PortalExternoConsultaLog` | Auditoría de consultas del portal externo | DDL | 56 (+74) | **Preparada** | ídem |
| T68 | `ZohoKardex` | Kardex de activos TECN (Zoho) | DDL | 71 | **Preparada (no aplicada)** | script 71:14 «NO ejecutar todavía» |
| T69 | `ZohoKardexDetalle` | Equipos por kardex | DDL | 71 | **Preparada (no aplicada)** | ídem |
| T70 | `ZohoKardexHistorial` | Eventos del kardex | DDL | 71 | **Preparada (no aplicada)** | ídem |
| T71 | `CesadoProcesoActivos` | Activos verificados del cese | DDL | 73 | **Preparada (no aplicada)** | script 73:13 «NO ejecutar todavía» |
| T72 | `CesadoProcesoHistorial` | Historial del expediente de cese | DDL | 73 | **Preparada (no aplicada)** | ídem |

## 12. Respaldos

| ID | Tabla | Origen | Clasificación | Evidencia |
|---|---|---|---|---|
| T73 | `Vacaciones_Periodos_Bak_20261114` | `SELECT * INTO` de `Vacaciones_Periodos` | **Respaldo** | script 15:52; el script 19 **aborta** si no existe (`19:25-28`) |
| T74 | `Empleados_Historico_Backup_20261127` | `SELECT e.* INTO` de `Empleados` | **Respaldo** | script 55:357-367 (antes de borrar candidatos) |

## 13. Centro de Notificaciones Empresariales (verificado en SQL Server)

Ambas tablas se confirmaron **físicamente en la instancia** durante el cierre de la auditoría. No las crea
ningún script de `db/migrations` ni las referencia este repositorio: son preexistentes y se clasifican como
**infraestructura preparada**.

| ID | Tabla | Propósito | Estructura | Script | Clasificación | Evidencia verificada |
|---|---|---|---|---|---|---|
| T75 | `Portal_Notificaciones` | Cabecera de notificaciones por portal (futuro Centro de Notificaciones Empresariales) | **Externa** (sin `CREATE` en el repo) | — (preexistente) | **Preparada para funcionalidad futura** | Verificada en SQL Server: **0 registros**. Tiene `PortalId`, pero **no** existe FK `Portal_Notificaciones.PortalId → Portals` |
| T76 | `Notificaciones_Log` | Bitácora de entrega/intento por notificación | **Externa** (sin `CREATE` en el repo) | — (preexistente) | **Preparada para funcionalidad futura** | Verificada en SQL Server: **0 registros**. FK `Notificaciones_Log.PortalNotificacionId → Portal_Notificaciones.Id` |

**Hechos verificados (cierre 2026-11-30):**

1. `Portal_Notificaciones` existe y tiene **0 filas**.
2. `Notificaciones_Log` existe y tiene **0 filas**.
3. Existe **FK** de `Notificaciones_Log.PortalNotificacionId` → `Portal_Notificaciones.Id`.
4. **No** se identificaron dependencias SQL declaradas adicionales (SP, vistas, funciones, triggers).
5. **No** existe FK entre `Portal_Notificaciones.PortalId` y `Portals`.

**Lectura:** es un par cabecera/detalle ya normalizado (1:N) y **vacío**. La ausencia de FK hacia
`Portals` es una decisión pendiente, no un error: impide saber si `PortalId` referencia
`Portals.PortalId`, otro catálogo o un identificador lógico de portal. Debe resolverse antes de usarlas.

> **No crear otro subsistema de notificaciones sin evaluar primero estas dos tablas** junto con
> `GraphMailService`, `IntegrationSchedulerService` y el outbox existente (`Vacaciones_Notificaciones`).
> Ver [13-decisiones-arquitectonicas.md](13-decisiones-arquitectonicas.md#6-centro-de-notificaciones-empresariales-verificado).

## 14. Objetos que no son tabla

| ID | Objeto | Tipo | Clasificación | Evidencia |
|---|---|---|---|---|
| V01 | `vw_Solicitudes_Vacaciones_Limpio` | Vista | **Activa — Sin verificar su definición** | **Ningún script la crea**; el código la consulta por SQL crudo en `VacationLedgerConsolidatorService.cs:673`. Es una **dependencia externa no versionada** ([R4](06-riesgos.md#r4)) |

## 15. Lo que el inventario **no** puede afirmar

1. Que cada objeto exista hoy: depende de qué scripts se aplicaron. La evidencia de código permite
   afirmar con certeza que **19 sí se aplicó** y que **40 no se aplicó**; el resto es inferencia.
2. Conteo de filas, tamaño y fragmentación.
3. Existencia de **procedimientos, funciones o triggers** creados fuera del repositorio: en el repo
   **no hay ninguno** (0 coincidencias de `CREATE PROCEDURE|VIEW|TRIGGER|FUNCTION` en `db/`), pero el
   servidor podría tenerlos. Verificar con `verificacion/03_objetos_programables.sql`.
4. Si `Positions`, `Users`, `UserRoles` y `Permissions` participan de procesos externos a esta app.

Cada uno de estos puntos tiene su consulta en [`verificacion/`](verificacion/).

---

## 16. Ceses y liquidaciones (Fase 3)

| ID | Tabla | Propósito | Estructura | Script | Clasificación |
|---|---|---|---|---|---|
| T77 | `ZohoKardex` | Cabecera del KARDEX DE ACTIVOS TECN de Zoho | DDL + EF | 71 | **Activa (nueva)** |
| T78 | `ZohoKardexDetalle` | Equipos del subformulario `DETALLE_DE_EQUIPOS` | DDL + EF | 71 | **Activa (nueva)** |
| T79 | `ZohoKardexHistorial` | Eventos del Kardex/equipos | DDL + EF | 71 | **Activa (nueva)** |
| T80 | `CesadoProcesoActivos` | Evidencia/snapshot de activos por expediente | DDL + EF | 73 | **Activa (nueva)** |
| T81 | `CesadoProcesoHistorial` | Bitácora del expediente | DDL + EF | 73 | **Activa (nueva)** |
| T82 | `CesadoProceso` | Expediente de cese/liquidación | DDL + EF (ampliada) | 56–60, 70 | **Activa (ampliada)** |
| T83 | `EmpleadoPeriodos` | Historial de vínculos/reingresos | DDL + EF (ampliada) | 30, 70 | **Activa (ampliada)** |
| T84 | `TrasladoActivos` | Solicitudes de traslado/asignación | DDL + EF (ampliada) | 56–58, 72 | **Activa (ampliada)** |
| T85 | `TrasladoActivosHistorial` | Historial de estados de solicitudes | DDL + EF | 56 | **Activa (reutilizada)** |
| T86 | `ZohoSyncEstado` | Cursor/estado de sync Zoho | DDL + EF (ampliada) | 56, 71 | **Activa (ampliada)** |
| T87 | `ZohoSyncLog` | Bitácora de sync Zoho | DDL + EF (ampliada) | 56, 71 | **Activa (ampliada)** |
| T88 | `PortalExternoAcceso` | Tokens/OTP del portal externo | DDL + EF (ampliada) | 56, 74 | **Preparada (ampliada)** |
| T89 | `PortalExternoConsultaLog` | Auditoría de consultas externas | DDL + EF (ampliada) | 56, 74 | **Preparada (ampliada)** |

> `Empleados` no cambia. `TrasladoActivosHistorial` no cambia. El total de tablas del inventario pasa de 76 a **89**.

