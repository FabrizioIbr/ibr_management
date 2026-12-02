# 12 · Auditoría de utilización efectiva

> **Fase 2** de la auditoría de `docs/database/`. Pregunta que responde: *¿qué estructuras estamos
> usando realmente antes de seguir ampliando la plataforma?*
>
> **Solo diagnóstico.** No se eliminó ninguna tabla, no se ejecutaron migraciones, no se modificó código
> productivo, no hubo commit ni despliegue.

> **Corrección aplicada en la Fase 3.** La versión original de este informe afirmaba que
> `PlanningCenterPresenter` «nunca se inyecta». Era **falso**: `PlanificacionColaborador.razor:13` lo
> inyecta y lo usa (`LoadAsync:1250`, `SimularImpactoAsync:1304`, `SimularContextoAsync:1353`). El error
> vino de un grep restringido a `*.cs` que omitió los `.razor`. La consecuencia se corrige en **N1**,
> §3.9, §4.3 y §7.2: lo desconectado **no** es MPAV entero, sino su **mitad persistida**
> (`MpavService` + las 4 tablas). La fachada `MpavVacationPlanningFacade` **sí** está en producción.
> Ver el análisis completo en [13-decisiones-arquitectonicas.md](13-decisiones-arquitectonicas.md).

## 1. Método y límite

| Aspecto | Detalle |
|---|---|
| Evidencia | Código (`src/**`), DDL (`db/migrations`), configuraciones EF, registro de catálogos, DI (`DependencyInjection.cs`, `Program.cs`) |
| Acceso a SQL Server | **No disponible** en este entorno (el ejecutor de procesos falla con `0xC0000142`). Las consultas para cerrar cada duda están en §8 |
| Criterio de «utilización efectiva» | Un productor o consumidor **alcanzable en producción**: endpoint, página con `@page`, job programado o servicio inyectado en algo alcanzable. Un servicio que solo se construye en tests **no** cuenta |
| Unidad de análisis | 74 tablas + 1 vista (inventario de [01](01-inventario-tablas.md)) |

**Regla clave de esta fase:** se distingue «existe código» de «existe código **conectado**». Un servicio
registrado en DI y cubierto por tests puede no tener **ningún** llamador en producción. Ese es el
hallazgo central de este informe.

---

## 2. Resumen ejecutivo

| # | Hallazgo | Evidencia | Impacto |
|---|---|---|---|
| **N1** | **MPAV está partido en dos mitades: la fachada está en producción, el motor persistido no.** `PlanificacionColaborador.razor:13` inyecta `PlanningCenterPresenter`, que consume `IVacationPlanningFacade` → `MpavVacationPlanningFacade` (disponibilidad y ritmo desde C4 + `MotorRitmoForma`). Pero `IMpavService` **no tiene ningún consumidor de producción**: `MpavService` y las 4 tablas (`MPAV_Config`, `MPAV_Periodos`, `MPAV_Bloques`, `MPAV_Auditoria`) solo se tocan desde tests | `PlanificacionColaborador.razor:13,1250,1304,1353`; `DependencyInjection.cs:248-251`; `IMpavService` solo construido en `MpavEngineTests.cs:49` y `MpavSqlServerTests.cs:83`; la fachada **no** usa `MpavService` (`MpavVacationPlanningFacade.cs:12-17`) | La fachada funciona (ritmo/disponibilidad); el motor persistido quedó sin enchufe: 4 tablas sin uso |
| **N2** | **Las alertas se leen, pero nadie las genera.** `VacationAlerts.razor` y `VacationAlertDetailDialog.razor` consultan `IVacationAlertQueryService`, pero `IVacationAlertGenerationService.GenerateAsync` **no tiene llamador en producción** (solo tests). No hay job, endpoint ni botón | `DependencyInjection.cs:207`; llamadas solo en `VacationAlertGenerationServiceTests.cs:84-182`; 0 coincidencias en `Ibr.Api` | `Vacaciones_Alertas`, `_Detalle`, `Vacaciones_Notificaciones` quedan como **lectura de algo que nunca se escribe** → la pantalla siempre muestra «Aún no hay alertas» |
| **N3** | **La pantalla de alertas no está en el menú.** No hay `INSERT INTO PortalSections` para su ruta | `VacationAlerts.razor:1` (`@page "/control-vacaciones/alertas"`); seeds de `PortalSections` solo en scripts 05 y 16 (otras rutas) | Accesible solo escribiendo la URL |
| **N4** | **`Permissions` es un catálogo CRUD, no un mecanismo de autorización.** No existe `RolePermissions` ni consulta de permisos en políticas | `MaestrosCatalogRegistry.cs:41-48`; `MasterData.razor:2` (`@page "/admin/{Slug}"`); 0 referencias en `PortalAccessService`/políticas | La tabla se usa (se edita) pero su propósito declarado no |
| **N5** | **`Notificaciones_Log` y `Portal_Notificaciones` no existen en el repositorio.** No hay DDL, entidad, ni cadena de texto | grep en todo el repo: 0 coincidencias | O son de otro sistema en la misma base, o los nombres del inventario compartido no coinciden con los físicos (`Vacaciones_Notificaciones`) |
| **N6** | **6 entidades EF apuntan a tablas ausentes y 1 más a una que el script 40 quería borrar.** Ninguna se consulta hoy → **no hay error en ejecución**, pero el modelo miente | `IbrDbContext.cs:11,23,24,25,31,34`; scripts `19:34-44`, `40:31-40` | Deuda latente ([R1](06-riesgos.md#r1)); el único fallo **real** es `Positions` |

**Conclusión:** de las 74 tablas, esta fase las reparte así:

| Estado | N.º | Cuáles |
|---|---:|---|
| 🟢 Activa y utilizada | **35** | identidad/organización (12), `Users`/`UserRoles` (2), integraciones (4), organización laboral (2), solicitudes/planificación (5), libro v2 activo (3), cadena C1–C4 (6), `Indicadores_Snapshot_Mensual` (1) |
| 🔵 Preparada para funcionalidad futura | **18** | 6 de staging de remapeo + 12 de portal externo/Zoho |
| 🟡 Implementada sin actividad | **6** | `Permissions` + 3 `Vacaciones_Stg*` + 2 respaldos |
| 🔴 Código desconectado | **5** | 4 de MPAV + `Vacaciones_Movimientos_Auditoria` |
| 🟠 Implementada parcialmente | **3** | `Vacaciones_Alertas`, `_Detalle`, `Vacaciones_Notificaciones` |
| ⚫ Obsoleta confirmada | **6** | 4 ausentes (script 19) + `Vacaciones_Cierres` + `Vacaciones_EstadoEmpleado` |
| ⚪ Sin evidencia suficiente | **1** | `Positions` |
| **Total** | **74** | |

El motor MPAV es, con diferencia, la mayor inversión no utilizada.

---

## 3. Matriz de utilización efectiva (74 tablas + 1 vista)

Leyenda de **Estado**: 🟢 Activa y utilizada · 🟡 Implementada sin actividad · 🟠 Implementada
parcialmente · 🔴 Código desconectado · 🔵 Preparada para funcionalidad futura · 🟣 Duplicidad potencial ·
⚫ Obsoleta confirmada · ⚪ Sin evidencia suficiente.

Leyenda de **Riesgo de eliminación**: 🔥 Alto · ⚠️ Medio · ✅ Bajo · ➖ Nulo (ya no existe).

### 3.1 Identidad, seguridad y organización

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Areas` | Áreas de Buk | `BukSyncService` | Maestros, `VacationTeamService`, `Empleados.AreaID` | 🟢 | `BukSyncService.cs:1259,1268`; `MaestrosCatalogRegistry.cs:114` | Mantener | 🔥 |
| `Cargos` | Cargos de Buk | `BukSyncService` | Maestros, `VacationTeamService` | 🟢 | `BukSyncService.cs:1323` | Mantener | 🔥 |
| `Cargos_Areas` | Puente cargo↔área | `BukSyncService` / Maestros | `Cargo.Areas` | 🟢 | `CargoConfiguration.cs:33`; `MaestrosCatalogRegistry.cs:143` | Mantener | ⚠️ |
| `Companies` | Empresas | `CompanySyncService` | Maestros, FK `Empleados`/`CesadoProceso` | 🟢 | `CompanySyncService.cs:28,41` | Mantener | 🔥 |
| `Empleados` | Padrón | `BukSyncService` (58 refs) | Todo el sistema | 🟢 | `BukSyncService.cs:477` | Mantener | 🔥 |
| `Usuarios` | Cuentas Entra ID | Sync + alta manual | Auth, portales, impersonación | 🟢 | `AuthService.cs:41`; `BukSyncService.cs:1210` | Mantener | 🔥 |
| `Usuarios_Roles` | Puente usuario↔rol | Sync / Maestros | Autorización | 🟢 | `AppUserConfiguration`; `PortalAccessService` | Mantener | 🔥 |
| `Roles` | Roles | Maestros | `PortalPolicies`, `Portals.RoleID` | 🟢 | `MaestrosCatalogRegistry.cs:34` | Mantener | 🔥 |
| `Permissions` | Catálogo de permisos | Maestros (`/admin/permisos`) | **ninguno en autorización** | 🟡 | `MaestrosCatalogRegistry.cs:43`; sin `RolePermissions` | Completar implementación (RBAC) o documentar como catálogo | ✅ |
| `Portals` | Portales del dashboard | Maestros | `PortalService`, menú | 🟢 | `PortalService.cs:67` | Mantener | 🔥 |
| `PortalSections` | Secciones/rutas | Maestros + seeds 05/16 | `PortalLayout`, menú | 🟢 | `MaestrosCatalogRegistry.cs:181` | Mantener | 🔥 |
| `UserPortals` | Acceso usuario↔portal | Sync / Maestros | `PortalAccessService` | 🟢 | `PortalConfiguration.cs:29-48` | Mantener | 🔥 |
| `Log_Impersonation` | Auditoría Camaleón | `ImpersonationService` | Auditoría, `BukSyncService` (lee) | 🟢 | `ImpersonationService.cs:92-246` | Mantener (`AGENTS.md` §4) | 🔥 |
| `Users` | Identidad legacy | Catálogo Maestros | `GET /api/users`, catálogo | 🟢 (legado) | `UserService.cs:13`; `IUserSessionValidator.cs:9` | Evaluar consolidación (C4) | ⚠️ |
| `UserRoles` | Puente legacy | Catálogo `usuarios` | `User.Roles` | 🟢 (legado) | `MaestrosCatalogRegistry.cs:29` | Evaluar consolidación (C4) | ✅ |
| `Positions` | Cargos legacy | — | `UserService` (JOIN) | ⚪ | `MaestrosCatalogRegistry.cs:145` vs `UserConfiguration.cs:21-23` | Corregir referencia obsoleta (**verificar existencia**) | ⚠️ |

### 3.2 Integraciones y bitácoras

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `IntegrationConnections` | Conexiones y **nombre** del secreto | Maestros | `IntegrationClientFactory`, `ConnectionSecretResolver` | 🟢 | `IntegrationClientFactory.cs:24` | Mantener | 🔥 |
| `IntegrationEndpoints` | Endpoints + cron | Maestros + seeds 05/07/53 | `IntegrationSchedulerService`, `IntegrationRunner` | 🟢 | `IntegrationSchedulerService.cs:74` | Mantener | 🔥 |
| `IntegrationRuns` | Bitácora de corridas | `IntegrationRunner` | Diagnóstico, cleanup | 🟢 | `IntegrationRunner.cs:64,107` | Mantener | ⚠️ |
| `SyncBukLog` | Detalle del sync de Buk | `BukSyncService` | `BukSyncLog` en UI de conexiones | 🟢 | `BukSyncService.cs:182,202,227` | Mantener | ⚠️ |

### 3.3 Organización laboral

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `EmpleadoPeriodos` | Vínculos laborales (alta/cese) | `BukSyncService`, `CesadoProceso` | FIFO, matriz, rollover, cola, preview | 🟢 | `BukSyncService.cs:515`; 5 lectores | Mantener (añadir FK, R8) | 🔥 |
| `Vacaciones_Definitions` | Tipos de Buk | `VacationSyncService` | Motores, consolidación, indicadores | 🟢 | `VacationSyncService.cs:540` | Mantener | 🔥 |

### 3.4 Solicitudes y planificación

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Solicitudes_Vacaciones` | Solicitudes (evidencia Buk) | `VacationSyncService` | 43 refs, casi todo el portal | 🟢 | `VacationSyncService.cs:597` | Mantener | 🔥 |
| `Planificacion_Vacaciones` | Planes propuestos | `VacationTeamService`, `PlanReconciler` | Dashboard, envíos, conciliación | 🟢 | `VacationTeamService.cs:808` | Mantener | 🔥 |
| `Planificacion_Envios` | Envíos de planificación | `PlanificacionEnvioService` | UI de envíos, historial | 🟢 | `PlanificacionEnvioService.cs:334` | Mantener | ⚠️ |
| `Planificacion_Envios_Detalle` | Snapshot por plan | ídem (navegación) | ídem | 🟢 | `PlanificacionEnvioService.cs:495` | Mantener | ⚠️ |
| `Planificacion_Conciliacion_Log` | Decisiones de conciliación | `VacationConciliationService` | Panel de conciliación | 🟢 (⚠ R3) | `VacationConciliationService.cs:195`; script `66:11` «NO ejecutar» | Mantener + **verificar existencia** | 🔥 |

### 3.5 Libro de vacaciones (v2)

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Vacaciones_Movimientos` | Libro de asientos | `VacationMovementService` (+8 servicios) | 29 refs | 🟢 | `VacationMovementService.cs:118` | Mantener | 🔥 |
| `Solicitud_Asignaciones` | Detalle bolsa/periodo | `VacationMovementService` | Cola, matriz, historial, rollover | 🟢 | `VacationMovementService.cs:415` | Mantener | 🔥 |
| `Vacaciones_AsignacionBorrador` | Borradores de asignación | `VacationDraftService` | Preview, movimiento | 🟢 | `VacationDraftService.cs:146-182` | Mantener (el script 40 la creía eliminable) | 🔥 |
| `Vacaciones_Movimientos_Auditoria` | Auditoría de «Acumulada» | **ninguno** | **ninguno** | 🔴 | Solo `VacationActionServiceTests.cs:100`; la acción `MarcarAcumulada` salió del flujo | Candidata a eliminación futura (verificar 0 filas) | ✅ |
| `Vacaciones_Cierres` | Cierre por corte | **ninguno** | **ninguno** | ⚫ | `VacationClosure` 0 refs; sustituida por movimiento `ReferenceType='Cierre'` (`VacationPeriodRollover.cs:104`) | Candidata a eliminación futura | ✅ |

### 3.6 Cadena Excel C1–C4 y remuneraciones

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Vacaciones_ReporteExcel` | **C1** Excel crudo | `ReporteExcelImportService` + UI BaseMaestra | Consolidación C4 | 🟢 | `ReporteExcelImportService.cs:103`; `Consolidator:32,143` | Mantener | 🔥 |
| `Vacaciones_ApiBuk` | **C3** devengos Buk | `VacationSyncService` | Consolidación | 🟢 | `VacationSyncService.cs:262-279` | Mantener | 🔥 |
| `Vacaciones_LedgerFinal` | **C4** saldo consolidado | Consolidación | 39 refs (tabla más leída) | 🟢 | `Consolidator:851,878` | Mantener | 🔥 |
| `Vacaciones_Conciliacion` | Auditoría C1/C3/C2 | Consolidación | Panel Remuneraciones | 🟢 | `RemuneracionesWorkbenchService.cs:59` | Mantener (**verificar existencia física**) | 🔥 |
| `Convenios_Acumulacion` | **C2** acumulados | `RemuneracionesService` | Consolidación, workbench | 🟢 | `RemuneracionesService.cs:163` | Mantener | 🔥 |
| `Acuerdos_Compra` | **C2** comprados | `RemuneracionesService` | Consolidación, workbench | 🟢 | `RemuneracionesService.cs:254` | Mantener | 🔥 |

### 3.7 Legacy retirado (script 19)

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Vacaciones_Periodos` | Devengos por periodo (modelo previo) | — | — | ⚫ | Ausente: `VacationAdminService.cs:128` | Corregir referencia obsoleta (mapeo EF) | ➖ |
| `Vacaciones_MasterSnapshot` | Cabecera lote Base Maestra | — | — | ⚫ | Ausente: `VacationMasterCutoff.cs:6` | Corregir referencia obsoleta | ➖ |
| `Vacaciones_MasterState` | Estado por empleado del lote | — | — | ⚫ | Ausente: ídem | Corregir referencia obsoleta | ➖ |
| `Auditoria_Discrepancias` | Discrepancias del Excel | — | — | ⚫ | Ausente: `VacationAdminService.cs:311` | Corregir referencia obsoleta | ➖ |

### 3.8 Alertas e indicadores

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Vacaciones_Alertas` | Cabecera de alerta por aprobador | **ninguno en producción** | `VacationAlerts.razor`, `VacationAlertDetailDialog.razor` | 🟠 | Escritura en `VacationAlertGenerationService.cs:300`, servicio sin llamador | Completar implementación (programar generación) | ⚠️ |
| `Vacaciones_Alertas_Detalle` | Colaboradores de la alerta | ídem (navegación `:272`) | ídem | 🟠 | ídem | Completar implementación | ⚠️ |
| `Vacaciones_Notificaciones` | Outbox de correos | ídem (`:287`) | Consulta de alertas, `BukSyncService:998` | 🟠 | ídem | Completar implementación | ⚠️ |
| `Indicadores_Snapshot_Mensual` | Foto mensual | `IndicatorsSnapshotJob` (cron 05:00) | Dashboard, indicadores, alertas | 🟢 | `IndicatorSnapshotService.cs:118`; script `12:27` | Mantener | 🔥 |

### 3.9 MPAV

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `MPAV_Periodos` | Periodo adaptativo (centavos) | `MpavService` (**sin consumidor**) | `MpavService` | 🔴 | `DependencyInjection.cs:250`; `IMpavService` solo en tests; la fachada no lo usa (`MpavVacationPlanningFacade.cs:12-17`) | Reservar para V2 o retirar el motor persistido | ✅ |
| `MPAV_Bloques` | Bloques del fraccionamiento | `MpavService` | `MpavService` | 🔴 | ídem; `MpavService.cs:187` | ídem | ✅ |
| `MPAV_Config` | Configuración única (Id=1) | Seed script 62 (1 fila) | `MpavService` | 🔴 | `62:30`; `MpavService.cs:554` | ídem | ✅ |
| `MPAV_Auditoria` | Auditoría MPAV | `MpavService` | nadie | 🔴 | `MpavService.cs:483,615` | ídem | ✅ |

### 3.10 Staging y remapeo (protegidas)

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Remapeo_Lotes` | Lote de remapeo (máquina de estados) | Proceso de remapeo (manual) | Proceso de remapeo | 🔵 | Script 47; `ANALISIS-ESQUEMA.md:18` | Mantener (protegida) | 🔥 |
| `Vacaciones_Movimientos_Temp` | Movimientos propuestos | Proceso de remapeo | Proceso de remapeo | 🔵 | Script 47 | Mantener | 🔥 |
| `Solicitud_Asignaciones_Temp` | Asignaciones propuestas | Proceso | Proceso | 🔵 | Script 47 | Mantener | 🔥 |
| `Convenios_Acumulacion_Temp` | Convenios en staging | Proceso | Proceso | 🔵 | Script 49 | Mantener | 🔥 |
| `Acuerdos_Compra_Temp` | Compras en staging | Proceso | Proceso | 🔵 | Script 49 | Mantener | 🔥 |
| `Vacaciones_LedgerFinal_Temp` | Ledger C4 en staging | Proceso | Proceso | 🔵 | Script 49 | Mantener | 🔥 |
| `Vacaciones_StgLote` | Cabecera asistente importación | — | — | 🟡 | Script 31; 0 refs | Candidata a eliminación futura (tras validar) | ✅ |
| `Vacaciones_StgReporteExcel` | Filas crudas del asistente | — | — | 🟡 | Scripts 31/33 | ídem | ✅ |
| `Vacaciones_StgMapeoSolicitudes` | Mapa solicitud↔empleado | — | — | 🟡 | Script 31 | ídem | ✅ |
| `Vacaciones_EstadoEmpleado` | Modo Normal/Reconstrucción | — | — | ⚫ | Script 38; 0 refs; el 40 la declaraba eliminable | Candidata a eliminación futura | ✅ |

### 3.11 Portal externo, ceses y Zoho (protegidas)

| Tabla | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `CesadoProceso` | Expediente de cese | Otro sistema | Otro sistema | 🔵 | Script 56; 0 refs aquí | Mantener (fuera de alcance) | 🔥 |
| `TrasladoActivos` | Traslados (espejo Zoho) | Otro sistema | Otro sistema | 🔵 | Scripts 56/58/72 | Mantener | 🔥 |
| `TrasladoActivosHistorial` | Historial del traslado | Otro sistema | Otro sistema | 🔵 | Script 56 | Mantener | 🔥 |
| `ZohoSyncEstado` | Cursor de sync Zoho | Otro sistema | Otro sistema | 🔵 | Scripts 56/71 | Mantener | 🔥 |
| `ZohoSyncLog` | Bitácora sync Zoho | Otro sistema | Otro sistema | 🔵 | Scripts 56/71 | Mantener | 🔥 |
| `PortalExternoAcceso` | Acceso de un solo uso | Otro sistema | Otro sistema | 🔵 | Scripts 56/74 | Mantener | 🔥 |
| `PortalExternoConsultaLog` | Auditoría de consultas | Otro sistema | Otro sistema | 🔵 | Scripts 56/74 | Mantener | 🔥 |
| `ZohoKardex` | Kardex de activos | No aplicado (71) | — | 🔵 | `71:14` «NO ejecutar todavía» | Mantener (preparada) | 🔥 |
| `ZohoKardexDetalle` | Equipos por kardex | No aplicado | — | 🔵 | ídem | Mantener | 🔥 |
| `ZohoKardexHistorial` | Eventos del kardex | No aplicado | — | 🔵 | ídem | Mantener | 🔥 |
| `CesadoProcesoActivos` | Activos del cese | No aplicado (73) | — | 🔵 | `73:13` | Mantener | 🔥 |
| `CesadoProcesoHistorial` | Historial del cese | No aplicado | — | 🔵 | ídem | Mantener | 🔥 |

### 3.12 Respaldos y vista

| Objeto | Propósito | Productor | Consumidor | Estado | Evidencia | Recomendación | Riesgo |
|---|---|---|---|---|---|---|---|
| `Vacaciones_Periodos_Bak_20261114` | Respaldo previo a consolidar gémelos | `SELECT INTO` (script 15) | Script 19 (escudo) | 🟡 (respaldo) | `15:52`; `19:25-28` | Mantener | 🔥 |
| `Empleados_Historico_Backup_20261127` | Respaldo previo al borrado masivo | `SELECT INTO` (script 55) | — | 🟡 (respaldo) | `55:357-367` | Mantener | 🔥 |
| `vw_Solicitudes_Vacaciones_Limpio` | Consumo API para C4 | Externo (DBA) | `VacationLedgerConsolidatorService.cs:673` | ⚪ (activa, sin versionar) | 0 `CREATE VIEW` en `db/` | Completar implementación (versionarla) | 🔥 |

---

## 4. Fichas de las 12 estructuras señaladas

### 4.1 `Permissions`

| Punto | Hallazgo |
|---|---|
| 1. Propósito original | Catálogo de acciones autorizables (RBAC fino) |
| 2. Migración | **Ninguna**: tabla preexistente (heredada); EF la mapea por convención |
| 3. Entidad EF | `Permission` → `Permissions` (sin `ToTable`) |
| 4. Lecturas | `MaestrosService.GetRecordsAsync("permisos")` → `db.Set<Permission>()` |
| 5. Escrituras | Mismo catálogo (alta/edición/borrado) |
| 6. UI / endpoints | `MasterData.razor:2` (`@page "/admin/{Slug}"`) → `/admin/permisos`. Sin endpoint de API |
| 7. Jobs | Ninguno |
| 8. Dependencias | Solo el registro de catálogo (`MaestrosCatalogRegistry.cs:43`). **No** hay `RolePermissions`, ni FK, ni consulta en políticas |
| 9. Funcionalidad disponible | CRUD de permisos en Gestión de Maestros |
| 10. ¿Código desconectado? | **No**: el CRUD funciona. Lo desconectado es su **propósito** (autorizar) |
| 11. ¿Sustituida? | Funcionalmente sí: la autorización real es rol + portal (`PortalAccessRequirement`) |
| 12. Consecuencias de eliminarla | Se pierde una pantalla de catálogo; **no** se altera ningún control de acceso. Riesgo real: bajo, pero es el embrión de RBAC fino |
| 13. Recomendación | **Completar implementación** (conectarla a `Roles`) **o** documentarla explícitamente como catálogo informativo. No eliminar |

### 4.2 `Notificaciones_Log` y `Portal_Notificaciones`

| Punto | Hallazgo |
|---|---|
| 1. Propósito | **Desconocido**: no hay ninguna referencia en el repositorio |
| 2. Migración | **Ninguna** de las 74 |
| 3. Entidad EF | Ninguna |
| 4-7. Lecturas / escrituras / UI / jobs | Ninguna detectada |
| 8. Dependencias | Ninguna |
| 9. Funcionalidad | Ninguna implementada aquí |
| 10. ¿Código desconectado? | No hay código que las nombre |
| 11. ¿Sustituida? | **Hipótesis a verificar:** `Vacaciones_Notificaciones` cumple el rol de «log de notificaciones» de vacaciones; `Portal_Notificaciones` podría ser la versión del portal externo (dominio D11). Sin evidencia en el repo |
| 12. Consecuencias de eliminarlas | Si existen y las usa otro sistema: **pérdida de datos y rotura de ese sistema**. No hay forma de saberlo desde el código |
| 13. Recomendación | **Sin evidencia suficiente**. Verificar con `OBJECT_ID` (§8.1). Si existen y no se usan desde aquí: tratarlas como dominio de otro consumidor (**no eliminar**) |

### 4.3 `MPAV_Config`, `MPAV_Periodos`, `MPAV_Bloques`, `MPAV_Auditoria`

| Punto | Hallazgo |
|---|---|
| 1. Propósito | Motor de planificación adaptativa: periodo en centavos, bloques de fraccionamiento, configuración única y auditoría con `Before/AfterJSON` |
| 2. Migración | `62` (crea las 4 + seed `MPAV_Config` Id=1); `64` añade `RowVersion`, `SnapshotC4Hash` y normaliza el índice de bloques |
| 3. Entidad EF | `MpavPeriod`, `MpavBlock`, `MpavConfig`, `MpavAudit` (`MpavConfigurations.cs`) |
| 4. Lecturas | `MpavService` (7 puntos: `:28,187,399,474,554,598,604`) y `PlanningCenterPresenter` vía `IVacationPlanningFacade` |
| 5. Escrituras | `MpavService` (`:483,558,615`) |
| 6. UI / endpoints | `PlanificacionColaborador.razor:13` inyecta `PlanningCenterPresenter` y usa la **fachada** para disponibilidad/ritmo (`:1250,1304,1353`). Las **tablas MPAV no aparecen en ninguna página**: ningún componente inyecta `IMpavService` |
| 7. Jobs | Ninguno |
| 8. Dependencias | `MPAV_Bloques` → `MPAV_Periodos` (CASCADE). `MPAV_Auditoria.PeriodId` sin FK. `MpavService` **solo** lo construye el contenedor; ninguna clase lo inyecta |
| 9. Funcionalidad disponible | Motor completo + 2 suites de tests (`MpavEngineTests`, `MpavSqlServerTests`) + fachada `MpavVacationPlanningFacade` que delega en el legacy |
| 10. ¿Código desconectado? | **Solo la mitad persistida.** `página → PlanningCenterPresenter → IVacationPlanningFacade → MpavVacationPlanningFacade → VacationPlanningDataSource + MotorRitmoForma` **está vivo**. La rama `MpavService → MPAV_*` **no la invoca nadie** |
| 11. ¿Sustituida? | No: convive con el motor FIFO legacy, que es el que realmente usan las pantallas |
| 12. Consecuencias de eliminarlas | Retirar **las 4 tablas** no degrada ninguna pantalla: la fachada no las usa. Retirar **la fachada** sí: se pierden disponibilidad C4 y el ritmo contextual del planificador. Se perdería además `MpavPlanner` (segmentación 7/8/resto), que hoy no se ejecuta |
| 13. Recomendación | **Completar implementación** (conectar el presenter a una página) **o** decidir formalmente el retiro del motor. Antes: confirmar filas (§8.2). **No eliminar sin esa decisión** |

### 4.4 `Vacaciones_Alertas`, `Vacaciones_Alertas_Detalle`, `Vacaciones_Notificaciones`

| Punto | Hallazgo |
|---|---|
| 1. Propósito | Alertas mensuales por aprobador (riesgo y devengo), su detalle por colaborador y el outbox de correos |
| 2. Migración | `52` (3 tablas, 8 FK, 4 CHECK, 5 índices, 2 CASCADE) |
| 3. Entidad EF | `VacationAlert`, `VacationAlertDetail`, `VacationAlertNotification` |
| 4. Lecturas | `VacationAlertQueryService` (`:22,50,57,99,107,131`) → páginas de alertas; `BukSyncService.cs:998` |
| 5. Escrituras | `VacationAlertGenerationService` (`:272` detalle, `:287` notificación, `:300` alerta) — **servicio sin llamador en producción** |
| 6. UI | `VacationAlerts.razor` (`@page "/control-vacaciones/alertas"`), `VacationAlertDetailDialog.razor`. **Sin sección en `PortalSections`** |
| 7. Jobs | **Ninguno.** No hay cron ni endpoint que genere alertas |
| 8. Dependencias | 6 FK a `Empleados`; 2 índices únicos; outbox con `ClaveIdempotencia` |
| 9. Funcionalidad disponible | Pantalla completa (filtros, tabs, detalle, estados, notificaciones) + generación idempotente con `DryRun` |
| 10. ¿Código desconectado? | **Parcialmente**: lectura conectada, escritura huérfana. La propia página lo admite: «Cuando se ejecute el proceso mensual de alertas…» (`VacationAlerts.razor:59`) — proceso que no existe |
| 11. ¿Sustituida? | No. `Indicadores_Snapshot_Mensual` aporta los datos de base, pero no sustituye la alerta |
| 12. Consecuencias de eliminarlas | Se pierde una funcionalidad completa y ya construida; **no** hay datos que se generen hoy. Riesgo funcional bajo, riesgo de retrabajo alto |
| 13. Recomendación | **Completar implementación**: programar la generación (job por cron o endpoint manual con política). Es la brecha más rentable de cerrar (§7) |

### 4.5 `SyncBukLog`

| Punto | Hallazgo |
|---|---|
| 1. Propósito | Detalle del sync de empleados de Buk: contadores por entidad y texto libre |
| 2. Migración | `25` (+`26` añade `BossUnresolved`) |
| 3. Entidad EF | `SyncBukLog` |
| 4. Lecturas | `BukSyncService.cs:202,227` |
| 5. Escrituras | `BukSyncService.cs:182` |
| 6. UI | Consola de conexiones / diagnóstico de sync (lectura del último log) |
| 7. Jobs | `BukEmployeesJob` (`employees`) y `employees-history` |
| 8. Dependencias | `ConnectionID` **sin FK**; sin relación con `IntegrationRuns` |
| 9. Funcionalidad | Bitácora operativa del sync, en producción |
| 10. ¿Desconectado? | No |
| 11. ¿Sustituida? | No; complementa a `IntegrationRuns` con otro grano ([C2](07-consolidacion.md#c2)) |
| 12. Consecuencias de eliminarla | Se pierde la trazabilidad por entidad del sync (cuántos empleados se crearon/actualizaron/desactivaron) y el diagnóstico de incidencias |
| 13. Recomendación | **Mantener**. Añadir `IntegrationRunID` para unirla a la corrida |

### 4.6 `EmpleadoPeriodos`

| Punto | Hallazgo |
|---|---|
| 1. Propósito | Vínculos laborales por empleado (alta/cese) para el cálculo FIFO y el corte por aniversario |
| 2. Migración | `30` (+`70` añade `CompanyID`, `CesadoProcesoID`, `VinculoLaboralId`, `MotivoCese`, `CreadoEl` e índices) |
| 3. Entidad EF | `EmployeePeriod` |
| 4. Lecturas | `VacationQueueService:113`, `VacationPreviewService:53`, `VacationMatrixService:31`, `VacationPeriodRollover:34`, `VacationFifoProposalService:40` |
| 5. Escrituras | `BukSyncService.cs:515` |
| 6. UI | Matriz de vacaciones, saldos, planificación |
| 7. Jobs | `BukEmployeesJob` |
| 8. Dependencias | **Sin FK a `Empleados`** (R8); es referenciada por `Vacaciones_Cierres` |
| 9. Funcionalidad | Activa: sostiene el reparto FIFO por periodo laboral |
| 10. ¿Desconectado? | No |
| 11. ¿Sustituida? | No |
| 12. Consecuencias de eliminarla | Se rompe el FIFO, la matriz y el rollover por aniversario. **Riesgo máximo** |
| 13. Recomendación | **Mantener** y añadir la FK faltante tras verificar huérfanos (§8.4) |

---

## 5. Las 7 entidades EF sobre tablas aparentemente eliminadas

| # | Entidad | DbSet | Tabla | Estado real | ¿Consulta en producción? | ¿Error en runtime hoy? |
|---|---|---|---|---|---|---|
| 1 | `VacationPeriod` | `VacationPeriods` | `Vacaciones_Periodos` | **Ausente** (script 19) | 0 (solo tipo en memoria) | **No** |
| 2 | `VacationMasterSnapshot` | `VacationMasterSnapshots` | `Vacaciones_MasterSnapshot` | **Ausente** (19) | 0 | **No** |
| 3 | `VacationMasterState` | `VacationMasterStates` | `Vacaciones_MasterState` | **Ausente** (19) | 0 | **No** |
| 4 | `AuditDiscrepancy` | `AuditDiscrepancies` | `Auditoria_Discrepancias` | **Ausente** (19) | 0 | **No** |
| 5 | `VacationClosure` | `VacationClosures` | `Vacaciones_Cierres` | **Presente** (el 40 no se aplicó) | 0 | **No** |
| 6 | `VacationMovementAudit` | `VacationMovementAudits` | `Vacaciones_Movimientos_Auditoria` | **Presente** (el 40 no se aplicó) | 0 | **No** |
| 7 | `VacationAssignmentDraft` | `VacationAssignmentDrafts` | `Vacaciones_AsignacionBorrador` | **Presente y activa** | 9 | **No — y el script 40 la borraría** |

### 5.1 ¿Cuáles pueden provocar errores en tiempo de ejecución?

Ordenadas por probabilidad real:

| Probabilidad | Escenario | Consecuencia |
|---|---|---|
| **Alta** | Alguien añade un `Include`/consulta sobre `VacationPeriods`, `VacationMasterSnapshots`, `VacationMasterStates` o `AuditDiscrepancies` | `Invalid object name 'dbo.Vacaciones_...'` (error 208). El modelo EF **invita** al error: las entidades existen y compilan |
| **Alta** | Se abre el catálogo `/admin/posiciones` | Falla si `Positions` no existe (ver §6) |
| **Media** | Se ejecuta `dotnet ef dbcontext script` o `EnsureCreated` contra la BD real | Genera DDL de las 4 tablas ausentes y las **recrea vacías**, introduciendo esquema fantasma |
| **Media** | Se aplica el script 40 («terminar las migraciones pendientes») | Borra `Vacaciones_ReporteExcel` (4.271 filas), `Vacaciones_AsignacionBorrador` y otras 6 → rompe C1 y los borradores ([R2](06-riesgos.md#r2)) |
| **Baja** | Un `ExecuteDelete` sobre `EmpleadoPeriodos` con filas en `Vacaciones_Cierres` | Si la tabla existe, la FK `FK_Cierre_EmpleadoPeriodo` bloquea; si no existe, nada |
| **Nula** | Cualquier operación actual | Ninguna de las 6 entidades huérfanas se consulta |

### 5.2 Matiz importante sobre `VacationPeriod`

Es la única de las siete que **sí se usa**, pero como **tipo en memoria**, no como tabla:
`VacationFifoEngine` la recibe como `IEnumerable<VacationPeriod>` y `VacationTeamService.cs:254` instancia
`new List<VacationPeriod>()` vacía precisamente porque la tabla ya no existe. Retirar la entidad sin
separar antes ese modelo de cálculo **rompe el motor FIFO** y sus tests. Está documentado en
[08 §3](08-candidatos-eliminacion.md#3-mapeos-ef-huérfanos--retiro-de-código-no-de-tablas).

---

## 6. Estructuras ausentes del inventario físico compartido

Estas son las candidatas a discrepancia entre el inventario compartido y la base real. Para cada una,
ambas ramas y su consecuencia:

| Estructura | Si **existe** | Si **no existe** | Consulta |
|---|---|---|---|
| `Positions` | `/admin/posiciones` funciona; `GET /api/users` funciona; tabla legacy activa | **`GET /api/users` devuelve 500** (JOIN con `Positions` en `UserService.cs:22`) y el catálogo falla. Habría que eliminar la proyección o la FK | §8.3 |
| `Vacaciones_Conciliacion` | Panel `RemuneracionesConciliaciones` y consolidación funcionan (lo esperado: la crea el script 19) | **Panel de conciliaciones y `Consolidator:346,593,889` fallan**. Sería el hallazgo más grave de esta fase | §8.5 |
| `Vacaciones_ReporteExcel` | Base Maestra y consolidación C4 funcionan | Importación de Excel y consolidación C4 **inoperantes**. Implicaría que el script 40 **sí** se aplicó | §8.5 |
| `Vacaciones_Cierres` | Sin uso; candidata a baja futura | El script 40 se aplicó parcialmente (contradice la evidencia de C1) | §8.5 |
| `Vacaciones_Movimientos_Auditoria` | Sin uso; candidata a baja futura | ídem | §8.5 |
| `Vacaciones_AsignacionBorrador` | Borradores operativos | **Borradores y preview fallan**; el 40 se aplicó | §8.5 |
| `Planificacion_Conciliacion_Log` | Conciliación de planes operativa | **Conciliar un plan lanza excepción** ([R3](06-riesgos.md#r3)) | §8.5 |
| `Vacaciones_EstadoEmpleado`, `Vacaciones_Stg*` | Sin uso; candidatas a baja futura | Ya eliminadas por el 40 | §8.5 |
| `ZohoKardex*`, `CesadoProcesoActivos`, `CesadoProcesoHistorial` | La iniciativa avanzó | Siguen pendientes (esperado: «NO ejecutar todavía») | §8.7 |
| `Notificaciones_Log`, `Portal_Notificaciones` | **No documentadas aquí**: probablemente de otro sistema en la misma base | No existen: nombres del inventario compartido que no corresponden a ningún objeto | §8.1 |

> **Advertencia:** «ausente del inventario compartido» **no** significa «ausente de la base». Puede ser
> que el inventario compartido esté incompleto (lo más probable, dado que no incluye 23 de nuestras 74
> tablas). La §8.0 reconcilia ambos mundos en una sola consulta.

---

## 7. Recomendaciones por categoría

### 7.1 Mantener (sin cambios)

`Areas`, `Cargos`, `Cargos_Areas`, `Companies`, `Empleados`, `Usuarios`, `Usuarios_Roles`, `Roles`,
`Portals`, `PortalSections`, `UserPortals`, `Log_Impersonation`, `IntegrationConnections`,
`IntegrationEndpoints`, `IntegrationRuns`, `SyncBukLog`, `EmpleadoPeriodos`, `Vacaciones_Definitions`,
`Solicitudes_Vacaciones`, `Planificacion_Vacaciones`, `Planificacion_Envios`,
`Planificacion_Envios_Detalle`, `Vacaciones_Movimientos`, `Solicitud_Asignaciones`,
`Vacaciones_AsignacionBorrador`, `Vacaciones_ReporteExcel`, `Vacaciones_ApiBuk`,
`Vacaciones_LedgerFinal`, `Vacaciones_Conciliacion`, `Convenios_Acumulacion`, `Acuerdos_Compra`,
`Indicadores_Snapshot_Mensual`, las 6 de staging de remapeo, las 2 de respaldo y `vw_Solicitudes_...`.

### 7.2 Completar implementación (hay código, falta conexión)

| Prioridad | Estructura | Qué falta exactamente | Evidencia de la brecha |
|---|---|---|---|
| **P1** | `Vacaciones_Alertas`, `_Detalle`, `Vacaciones_Notificaciones` | Un disparador de `IVacationAlertGenerationService.GenerateAsync` (job mensual o endpoint con política) y la sección en `PortalSections` | Único llamador: tests; la página se autodescribe como «cuando se ejecute el proceso mensual» |
| **P1** | `MPAV_*` (4 tablas) | Decidir si el motor persistido (`MpavService` + `MpavPlanner`) se conecta a la fachada o se retira. La fachada ya está en producción | `IMpavService` sin consumidor; fachada viva en `PlanificacionColaborador.razor:13` |
| **P2** | `Permissions` | Conectarla a `Roles` (tabla puente) o documentar que es solo catálogo | No hay `RolePermissions` |
| **P2** | `vw_Solicitudes_Vacaciones_Limpio` | Versionar su definición; hacer que la consolidación falle si no existe | `Consolidator:671-676` la usa sin comprobación |
| **P3** | `SyncBukLog` | `IntegrationRunID` para unirla a la corrida | `ZohoSyncLog` ya lo tiene |
| **P3** | `EmpleadoPeriodos` | FK a `Empleados` tras limpiar huérfanos | `EmployeePeriodConfiguration` sin FK |

### 7.3 Corregir referencias obsoletas (código, no base)

| Objeto | Acción | Riesgo |
|---|---|---|
| `VacationPeriod` | Separar el VO del motor FIFO y retirar el `DbSet` | Medio (rompe FIFO si se hace mal) |
| `VacationMasterSnapshot`, `VacationMasterState`, `AuditDiscrepancy` | Retirar entidad + configuración + `DbSet` | Bajo |
| `VacationClosure`, `VacationMovementAudit` | Retirar tras decidir su baja de tabla | Bajo |
| `Positions` en `UserService.cs:22` | Quitar la proyección de `PositionName` o resolverla contra `Cargos` | Bajo (cambio de contrato de `/api/users`) |
| Script `40` | Marcarlo «NO APLICAR» | **Nulo** (solo documentación) |

### 7.4 Evaluar consolidación

| Candidato | Con | Evidencia |
|---|---|---|
| `Users` + `UserRoles` (+`Positions`) → `Usuarios` + `Usuarios_Roles` | C4 | `IUserSessionValidator.cs:9`; FK de `IntegrationRuns` al modelo legacy |
| `Vacaciones_Cierres` → movimiento `TipoMovimiento='Cierre'` | C5 | `VacationPeriodRollover.cs:104` |
| `SyncBukLog` como detalle de `IntegrationRuns` | C2 | `ZohoSyncLog.IntegrationRunID` ya lo hace |
| `Planificacion_Envios` + `Vacaciones_Notificaciones` → outbox común | C7 | Columnas casi idénticas |
| 5 patrones de auditoría → patrón único | C6 | `BeforeJSON`, `AntesJson`, `ValorAnterior` bit, etc. |

### 7.5 Candidatas a eliminación futura (solo tras verificación)

| # | Objeto | Precondición indispensable |
|---|---|---|
| 1 | `Vacaciones_Movimientos_Auditoria` | 0 filas (o histórico exportado) + aprobación RRHH |
| 2 | `Vacaciones_Cierres` | 0 filas o reconstruible desde movimientos + C5 decidido |
| 3 | `Vacaciones_EstadoEmpleado` | 0 filas + aprobación RRHH |
| 4 | `Vacaciones_StgLote` / `_StgReporteExcel` / `_StgMapeoSolicitudes` | 0 filas + confirmación del dueño del remapeo |
| 5 | Entidades EF huérfanas (4) | Nunca fueron tablas; es limpieza de código |

**Ninguna se ejecuta en esta fase.** El plan está en [10](10-plan-limpieza-progresivo.md), Fase 4.

---

## 8. Consultas SQL necesarias para completar la verificación

> Todas son de **solo lectura**. No sustituyen al paquete de [`verificacion/`](verificacion/README.md):
> lo completan con las preguntas nuevas de esta fase. Están empaquetadas y listas para ejecutar en
> [`verificacion/07_utilizacion_efectiva.sql`](verificacion/07_utilizacion_efectiva.sql).

### 8.0 Reconciliación inventario compartido ↔ base real

Compara los 74 nombres del inventario con `sys.tables` en **ambas direcciones**:

```sql
-- Requiere pegar la lista de nombres del inventario compartido en el VALUES.
WITH Inventario (Tabla) AS (
    SELECT name FROM (VALUES
        ('Areas'),('Cargos'),('Cargos_Areas'),('Companies'),('Empleados'),('Usuarios'),
        ('Usuarios_Roles'),('Roles'),('Permissions'),('Portals'),('PortalSections'),('UserPortals'),
        ('Log_Impersonation'),('Users'),('UserRoles'),('Positions'),
        ('IntegrationConnections'),('IntegrationEndpoints'),('IntegrationRuns'),('SyncBukLog'),
        ('EmpleadoPeriodos'),('Vacaciones_Definitions'),('Solicitudes_Vacaciones'),
        ('Planificacion_Vacaciones'),('Planificacion_Envios'),('Planificacion_Envios_Detalle'),
        ('Planificacion_Conciliacion_Log'),('Vacaciones_Movimientos'),('Solicitud_Asignaciones'),
        ('Vacaciones_AsignacionBorrador'),('Vacaciones_Movimientos_Auditoria'),('Vacaciones_Cierres'),
        ('Vacaciones_ReporteExcel'),('Vacaciones_ApiBuk'),('Vacaciones_LedgerFinal'),
        ('Vacaciones_Conciliacion'),('Convenios_Acumulacion'),('Acuerdos_Compra'),
        ('Vacaciones_Periodos'),('Vacaciones_MasterSnapshot'),('Vacaciones_MasterState'),
        ('Auditoria_Discrepancias'),('Vacaciones_Alertas'),('Vacaciones_Alertas_Detalle'),
        ('Vacaciones_Notificaciones'),('Indicadores_Snapshot_Mensual'),
        ('MPAV_Periodos'),('MPAV_Bloques'),('MPAV_Config'),('MPAV_Auditoria'),
        ('Remapeo_Lotes'),('Vacaciones_Movimientos_Temp'),('Solicitud_Asignaciones_Temp'),
        ('Convenios_Acumulacion_Temp'),('Acuerdos_Compra_Temp'),('Vacaciones_LedgerFinal_Temp'),
        ('Vacaciones_StgLote'),('Vacaciones_StgReporteExcel'),('Vacaciones_StgMapeoSolicitudes'),
        ('Vacaciones_EstadoEmpleado'),('CesadoProceso'),('CesadoProcesoActivos'),
        ('CesadoProcesoHistorial'),('TrasladoActivos'),('TrasladoActivosHistorial'),
        ('ZohoSyncEstado'),('ZohoSyncLog'),('ZohoKardex'),('ZohoKardexDetalle'),
        ('ZohoKardexHistorial'),('PortalExternoAcceso'),('PortalExternoConsultaLog'),
        ('Vacaciones_Periodos_Bak_20261114'),('Empleados_Historico_Backup_20261127')
    ) AS v(name)
)
SELECT
    COALESCE(i.Tabla, t.name) AS Tabla,
    CASE WHEN i.Tabla IS NOT NULL AND t.name IS NOT NULL THEN 'EN AMBOS (OK)'
         WHEN i.Tabla IS NOT NULL THEN 'EN INVENTARIO, NO EN BD'
         ELSE 'EN BD, NO EN INVENTARIO' END AS Situacion
FROM Inventario AS i
FULL OUTER JOIN (
    SELECT name FROM sys.tables WHERE is_ms_shipped = 0
) AS t ON t.name = i.Tabla
ORDER BY Situacion, Tabla;
```

### 8.1 ¿Existen `Notificaciones_Log` y `Portal_Notificaciones`?

```sql
SELECT v.Nombre,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Nombre, N'U') IS NOT NULL THEN 'EXISTE (tabla)'
            WHEN OBJECT_ID(N'dbo.' + v.Nombre, N'V') IS NOT NULL THEN 'EXISTE (vista)'
            ELSE 'NO EXISTE' END AS Estado
FROM (VALUES ('Notificaciones_Log'), ('Portal_Notificaciones'),
             ('Vacaciones_Notificaciones')) AS v(Nombre);

-- Si existen, ver su forma y actividad:
SELECT o.name, o.type_desc, o.create_date, o.modify_date,
       (SELECT SUM(p.rows) FROM sys.partitions p
         WHERE p.object_id = o.object_id AND p.index_id IN (0,1)) AS FilasAprox
FROM sys.objects o
WHERE o.name IN ('Notificaciones_Log','Portal_Notificaciones') AND o.is_ms_shipped = 0;
```

### 8.2 ¿Las tablas MPAV tienen datos?

```sql
SELECT 'MPAV_Config' AS Tabla, COUNT_BIG(*) AS Filas FROM dbo.MPAV_Config
UNION ALL SELECT 'MPAV_Periodos',   COUNT_BIG(*) FROM dbo.MPAV_Periodos
UNION ALL SELECT 'MPAV_Bloques',    COUNT_BIG(*) FROM dbo.MPAV_Bloques
UNION ALL SELECT 'MPAV_Auditoria',  COUNT_BIG(*) FROM dbo.MPAV_Auditoria;

-- Actividad reciente (si hay filas, alguien las escribió: confirmar quién)
SELECT TOP (20) * FROM dbo.MPAV_Auditoria ORDER BY Id DESC;
```

**Lectura:** si las 4 están vacías (salvo `MPAV_Config` con su fila sembrada), el motor **nunca** se
ejecutó en producción, lo que confirma el hallazgo N1.

### 8.3 `Positions`: existencia y efecto en `/api/users`

```sql
SELECT
    CASE WHEN OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL THEN 'EXISTE' ELSE 'NO EXISTE' END AS Positions,
    (SELECT COUNT(*) FROM sys.foreign_keys WHERE name = 'FK_Users_Positions') AS FkUsersPositions;

IF OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS Filas FROM dbo.Positions;
ELSE
    SELECT 'Positions ausente: GET /api/users fallará (JOIN en UserService.cs:22)' AS Consecuencia;
```

### 8.4 Huérfanos de `EmpleadoPeriodos` (para habilitar la FK)

```sql
SELECT COUNT_BIG(*) AS Huerfanos
FROM dbo.EmpleadoPeriodos ep
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados e WHERE e.EmployeeID = ep.EmployeeID);
```

### 8.5 Las 8 tablas del script 40 + las 2 estructuras críticas a verificar

```sql
SELECT v.Tabla,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'AUSENTE' END AS Estado
FROM (VALUES
    -- las 8 que el script 40 declaraba eliminar
    ('Vacaciones_ReporteExcel'),('Vacaciones_AsignacionBorrador'),('Vacaciones_Cierres'),
    ('Vacaciones_Movimientos_Auditoria'),('Vacaciones_EstadoEmpleado'),
    ('Vacaciones_StgLote'),('Vacaciones_StgReporteExcel'),('Vacaciones_StgMapeoSolicitudes'),
    -- críticas: si faltan, hay fallo funcional
    ('Vacaciones_Conciliacion'),('Planificacion_Conciliacion_Log')
) AS v(Tabla);

-- Y la crítica de C1:
SELECT COUNT_BIG(*) AS FilasC1 FROM dbo.Vacaciones_ReporteExcel;
```

### 8.6 Cobertura de rutas en el menú (`PortalSections`)

```sql
SELECT Route, Title, SectionGroup, IsActive
FROM dbo.PortalSections
WHERE Route LIKE '/control-vacaciones/%'
   OR Route LIKE '/admin/%'
ORDER BY Route;
```

**Lectura:** si `/control-vacaciones/alertas` no aparece, se confirma N3 (pantalla sin entrada de menú).
Y si `/admin/permisos` no aparece, el catálogo de permisos tampoco es navegable.

### 8.7 Estado de la iniciativa Zoho / ceses

```sql
SELECT v.Tabla, v.Script,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'PENDIENTE' END AS Estado
FROM (VALUES
    ('CesadoProceso','56'),('TrasladoActivos','56'),('TrasladoActivosHistorial','56'),
    ('ZohoSyncEstado','56'),('ZohoSyncLog','56'),('PortalExternoAcceso','56'),
    ('PortalExternoConsultaLog','56'),('ZohoKardex','71'),('ZohoKardexDetalle','71'),
    ('ZohoKardexHistorial','71'),('CesadoProcesoActivos','73'),('CesadoProcesoHistorial','73')
) AS v(Tabla, Script)
ORDER BY v.Script, v.Tabla;
```

### 8.8 Triggers o jobs externos que pudieran escribir en las tablas «vacías»

```sql
SELECT OBJECT_NAME(t.parent_id) AS Tabla, t.name AS Trigger_, t.is_disabled
FROM sys.triggers t
WHERE t.is_ms_shipped = 0;

SELECT j.name AS Job, s.step_name, s.command
FROM msdb.dbo.sysjobs j
JOIN msdb.dbo.sysjobsteps s ON s.job_id = j.job_id
WHERE s.command LIKE '%Vacaciones_Alertas%'
   OR s.command LIKE '%MPAV_%'
   OR s.command LIKE '%Vacaciones_Notificaciones%';
```

---

## 9. Exclusiones aplicadas (protegidas, no evaluadas para baja)

| Grupo | Tablas | Motivo |
|---|---|---|
| Ceses y liquidaciones | `CesadoProceso`, `CesadoProcesoActivos`, `CesadoProcesoHistorial`, `TrasladoActivos`, `TrasladoActivosHistorial` | Iniciativa de negocio en curso; otro consumidor |
| Nuevas tablas de Zoho | `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`, `ZohoSyncEstado`, `ZohoSyncLog` | Scripts 71–73 marcados «NO ejecutar todavía» |
| Acceso externo | `PortalExternoAcceso`, `PortalExternoConsultaLog` | Seguridad del portal externo; script 74 «NO ejecutar todavía» |
| Temp de remapeo | `Remapeo_Lotes`, `Vacaciones_Movimientos_Temp`, `Solicitud_Asignaciones_Temp`, `Convenios_Acumulacion_Temp`, `Acuerdos_Compra_Temp`, `Vacaciones_LedgerFinal_Temp` | Proceso activo de reconstrucción |
| Planificación reciente | `Planificacion_Vacaciones`, `Planificacion_Envios`, `Planificacion_Envios_Detalle`, `Planificacion_Conciliacion_Log` | Implementación reciente (scripts 63–69); su baja no se evalúa |

Ninguna de estas se marcó como obsoleta por no tener registros o servicios todavía, tal como exige el
encargo.

---

## 10. Cierre

**Lo que estamos usando de verdad:** 35 tablas con productor y consumidor conectados. El núcleo
(`Empleados` → `Solicitudes_Vacaciones` → `Vacaciones_Movimientos`/`Vacaciones_LedgerFinal`) está vivo y
es donde está el valor.

**Lo que hemos construido y no estamos usando:** el **motor MPAV persistido** (4 tablas, `MpavService`,
`MpavPlanner`, dos suites de tests) y el proceso de alertas (3 tablas y dos pantallas). Ambos son código
de calidad **sin interruptor de encendido**. La **fachada** MPAV, en cambio, sí está en uso: alimenta
disponibilidad y ritmo del planificador operativo.

**Lo que hay que arreglar antes de ampliar:** las 6 entidades EF que apuntan a tablas ausentes (deuda que
invita al error), `Positions` en `/api/users` (posible 500 hoy) y la vista `vw_Solicitudes_...` sin
versionar (fallo silencioso de saldos).

**Decisión que corresponde al negocio:** ¿se enciende MPAV o se retira? ¿Se programa la generación de
alertas? Hasta que se responda, esas 7 tablas deben quedar **intactas**: retirarlas destruiría trabajo
hecho y la posibilidad de activarlo.
