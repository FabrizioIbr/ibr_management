# 02 · Matriz de crecimiento por módulo

> **Naturaleza del documento:** combina **hechos de código** (qué escribe cada operación y cuántas filas
> genera) con **estimaciones teóricas** de volumen. Los volúmenes reales están **[PENDIENTE]** y se
> obtienen con `03-auditoria-produccion.sql`.
>
> **Supuesto de dimensionamiento base [ESTIMADO]:** ~3.000 empleados
> (`docs/database/09-indices-y-mantenimiento.md:194`), actividad laboral normal, 12 meses/año.

---

## 1. Regla de crecimiento del sistema

| Patrón | Tablas | Efecto en capacidad |
|---|---|---|
| **Append-only** (solo inserta) | `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_Cierres`, `Planificacion_Envios*`, `Vacaciones_Alertas*`, `Vacaciones_Consolidacion_Evidencia`, `IntegrationRuns`, `IntegrationFlowRuns`, `SyncBukLog`, `ZohoSyncLog`, `CesadoProcesoHistorial`, `ZohoKardexHistorial`, `TrasladoActivosHistorial`, `PortalExternoConsultaLog`, `Log_Impersonation`, `Planificacion_Conciliacion_Log`, `Remuneraciones_Historico_Auditoria`, tablas `_Historial` temporales | Crecimiento **monótono**; nunca decrece |
| **Upsert / in-place** | `Empleados`, `Areas`, `Cargos`, `Companies`, `Usuarios`, `Vacaciones_ApiBuk`, `Vacaciones_LedgerFinal`, `Indicadores_Snapshot_Mensual`, `ZohoKardex`, `ZohoKardexDetalle`, `ZohoSyncEstado`, `IntegrationSchedulerHeartbeat`, `AppUsers` | Crecimiento **acotado** por el padrón/períodos |
| **Delete + reinsert acotado** | `Vacaciones_AsignacionBorrador`, `Vacaciones_Conciliacion` (por lote/empleado), `CesadoProcesoActivos` (stale), `Vacaciones_Fraccionamiento_Atribucion` | Churn temporal; en tablas versionadas **genera historial** |
| **Soft delete** | `Planificacion_Vacaciones.DeletedAt` | La fila **permanece**; el "borrado" no libera espacio |
| **Catálogo estable** | Roles, Permissions, Portals, PortalSections, MPAV_Config, Indicadores_PoliticaVencidos, Vacaciones_Definitions, IntegrationConnections/Flows/Steps | Casi sin crecimiento |

---

## 2. Operaciones que **crean** vs **actualizan** registros

### 2.1 Control de Vacaciones

| Operación funcional | Escribe | Filas por operación | Naturaleza | Evidencia |
|---|---|---|---:|---|
| Crear plan individual | `Planificacion_Vacaciones` | 1 | append (soft-delete después) | `VacationTeamService.cs:1091-1106` |
| Planificar en conjunto | `Planificacion_Vacaciones` | 2 | append | `VacationTeamService.cs:1584-1601` |
| Editar plan | `Planificacion_Vacaciones` | 0–1 | update/append | `VacationTeamService.cs:1501` |
| Guardar plan (fraccionamiento) | `Vacaciones_Fraccionamiento_Atribucion` | N (reemplaza) + **N filas de historial** | delete+insert → **temporal** | `VacationFractionationAttributionService.cs:130-146`; `89_*.sql:160` |
| Conciliar planificación | `Planificacion_Conciliacion_Log` | 1 por resolución | append | `VacationConciliationService.cs:195-206` |
| Enviar planificación por correo | `Planificacion_Envios` + `_Detalle` | **1 + N** (N = planes del envío) + **JSON duplicado** | append (cada reenvío vuelve a insertar) | `PlanificacionEnvioService.cs:337-369` |
| Reenviar correo | `Planificacion_Envios` (tipo Reenvio) | +1 + N | append | `PlanificacionEnvioService.cs:337-339` |
| Captura diaria de indicadores | `Indicadores_Snapshot_Mensual` | 5 pasadas × empleados; **+N filas nuevas/mes** | upsert | `IndicatorSnapshotService.cs:54-97,710-731` |
| Generar alertas | `Vacaciones_Alertas` + `_Detalle` + `_Notificaciones` | 1 + N empleados + 1 por alerta | append mensual | `VacationAlertGenerationService.cs:243-300` |
| Enviar alertas | `Vacaciones_Notificaciones` | 0 nuevas; actualiza estado | update | `VacationAlertNotificationDispatcher.cs:117-176` |

### 2.2 Remuneraciones / libro de vacaciones

Central: `VacationMovementService.cs`, con guard de escritura en cada operación.

| Operación | Filas generadas | Tablas | Evidencia |
|---|---:|---|---|
| Registrar devengo | 1 movimiento | `Vacaciones_Movimientos` | `VacationMovementService.cs:58` |
| Registrar trunca/ajuste | 1 movimiento | `Vacaciones_Movimientos` | `:98` |
| Registrar goce simple | 1 movimiento | `Vacaciones_Movimientos` | `:137-205` |
| **Goce asignado** | **1 movimiento + N asignaciones** | `Vacaciones_Movimientos`, `Solicitud_Asignaciones` | `:207-318` |
| Reemplazar goce | 1 reverso + 1 movimiento + N asignaciones | idem | `:320-...` |
| Traspaso | **2 movimientos** | `Vacaciones_Movimientos` | `:593-670` |
| Vencimiento | **2 movimientos** | `Vacaciones_Movimientos` | `:680-750` |
| Compensación | 1 movimiento | `Vacaciones_Movimientos` | `:760-836` |
| Anular | 1 reverso (no borra el original) | `Vacaciones_Movimientos` | `:884-908` |
| Reasignar goce | reverso + nuevo + N asignaciones | idem | `:912-1032` |
| Confirmar borrador | 1 movimiento por grupo + N asignaciones | idem + borra borradores | `:1161-1305` |
| Registrar apertura | N movimientos (1 por componente/línea) | `Vacaciones_Movimientos` | `:1317-1411,2440-2514` |
| **Cierre de período** | **1 `Vacaciones_Cierres` + N movimientos** (truncas, devengo residual, 2 traspasos) | `Vacaciones_Cierres`, `Vacaciones_Movimientos` | `:1585-2013` |
| Registrar convenio | 2 movimientos | `Vacaciones_Movimientos`, `Convenios_Acumulacion` | `:2019-2105`; `RemuneracionesService.cs:744-815` |
| Editar convenio | +1 vencimiento o reversos | idem | `RemuneracionesService.cs:807,818-850,1164-1188` |
| Registrar/editar compra | +1 compensación o reversos | `Acuerdos_Compra`, movimientos | `RemuneracionesService.cs:817-886` |
| Incrustar histórico | +auditoría por fila | `Remuneraciones_Historico_Auditoria` | `VacationHistoricalIncorporationWriter.cs:209-269` |

### 2.3 Ceses, Zoho y portal externo

| Operación | Filas | Tablas | Evidencia |
|---|---:|---|---|
| Crear expediente | 1 + 1 historial | `CesadoProceso`, `CesadoProcesoHistorial` | `CesadoService.cs:976-1012` |
| Editar expediente | **1 historial por campo cambiado** | `CesadoProcesoHistorial` | `CesadoService.cs:1135-1142` |
| Evento financiero / pago / corrección | 1 historial por evento | `CesadoProcesoHistorial` | `CesesHistorialWriter.cs:36-52` |
| Verificar activos | upsert de N activos (remueve stale) | `CesadoProcesoActivos` | `ActivoVerificacionService.cs:176-230` |
| Sync Zoho Kardex | 1 cabecera + N detalle + **M historial por cambio** + log | `ZohoKardex*`, `ZohoSyncLog`, `ZohoSyncEstado` | `ZohoKardexSyncService.cs:47-194,315-360` |
| Sync Zoho Traslados | 1 traslado + **1 historial por cambio de estado** + log | `TrasladoActivos*`, `ZohoSyncLog` | `ZohoTrasladoSyncService.cs:65-209,301-309` |
| Invitación portal externo | 1 acceso | `PortalExternoAcceso` | `ExternalCesesAccessService.cs:48-101` |
| Consulta portal externo | **1 log por request (incluye denegados)** | `PortalExternoConsultaLog` | `ExternalCesesAccessService.cs:256-277` |
| Suplantación | 1 log por sesión | `Log_Impersonation` | `ImpersonationService.cs:81-93` |

### 2.4 Integraciones y sincronización Buk

| Operación | Efecto | Frecuencia | Evidencia |
|---|---|---|---|
| Sync empleados | Upsert `Areas`/`Cargos`/`Empleados`/`Usuarios`/`UserPortals`, append `EmpleadoPeriodos`, 1 `SyncBukLog`/corrida | cron definido en BD (no sembrado en migraciones) | `BukSyncService.cs:730-787,1420,1781-1836`; `:406-413` |
| Sync vacaciones | Upsert `Vacaciones_ApiBuk`, inserta `Solicitudes_Vacaciones` nuevas, append movimientos/ledger | **3×/día** (`0 3,12,17 * * *`) | `VacationSyncService.cs:1319-1736`; `68_*.sql:26` |
| Snapshot indicadores | 5 pasadas mensuales/día | **diario 05:00** | `12_*.sql:27`; `IndicatorSnapshotService.cs:710-731` |
| Consolidación vacacional | N+1 por empleado; append cierres/evidencias | diario 07:00 **pero `AutoRunEnabled=0`** | `92_*.sql:52-82`; `BukVacationConsolidationJob.cs` |
| Alertas | mensual / semanal | **auto-run desactivado** | `80_*.sql:154-183` |
| Ceses autosync | batch 25, paralelo 2 | horario **pero desactivado** | `appsettings.json:32-38`; `80_*.sql:175-183` |

---

## 3. Acumulación de históricos, snapshots, auditorías y logs

| Fuente | Tabla(s) | Mecanismo de acumulación | Retención |
|---|---|---|---|
| Libro de movimientos | `Vacaciones_Movimientos` | Toda acción, reverso, cierre, convenio | Ninguna |
| Asignaciones | `Solicitud_Asignaciones` | Por goce/asignación | Ninguna |
| Ledger consolidado | `Vacaciones_LedgerFinal` | 1 fila por empleado×período×bolsa; **no archiva filas obsoletas** | Ninguna (salvo script 87 manual) |
| Snapshots mensuales | `Indicadores_Snapshot_Mensual` | 1 por empleado×mes (congelado al cerrar) | Ninguna |
| Evidencia de consolidación | `Vacaciones_Consolidacion_Evidencia` | **1 append por consulta/run con `ConsultadoEl` distinto** | Ninguna |
| Alertas + detalle + correos | `Vacaciones_Alertas*` | 1 set por período/aprobador | Ninguna |
| Correos de planificación | `Planificacion_Envios*` | 1 por envío/reenvío + JSON duplicado | Ninguna |
| Historial temporal | `Vacaciones_Fraccionamiento_*_Historial` | **System-versioned**: cada update/delete+insert | Ninguna |
| Historial de ceses | `CesadoProcesoHistorial` | 1 por campo/evento | Ninguna |
| Historial Zoho | `ZohoKardexHistorial`, `TrasladoActivosHistorial` | 1 por cambio detectado | Ninguna |
| Bitácoras de integración | `IntegrationRuns`, `IntegrationFlowRuns/Steps`, `SyncBukLog`, `ZohoSyncLog` | 1 por corrida (+1 por paso) | Ninguna |
| Auditoría externa | `PortalExternoConsultaLog` | 1 por request | Ninguna |
| Suplantación | `Log_Impersonation` | 1 por sesión | Ninguna (protegida por `AGENTS.md` §4) |
| Archivo de apertura | `Vacaciones_LedgerFinal_Historico`, `Vacaciones_Apertura_Reemplazos_Historico` | Copia de filas reemplazadas en apertura | Ninguna |
| Staging de remapeo | `Remapeo_Lotes`, `*_Temp` | Persiste por corrida de apertura | **Protegida** (`docs/database/05-ciclo-vida.md:67-88`) |
| Respaldos | `Vacaciones_Periodos_Bak_20261114`, `Empleados_Historico_Backup_20261127` | Copias puntuales | Permanente por diseño |

---

## 4. Información redundante o innecesaria

| Hallazgo | Impacto | Evidencia |
|---|---|---|
| `Planificacion_Envios_Detalle.SnapshotJson` duplica parte del `SnapshotJson` de cabecera | ×2 del JSON de envío | `PlanificacionEnvioService.cs:351,367` |
| Atribuciones de fraccionamiento se **borran y recrean** en cada guardado, y son **temporales** | Write amplification + historial | `VacationFractionationAttributionService.cs:130-146`; `89_*.sql` |
| `CapturePendingAsync` reescribe ~5 meses de snapshots a diario aunque no cambien | Escritura diaria acotada, no crecimiento de filas | `IndicatorSnapshotService.cs:710-731` |
| Reimportar la Base Maestra **anexa** todo el Excel con nuevo `LoteId` (sin dedup) | Hasta 4.271 filas por importación | `ReporteExcelImportService.cs:96-135`; `40_*.sql:5` |
| Staging de apertura no se autolimpia | Persiste por corrida | `VacationOpeningStagingWriter.cs`; `05-ciclo-vida.md:67-88` |
| `Vacaciones_Conciliacion` se borra y repuebla por lote/empleado | Churn, no acumulación neta | `VacationLedgerConsolidatorService.cs:247-251,490-500` |
| Tablas de respaldo y staging protegidas | Espacio "muerto" operativo | `docs/database/05-ciclo-vida.md:107-114` |
| Entidades EF sobre tablas eliminadas | No ocupan espacio; riesgo de error | `19_*.sql:35-44`; `06-riesgos.md:27-50` |

---

## 5. Modelo cuantitativo de crecimiento [ESTIMADO]

### 5.1 Supuestos base

| Variable | Base | Alto | Comentario |
|---|---:|---:|---|
| Empleados activos | 3.000 | 5.000 | Supuesto documentado ~3.000 |
| Rotación anual (ceses) | 12 % | 20 % | Genera expedientes e historial |
| Solicitudes/año por empleado | 3 | 5 | Solicitudes Buk espejadas |
| Movimientos/año por empleado | 20 | 35 | Devengos, goces, traspasos, reversos |
| Snapshots/año por empleado | 12 | 12 | 1 por mes |
| Envíos de planificación/año por empleado | 2 | 4 | Correos con JSON |
| Evidencias de consolidación/año | 50.000 | 300.000 | **Mayor incertidumbre**; depende de pendientes y runs |

### 5.2 Generación anual de filas y bytes (datos, sin índices)

| Fuente | Filas/año (base) | Bytes/fila | MB/año (base) | Naturaleza |
|---|---:|---:|---:|---|
| `Vacaciones_Movimientos` | 60.000 | ~300 | 18 | append |
| `Solicitud_Asignaciones` | 30.000 | ~150 | 4,5 | append |
| `Solicitudes_Vacaciones` | 9.000 | ~120 | 1,1 | append |
| `Planificacion_Vacaciones` | 9.000 | ~600 | 5,4 | append/soft-delete |
| `Vacaciones_LedgerFinal` | 6.000 | ~200 | 1,2 | upsert/append |
| `Vacaciones_ApiBuk` | 6.000 | ~40 | 0,2 | upsert |
| `Indicadores_Snapshot_Mensual` | 36.000 | ~200 | 7,2 | upsert + N/mes |
| `Vacaciones_Alertas*` (3 tablas) | ~25.000 | mixto | ~39 | append |
| `Planificacion_Envios*` | 15.000 | 1,5–8 KB | ~61 | append |
| `Vacaciones_Consolidacion_Evidencia` | **50.000–300.000** | ~3 KB | **150–900** | append |
| `Vacaciones_Consolidacion_Seguimiento` | ~3.000 | ~120 | 0,4 | append |
| Integraciones (runs + logs) | ~4.000 | ~150–1 KB | ~3 | append |
| `Planificacion_Conciliacion_Log` | ~2.000 | ~3 KB | 6 | append |
| Fraccionamiento (atribución + historial) | ~45.000 | ~400–800 | ~25 | temporal |
| Ceses + historial + activos | ~6.000 | ~500–1.000 | ~6 | append |
| Zoho (kardex + detalle + historiales) | ~15.000 | ~300–1.000 | ~8 | append/update |
| `PortalExternoConsultaLog` | ~5.000 | ~1 KB | 5 | append |
| `Log_Impersonation` | ~500 | ~130 | 0,07 | append |
| **Total datos** | **~320.000–430.000** | — | **≈ 340–1.090 MB/año** | — |
| **Total con índices (×1,5–2,5)** | — | — | **≈ 0,5–2,7 GB/año** | — |

> **Conclusión del modelo:** el rango alto está dominado por **evidencia de consolidación** (~0,9 GB/año)
> y **correos HTML** (~60–100 MB/año). El padrón y los catálogos **no** son el problema. La incertidumbre
> principal es la frecuencia real de evidencias de consolidación y el volumen de correos.

### 5.3 Proyección acumulada a diciembre de 2030 [ESTIMADO]

Punto de partida: 2026-12. Se proyectan 4 años (2027–2030). El tamaño actual de la base es
**[PENDIENTE]**; se muestra el **incremento** y un rango de total suponiendo una base inicial de 1–3 GB.

| Escenario | Crecimiento anual (con índices) | Incremento 2027–2030 | Total estimado dic-2030* |
|---|---:|---:|---:|
| **Base** | 0,5–1,5 GB | 2–6 GB | **3–9 GB** |
| **Alto** | 1,5–2,7 GB | 6–11 GB | **7–14 GB** |
| **Estrés** (consolidación intensiva + 5.000 empleados + reimportaciones) | 3–5 GB | 12–20 GB | **13–23 GB** |

\* Total = base inicial supuesta (1–3 GB) + incremento. **No es una medición.** El almacenamiento en
Azure SQL es barato frente al cómputo; el riesgo financiero está en **vCore-segundos**, no en GB.

### 5.4 Tablas que **no** deben crecer (verificar en producción)

`Empleados`, `Areas`, `Cargos`, `Companies`, `Usuarios`, `Roles`, `Permissions`, `Portals`,
`PortalSections`, `MPAV_Config`, `Indicadores_PoliticaVencidos`, `Vacaciones_Definitions`,
`IntegrationConnections/Flows/Steps`. Si su conteo crece mes a mes, hay **duplicación por sync**
(ver `03-auditoria-produccion.sql`, sección de crecimiento mensual).

---

## 6. Métricas que faltan para convertir el modelo en proyección financiera

1. Conteo real y MB por tabla → `03-auditoria-produccion.sql` §2–§4.
2. Crecimiento mensual real de las tablas append → §5 del script.
3. Nº real de empleados, solicitudes/mes, movimientos/mes, envíos/mes y evidencias de consolidación.
4. Tamaño real de `CuerpoHtml`/`SnapshotJson`/`EvidenciaJson` (promedio y percentil 95).
5. Filas reales de `Vacaciones_Consolidacion_Evidencia` y `Planificacion_Envios`.
6. Frecuencia real de los endpoints `employees` y `companies` (no sembrados en migraciones).
7. Ver `05-metricas-azure-requeridas.md` para las métricas de Azure Monitor necesarias.
