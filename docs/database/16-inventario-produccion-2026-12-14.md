# 16 — Inventario técnico de producción (2026-12-14)

> Generado a partir de consultas **de solo lectura** sobre `sqldb-ibrmanagement` (servidor `sql-ibrmanagement-prod`) el 2026-12-14. No ejecuta DDL/DML.
> Objetos: **101 tablas de usuario**, **1 vista de usuario** (`dbo.vw_Solicitudes_Vacaciones_Limpio`), **0 procedimientos**, **0 triggers**, **0 funciones**. La vista de sistema `sys.database_firewall_rules` no se cuenta.
> Total de filas exactas: **136328**; reservado en tablas: **62.08 MB**; usado en tablas: **56.67 MB**. Data file: 176 MB; log: 152 MB.

Los conteos de filas se obtuvieron con `COUNT_BIG(*)` real (los metadatos de partición pueden sobrecontar tablas con múltiples allocation units). Tamaños desde `sys.partitions` + `sys.allocation_units`.

## 1. Inventario completo de las 101 tablas

| Tabla | Filas | MB res. | MB usado | Clasificación | Decisión | PK | FK | Índices | Checks | EF | Refs src/tests/tools/db/docs | Archivos src |
|---|---:|---:|---:|---|---|---|---|---|---|---|---|---|
| `Acuerdos_Compra` | 64 | 0.07 | 0.05 | Operativa indispensable (fuente compras) | Conservar | PK__Acuerdos__3214EC07619E3E66(Id) | EmployeeID→Empleados(EmployeeID); MovimientoID→Vacaciones_Movimientos(MovimientoID) | IX_Compras_Empleado_Periodo_Historico; IX_Compras_EmployeeID; UX_Compras_SourceRecordKey | CK_Compras_EstadoContable; CK_Compras_Historico_Integridad | Sí | 7/8/0/62/48 | src\Ibr.Application\Remuneraciones\ConciliacionHistoricaDtos.cs; src\Ibr.Application\Remuneraciones\RemuneracionesDtos.cs; src\Ibr.Application\Vacations\IVacationLedgerConsolidator.cs; src\Ibr.Infrastructure\Persistence\Configurations\AcuerdoCompraConfiguration.cs; src\Ibr.Infrastructure\Remuneraciones\VacationHistoricalReconciler.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `Acuerdos_Compra_Temp` | 64 | 0.07 | 0.02 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Acuerdos_Compra_Temp(TempAcuerdoID) | EmployeeID→Empleados(EmployeeID); LoteID→Remapeo_Lotes(LoteID); TempMovimientoID→Vacaciones_Movimientos_Temp(TempMovimientoID) | IX_Acu_Temp_Lote_Empleado | CK_Acu_Temp_Dias; CK_Acu_Temp_EstadoTemp | No | 0/0/0/10/21 | —
| `Areas` | 215 | 0.20 | 0.10 | Operativa indispensable | Conservar | PK__Areas__70B82028DC48628B(AreaID) | — | IX_Areas_CostCenter; IX_Areas_DepartmentID; IX_Areas_DivisionID; IX_Areas_ParentAreaID; IX_Areas_Status | — | Sí | 33/40/0/0/42 | src\Ibr.Application\Buk\BukSyncResult.cs; src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Application\Remuneraciones\VacationManagementDtos.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\Cargo.cs; src\Ibr.Infrastructure\Buk\BukApiClient.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Persistence\Configurations\AreaConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\CargoConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Remuneraciones\VacationManagementService.cs; src\Ibr.Infrastructure\Vacations\VacationTeamService.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationDashboard.razo |
| `Backup_Corte20261214_Acuerdos_Compra` | 64 | 0.08 | 0.03 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Acuerdos_Compra_Temp` | 0 | 0.00 | 0.01 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Convenios_Acumulacion` | 136 | 0.08 | 0.05 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Convenios_Acumulacion_Temp` | 0 | 0.00 | 0.01 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Manifest` | 22 | 0.07 | 0.02 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/4/0 | —
| `Backup_Corte20261214_Planificacion_Vacaciones` | 315 | 0.27 | 0.13 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Remapeo_Lotes` | 1692 | 0.57 | 0.52 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Solicitud_Asignaciones` | 306 | 0.08 | 0.05 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Solicitud_Asignaciones_Temp` | 399 | 0.08 | 0.08 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Solicitudes_Vacaciones` | 5276 | 0.63 | 0.59 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Apertura_Reemplazos` | 0 | 0.00 | 0.01 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico` | 5099 | 0.57 | 0.55 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_ApiBuk` | 2620 | 0.20 | 0.18 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Cierres` | 1216 | 0.32 | 0.27 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia` | 584 | 0.71 | 0.60 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento` | 67 | 0.08 | 0.02 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Definitions` | 7 | 0.02 | 0.02 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_LedgerFinal` | 2727 | 0.70 | 0.65 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/1/0 | —
| `Backup_Corte20261214_Vacaciones_LedgerFinal_Historico` | 4252 | 1.07 | 1.02 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_LedgerFinal_Temp` | 4226 | 1.38 | 1.37 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Backup_Corte20261214_Vacaciones_Movimientos` | 12280 | 5.57 | 5.57 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/2/0 | —
| `Backup_Corte20261214_Vacaciones_Movimientos_Temp` | 7149 | 3.13 | 3.08 | Respaldo | Archivar externo y eliminar | — | — | — | — | No | 0/0/0/0/0 | —
| `Cargos` | 432 | 1.33 | 1.16 | Operativa indispensable | Conservar | PK__Cargos__B4E665ED618E12DD(CargoID) | — | IX_Cargos_Name; IX_Cargos_RoleFamilyID; UX_Cargos_Code | — | Sí | 36/20/0/3/71 | src\Ibr.Application\Buk\BukSyncResult.cs; src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\Area.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Maestros\CatalogDefinition.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Persistence\Configurations\CargoConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Vacations\VacationTeamService.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationDashboard.razor; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Components\Shared\IntegrationRunInfo.c |
| `Cargos_Areas` | 4898 | 0.32 | 0.17 | Operativa indispensable | Conservar | PK__Cargos_A__23EDE7EF7B45DB54(CargoID,AreaID) | AreaID→Areas(AreaID); CargoID→Cargos(CargoID) | — | — | Sí | 2/0/0/0/21 | src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\CargoConfiguration.c |
| `CesadoProceso` | 4 | 0.07 | 0.02 | Operativa indispensable (otro módulo) | Conservar sin tocar | PK__CesadoPr__AD6B5C3DBBA601F1(CesadoProcesoID) | EmployeeID→Empleados(EmployeeID); CompanyID→Companies(CompanyID) | IX_CesadoProceso_Company; IX_CesadoProceso_Emp; IX_CesadoProceso_Empleado_Fechas; IX_CesadoProceso_Estado; IX_CesadoProceso_Vinculo; UX_CesadoProceso_Expediente | CK_CesadoProceso_EstadoGeneral; CK_CesadoProceso_EstadoVerificacionActivos; CK_CesadoProceso_EstadoVerificacionBUK | Sí | 74/3/2/199/124 | src\Ibr.Domain\Entities\CesadoProceso.cs; src\Ibr.Domain\Entities\CesadoProcesoActivo.cs; src\Ibr.Domain\Entities\CesadoProcesoHistorial.cs; src\Ibr.Domain\Entities\EmployeePeriod.cs; src\Ibr.Domain\Entities\PortalExternoEntities.cs; src\Ibr.Domain\Entities\TrasladoActivos.cs; src\Ibr.Infrastructure\Ceses\ActivoVerificacionService.cs; src\Ibr.Infrastructure\Ceses\CesadoService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Ceses\CesesEvaluador.cs; src\Ibr.Infrastructure\Ceses\CesesHistorialWriter.cs; src\Ibr.Infrastructure\Persistence\Configurations\CesadoProcesoConfigurations.cs; src\Ibr.Infrastructure\Persistence\Configurations\EmployeePeriodConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalExternoConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `CesadoProcesoActivos` | 7 | 0.07 | 0.02 | Operativa (otro módulo) | Conservar sin tocar | PK_CesadoProcesoActivos(CesadoProcesoActivoID) | CesadoProcesoID→CesadoProceso(CesadoProcesoID); ZohoKardexID→ZohoKardex(ZohoKardexID); ZohoKardexDetalleID→ZohoKardexDetalle(ZohoKardexDetalleID); TrasladoID→TrasladoActivos(TrasladoID) | IX_CesadoProcesoActivos_Cesado_Estado; IX_CesadoProcesoActivos_Identificador; IX_CesadoProcesoActivos_Traslado; UX_CesadoProcesoActivos_Detalle; UX_CesadoProcesoActivos_Evidencia | CK_CesadoProcesoActivos_EstadoActivo; CK_CesadoProcesoActivos_EstadoVerificacion; CK_CesadoProcesoActivos_OrigenEvidencia | Sí | 5/2/1/20/60 | src\Ibr.Infrastructure\Ceses\ActivoVerificacionService.cs; src\Ibr.Infrastructure\Persistence\Configurations\CesadoProcesoConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `CesadoProcesoHistorial` | 21 | 0.07 | 0.03 | Operativa y auditoría (otro módulo) | Conservar sin tocar | PK_CesadoProcesoHistorial(CesadoProcesoHistorialID) | CesadoProcesoID→CesadoProceso(CesadoProcesoID) | IX_CesadoProcesoHistorial_Cesado_Fecha; IX_CesadoProcesoHistorial_Publico; UX_CesadoProcesoHistorial_Evento | CK_CesadoProcesoHistorial_Origen | Sí | 10/0/1/13/58 | src\Ibr.Domain\Entities\CesadoProceso.cs; src\Ibr.Domain\Entities\CesadoProcesoHistorial.cs; src\Ibr.Infrastructure\Ceses\CesadoService.cs; src\Ibr.Infrastructure\Ceses\CesesHistorialWriter.cs; src\Ibr.Infrastructure\Persistence\Configurations\CesadoProcesoConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `Companies` | 3 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Companie__2D971C4CB37705F0(CompanyID) | — | IX_Companies_City_IsActive; IX_Companies_Email; IX_Companies_IsActive; UX_Companies_RUC | — | Sí | 21/152/1/11/60 | src\Ibr.Application\Buk\ICompanySyncService.cs; src\Ibr.Infrastructure\Buk\BukApiClient.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Buk\CompanySyncService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Persistence\Configurations\CompanyConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Components\Shared\IntegrationRunInfo.c |
| `Convenios_Acumulacion` | 136 | 0.13 | 0.09 | Operativa indispensable (fuente acumulaciones) | Conservar | PK__Convenio__3214EC071550A2C1(Id) | EmployeeID→Empleados(EmployeeID); MovimientoID→Vacaciones_Movimientos(MovimientoID) | IX_Convenios_Empleado_Periodo_Historico; IX_Convenios_EmployeeID; UX_Convenios_SourceRecordKey | CK_Convenios_EstadoContable; CK_Convenios_Historico_Integridad | Sí | 6/7/0/71/55 | src\Ibr.Application\Remuneraciones\ConciliacionHistoricaDtos.cs; src\Ibr.Application\Remuneraciones\RemuneracionesDtos.cs; src\Ibr.Application\Vacations\IVacationLedgerConsolidator.cs; src\Ibr.Infrastructure\Persistence\Configurations\ConvenioAcumulacionConfiguration.cs; src\Ibr.Infrastructure\Remuneraciones\VacationHistoricalReconciler.c |
| `Convenios_Acumulacion_Temp` | 45 | 0.07 | 0.02 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Convenios_Acumulacion_Temp(TempConvenioID) | EmployeeID→Empleados(EmployeeID); LoteID→Remapeo_Lotes(LoteID); TempMovimientoID→Vacaciones_Movimientos_Temp(TempMovimientoID) | UX_Conv_Temp_Lote_Empleado_Periodo | CK_Conv_Temp_Dias; CK_Conv_Temp_EstadoTemp | No | 2/5/0/19/22 | src\Ibr.Infrastructure\Vacations\VacationOpeningStagingWriter.cs
| `EmpleadoPeriodos` | 1 | 0.07 | 0.02 | Operativa indispensable | Conservar (validar datos: 1 fila en producción) | PK_EmpleadoPeriodos(PeriodoID) | CesadoProcesoID→CesadoProceso(CesadoProcesoID); CompanyID→Companies(CompanyID); EmployeeID→Empleados(EmployeeID) | IX_EmpleadoPeriodos_Empleado_Fechas; UX_EmpleadoPeriodos_CesadoProceso | — | Sí | 4/3/1/91/117 | src\Ibr.Application\Vacations\VacationPeriodResolver.cs; src\Ibr.Domain\Entities\VacationClosure.cs; src\Ibr.Infrastructure\Persistence\Configurations\EmployeePeriodConfiguration.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `Empleados` | 1278 | 1.07 | 0.97 | Operativa indispensable | Conservar | PK__Empleado__7AD04FF11739699E(EmployeeID) | BossIDMap→Empleados(EmployeeID) | IX_Empleados_BossIDMap; IX_Empleados_CompanyID_FullName; IX_Empleados_NumeroDocumento; IX_Empleados_PersonID; IX_Empleados_Status_BossID | — | Sí | 88/53/13/61212/341 | src\Ibr.Api\Controllers\CesesController.cs; src\Ibr.Api\Controllers\RemuneracionesController.cs; src\Ibr.Application\Auth\ResolvedAppUser.cs; src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Application\Integrations\IIntegrationJob.cs; src\Ibr.Application\Maestros\CatalogSchema.cs; src\Ibr.Application\Remuneraciones\IRemuneracionesService.cs; src\Ibr.Application\Vacations\Indicators\IIndicatorSnapshotService.cs; src\Ibr.Application\Vacations\IVacationAdminService.cs; src\Ibr.Application\Vacations\VacationBagFifo.cs; src\Ibr.Application\Vacations\VacationLedgerAccounts.cs; src\Ibr.Application\Vacations\VacationPolicyResolver.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\CesadoProceso.cs; src\Ibr.Domain\Entities\ImpersonationLog.cs; src\Ibr.Domain\Entities\SyncBukLog.cs; src\Ibr.Domain\Entities\VacationReporteExcel.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukOptions.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Buk\EmployeeDetection.cs; src\Ibr.Infrastructure\Buk\VacationSyncService.cs; src\Ibr.Infrastructure\Integrations\IndicatorsSnapshotJob.cs; src\Ibr.Infrastructure\Maestros\CatalogDefinition.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Maestros\MaestrosService.cs; src\Ibr.Infrastructure\Persistence\Configurations\EmployeeConfiguration.cs; src\Ibr.Infrastructure\Vacations\Indicators\IndicatorSnapshotService.cs; src\Ibr.Infrastructure\Vacations\OpeningPlanning\PlanningLedgerReader.cs; src\Ibr.Infrastructure\Vacations\PlanificacionEnvioService.cs; src\Ibr.Infrastructure\Vacations\TeamHierarchy.cs; src\Ibr.Infrastructure\Vacations\VacationLedgerConsolidatorService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningScenarioBImporter.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningSimulationService.cs; src\Ibr.Infrastructure\Vacations\VacationQueueService.cs; src\Ibr.Infrastructure\Vacations\VacationTeamService.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\Indicators.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationAlerts.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationBalances.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationDashboard.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationFiltersBar.razor; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Components\Portals\Remuneraciones\AcuerdoCompraDialog.razor; src\Ibr.Web\Components\Portals\Remuneraciones\ConvenioAcumulacionDialog.razor; src\Ibr.Web\Components\Portals\Remuneraciones\RemuneracionesSaldos.razo |
| `Indicadores_Ciclo_Captura` | 0 | 0.00 | 0.00 | Operativa (implementada; 0 filas por ciclo) | Conservar | PK_Indicadores_Ciclo_Captura(CaptureID) | — | UX_Indicadores_Captura_Ciclo_Hito_Version | CK_Indicadores_Ciclo_Captura_Conteos; CK_Indicadores_Ciclo_Captura_Horizonte | Sí | 1/8/0/59/34 | src\Ibr.Infrastructure\Persistence\Configurations\IndicatorCaptureManifestConfiguration.cs
| `Indicadores_Ciclo_Excepcion` | 0 | 0.00 | 0.00 | Operativa (implementada; 0 filas) | Conservar | PK_Indicadores_Excepcion(ExceptionID) | CaptureID→Indicadores_Ciclo_Captura(CaptureID); EmployeeID→Empleados(EmployeeID) | IX_Indicadores_Excepcion_Captura_Empleado; IX_Indicadores_Excepcion_Empleado_Estado; IX_Indicadores_Excepcion_NeedKey | CK_Indicadores_Excepcion_Anio; CK_Indicadores_Excepcion_Mes | Sí | 1/5/0/8/8 | src\Ibr.Infrastructure\Persistence\Configurations\IndicatorCaptureExceptionConfiguration.cs
| `Indicadores_Ciclo_Necesidad_Detalle` | 0 | 0.00 | 0.00 | Operativa (implementada; 0 filas) | Conservar | PK_Indicadores_Ciclo_Necesidad(DetailID) | EmployeeID→Empleados(EmployeeID); LedgerID→Vacaciones_LedgerFinal(LedgerID); SnapshotID→Indicadores_Snapshot_Mensual(SnapshotID) | IX_Indicadores_Necesidad_NeedKey; UX_Indicadores_Necesidad_Snapshot_Ledger_Clase; UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase | CK_Indicadores_Necesidad_Clasificacion; CK_Indicadores_Necesidad_Dias; CK_Indicadores_Necesidad_Horizonte | Sí | 1/5/0/27/24 | src\Ibr.Infrastructure\Persistence\Configurations\IndicatorSnapshotNeedDetailConfiguration.cs
| `Indicadores_Objetivos` | 1 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_Indicadores_Objetivos(VigenteDesde) | — | — | CK_Indicadores_Objetivos_Rango | Sí | 1/2/0/11/0 | src\Ibr.Infrastructure\Persistence\Configurations\IndicatorGoalPolicyConfiguration.cs
| `Indicadores_PoliticaVencidos` | 1 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_Indicadores_PoliticaVencidos(PoliticaID) | — | UX_Indicadores_Politica_VigenteDesde | CK_Indicadores_Politica_Codigo; CK_Indicadores_Politica_DiaUno | Sí | 4/1/0/10/15 | src\Ibr.Domain\Entities\IndicatorPolicyMonth.cs; src\Ibr.Infrastructure\Persistence\Configurations\IndicatorPolicyMonthConfiguration.cs; src\Ibr.Infrastructure\Vacations\ExpiredDaysPolicyService.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `Indicadores_Snapshot_Mensual` | 9218 | 4.13 | 4.09 | Operativa indispensable | Conservar | PK_Indicadores_Snapshot(SnapshotID) | EmployeeID→Empleados(EmployeeID) | IX_Indicadores_Empleado; IX_Indicadores_Snapshot_Anio_Mes; UX_Indicadores_Ciclo_Empleado | CK_Indicadores_Anio; CK_Indicadores_Mes | Sí | 2/15/0/146/88 | src\Ibr.Domain\Entities\IndicatorSnapshot.cs; src\Ibr.Infrastructure\Persistence\Configurations\IndicatorSnapshotConfiguration.c |
| `IntegrationConnections` | 2 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Integrat__404A64F3C80B1A52(ConnectionID) | — | UQ__Integrat__38090CF908745A89 | CK_IntegrationConnections_AuthType | Sí | 20/35/3/28/35 | src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Application\Integrations\IConnectionSecretResolver.cs; src\Ibr.Application\Integrations\IIntegrationClientFactory.cs; src\Ibr.Application\Integrations\IIntegrationJob.cs; src\Ibr.Infrastructure\Buk\BukApiClient.cs; src\Ibr.Infrastructure\Buk\BukOptions.cs; src\Ibr.Infrastructure\Ceses\BukEmployeeIndividualService.cs; src\Ibr.Infrastructure\Ceses\CesadoService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Integrations\ConnectionSecretResolver.cs; src\Ibr.Infrastructure\Integrations\IntegrationClientFactory.cs; src\Ibr.Infrastructure\Integrations\IntegrationConnectionHooks.cs; src\Ibr.Infrastructure\Integrations\IntegrationConnectionTester.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationConnectionConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Remuneraciones\RemuneracionesWorkbenchService.cs; src\Ibr.Web\Services\AutomationAdminService.c |
| `IntegrationEndpoints` | 13 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Integrat__A91563F1DC46E9C3(EndpointID) | ConnectionID→IntegrationConnections(ConnectionID) | UQ_IntegrationEndpoints_ConnCode | — | Sí | 28/45/0/91/52 | src\Ibr.Application\Integrations\AutomationContracts.cs; src\Ibr.Application\Integrations\IIntegrationJob.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Integrations\IntegrationRunner.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationEndpointConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Remuneraciones\RemuneracionesWorkbenchService.cs; src\Ibr.Infrastructure\Vacations\Alerts\VacationAlertOrchestratorService.cs; src\Ibr.Infrastructure\Vacations\Ibri\IbriVacationStatusService.cs; src\Ibr.Infrastructure\Vacations\PlanificacionEnvioService.cs; src\Ibr.Infrastructure\Vacations\VacationConciliationService.cs; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Services\AutomationAdminService.cs; src\Ibr.Web\Services\FlowAutomationAdminService.cs; src\Ibr.Web\Services\IntegrationSchedulerService.c |
| `IntegrationFlowRuns` | 12 | 0.07 | 0.02 | Operativa y auditoría indispensable | Conservar | PK_IntegrationFlowRuns(FlowRunID) | FlowID→IntegrationFlows(FlowID); TriggeredByUserID→Usuarios(UserID) | IX_IntegrationFlowRuns_Flow_StartedAt; UX_IntegrationFlowRuns_Running | CK_IntegrationFlowRuns_Status; CK_IntegrationFlowRuns_Trigger | Sí | 9/11/0/8/11 | src\Ibr.Infrastructure\Integrations\IntegrationFlowRunner.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationFlowRunConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Services\FlowAutomationAdminService.cs; src\Ibr.Web\Services\IntegrationSchedulerService.cs; src\Ibr.Web\Services\StaleIntegrationRunsCleanup.c |
| `IntegrationFlowRunSteps` | 22 | 0.07 | 0.02 | Operativa y auditoría indispensable | Conservar | PK_IntegrationFlowRunSteps(FlowRunStepID) | EndpointID→IntegrationEndpoints(EndpointID); FlowStepID→IntegrationFlowSteps(FlowStepID); IntegrationRunID→IntegrationRuns(RunID); FlowRunID→IntegrationFlowRuns(FlowRunID) | UQ_IntegrationFlowRunSteps_Run_Order_Attempt | CK_IntegrationFlowRunSteps_Attempt; CK_IntegrationFlowRunSteps_Status; CK_IntegrationFlowRunSteps_StepOrder | Sí | 5/13/0/6/8 | src\Ibr.Infrastructure\Integrations\IntegrationFlowRunner.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationFlowRunStepConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Services\FlowAutomationAdminService.c |
| `IntegrationFlows` | 1 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_IntegrationFlows(FlowID) | — | UQ_IntegrationFlows_Name | CK_IntegrationFlows_ContinuationCondition; CK_IntegrationFlows_FailurePolicy; CK_IntegrationFlows_MaxRetries; CK_IntegrationFlows_RecoveryPolicy; CK_IntegrationFlows_RetryDelay; CK_IntegrationFlows_Timeout | Sí | 14/9/0/8/5 | src\Ibr.Infrastructure\Integrations\IntegrationFlowRunner.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationFlowConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Services\FlowAutomationAdminService.cs; src\Ibr.Web\Services\IntegrationSchedulerService.c |
| `IntegrationFlowSteps` | 2 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_IntegrationFlowSteps(FlowStepID) | DependsOnFlowID,DependsOnStepID→IntegrationFlowSteps(FlowID,FlowStepID); EndpointID→IntegrationEndpoints(EndpointID); FlowID→IntegrationFlows(FlowID) | IX_IntegrationFlowSteps_DependsOn; UQ_IntegrationFlowSteps_Flow_Endpoint; UQ_IntegrationFlowSteps_Flow_Order; UQ_IntegrationFlowSteps_Flow_Step | CK_IntegrationFlowSteps_ContinuationCondition; CK_IntegrationFlowSteps_DependsOnFlow; CK_IntegrationFlowSteps_DependsOnPair; CK_IntegrationFlowSteps_MaxRetries; CK_IntegrationFlowSteps_NoSelfDependency; CK_IntegrationFlowSteps_RetryDelay; CK_IntegrationFlowSteps_StepOrder; CK_IntegrationFlowSteps_Timeout | Sí | 12/7/0/12/5 | src\Ibr.Infrastructure\Persistence\Configurations\IntegrationFlowStepConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Services\AutomationAdminService.cs; src\Ibr.Web\Services\FlowAutomationAdminService.cs; src\Ibr.Web\Services\IntegrationSchedulerService.c |
| `IntegrationRuns` | 70 | 0.07 | 0.07 | Operativa y auditoría indispensable | Conservar | PK__Integrat__A259D53D4D36E01D(RunID) | EndpointID→IntegrationEndpoints(EndpointID); TriggeredByUserID→Usuarios(UserID) | IX_IntegrationRuns_Endpoint_Started; UX_IntegrationRuns_Running | CK_IntegrationRuns_Status; CK_IntegrationRuns_Trigger | Sí | 23/30/0/33/76 | src\Ibr.Api\Controllers\IntegrationsController.cs; src\Ibr.Application\Integrations\IIntegrationJob.cs; src\Ibr.Application\Integrations\IIntegrationRunner.cs; src\Ibr.Domain\Entities\IntegrationFlowRunStep.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Integrations\IntegrationFlowRunner.cs; src\Ibr.Infrastructure\Integrations\IntegrationRunner.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationRunConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Vacations\Ibri\IbriVacationStatusService.cs; src\Ibr.Infrastructure\Vacations\PlanificacionEnvioService.cs; src\Ibr.Infrastructure\Vacations\VacationConciliationService.cs; src\Ibr.Infrastructure\Vacations\VacationPlanningGate.cs; src\Ibr.Web\Services\AutomationAdminService.cs; src\Ibr.Web\Services\StaleIntegrationRunsCleanup.c |
| `IntegrationSchedulerHeartbeat` | 1 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_IntegrationSchedulerHeartbeat(Id) | — | — | — | Sí | 7/0/0/3/10 | src\Ibr.Domain\Entities\IntegrationSchedulerHeartbeat.cs; src\Ibr.Infrastructure\Persistence\Configurations\IntegrationSchedulerHeartbeatConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Services\IntegrationSchedulerService.c |
| `Log_Impersonation` | 212 | 0.20 | 0.04 | Auditoría indispensable | Conservar (regla AGENTS.md §4) | PK_Log_Impersonation(ImpersonationID) | — | IX_Log_Impersonation_Admin | CK_Log_Impersonation_CloseReason; CK_Log_Impersonation_ResolutionMode | Sí | 7/0/0/29/45 | src\Ibr.Api\Controllers\ImpersonationController.cs; src\Ibr.Application\Auth\AuthClaims.cs; src\Ibr.Application\Auth\ImpersonationContracts.cs; src\Ibr.Domain\Entities\AppUser.cs; src\Ibr.Domain\Entities\ImpersonationLog.cs; src\Ibr.Infrastructure\Persistence\Configurations\ImpersonationLogConfiguration.c |
| `MPAV_Auditoria` | 0 | 0.00 | 0.00 | Pendiente de determinar (motor reservado/no conectado) | Conservar fuera de alcance | PK_MPAV_Auditoria(Id) | — | IX_MPAV_Auditoria_Periodo_Fecha | — | Sí | 1/0/0/5/32 | src\Ibr.Infrastructure\Persistence\Configurations\MpavConfigurations.cs
| `MPAV_Bloques` | 0 | 0.00 | 0.00 | Pendiente de determinar (motor reservado/no conectado) | Conservar fuera de alcance | PK_MPAV_Bloques(Id) | PeriodId→MPAV_Periodos(Id) | UX_MPAV_Bloques_Vivos_Orden | — | Sí | 1/0/0/12/29 | src\Ibr.Infrastructure\Persistence\Configurations\MpavConfigurations.cs
| `MPAV_Config` | 1 | 0.07 | 0.02 | Pendiente de determinar (motor reservado/no conectado) | Conservar fuera de alcance | PK_MPAV_Config(Id) | — | — | — | Sí | 2/0/0/5/32 | src\Ibr.Application\Vacations\Mpav\MpavModels.cs; src\Ibr.Infrastructure\Persistence\Configurations\MpavConfigurations.c |
| `MPAV_Periodos` | 0 | 0.00 | 0.00 | Pendiente de determinar (motor reservado/no conectado) | Conservar fuera de alcance | PK_MPAV_Periodos(Id) | EmployeeID→Empleados(EmployeeID) | UX_MPAV_Periodos_Empleado_Periodo | — | Sí | 1/0/0/27/30 | src\Ibr.Infrastructure\Persistence\Configurations\MpavConfigurations.cs
| `Notificaciones_Log` | 0 | 0.00 | 0.00 | Pendiente de determinar (preparada para Centro de Notificaciones) | Conservar | PK__Notifica__3214EC077E0935EC(Id) | PortalNotificacionId→Portal_Notificaciones(Id) | — | — | No | 0/0/0/0/63 | —
| `Permissions` | 0 | 0.00 | 0.00 | Pendiente de determinar (catálogo sin uso en autorización) | Conservar hasta decisión RBAC | PK__Permissi__EFA6FB0F7DC8A0F0(PermissionID) | — | UQ__Permissi__0FFDA3578E5FF60C | — | Sí | 1/1/0/3/39 | src\Ibr.Infrastructure\Persistence\IbrDbContext.cs
| `Planificacion_Conciliacion_Log` | 27 | 0.07 | 0.07 | Operativa indispensable | Conservar (no tocar rediseño Conciliación) | PK_Planificacion_Conciliacion_Log(Id) | EmployeeID→Empleados(EmployeeID); UsuarioEmployeeID→Empleados(EmployeeID) | IX_Planificacion_Conciliacion_Log_Empleado_Fecha | — | Sí | 1/0/0/25/42 | src\Ibr.Infrastructure\Persistence\Configurations\PlanificacionConciliacionLogConfiguration.cs
| `Planificacion_Envios` | 0 | 0.00 | 0.00 | Operativa implementada sin uso | Conservar | PK_Planificacion_Envios(Id) | EmployeeID→Empleados(EmployeeID); EnviadoPorEmployeeID→Empleados(EmployeeID) | IX_Planificacion_Envios_Empleado_Fecha; IX_Planificacion_Envios_Estado; UX_Planificacion_Envios_Idempotencia | — | Sí | 3/1/0/13/47 | src\Ibr.Infrastructure\Persistence\Configurations\PlanificacionEnvioConfiguration.cs; src\Ibr.Infrastructure\Vacations\PlanificacionEnvioService.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanificacionColaborador.razo |
| `Planificacion_Envios_Detalle` | 0 | 0.00 | 0.00 | Operativa implementada sin uso | Conservar | PK_Planificacion_Envios_Detalle(Id) | EnvioID→Planificacion_Envios(Id); PlanID→Planificacion_Vacaciones(Id) | IX_Planificacion_Envios_Detalle_Envio; IX_Planificacion_Envios_Detalle_Plan | — | Sí | 1/4/0/11/25 | src\Ibr.Infrastructure\Persistence\Configurations\PlanificacionEnvioConfiguration.cs
| `Planificacion_Vacaciones` | 315 | 0.26 | 0.20 | Operativa indispensable | Conservar | PK__Planific__3214EC07E632E365(Id) | EmployeeID→Empleados(EmployeeID); CreatedByEmployeeID→Empleados(EmployeeID); SolicitudID→Solicitudes_Vacaciones(VacationID) | IX_Planificacion_ConnectId; IX_Planificacion_SolicitudID; IX_Planificacion_Vacaciones_EmployeeID; IX_Planificacion_Vacaciones_Vigentes | — | Sí | 10/10/0/104/70 | src\Ibr.Application\Vacations\VacationBagFifo.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\VacationAlertDetail.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationAlertNotificationConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationPlanConfiguration.cs; src\Ibr.Infrastructure\Vacations\Indicators\IndicatorSnapshotService.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.cs; src\Ibr.Infrastructure\Vacations\VacationPlanReconciler.c |
| `Portal_Notificaciones` | 0 | 0.00 | 0.00 | Pendiente de determinar (preparada para Centro de Notificaciones) | Conservar | PK__Portal_N__3214EC07EA23D4B6(Id) | — | — | — | No | 0/0/0/0/72 | —
| `PortalExternoAcceso` | 7 | 0.07 | 0.02 | Operativa (otro módulo) | Conservar sin tocar | PK__PortalEx__66CA1179B9A7BF7A(AccesoID) | EmployeeID→Empleados(EmployeeID); CesadoProcesoID→CesadoProceso(CesadoProcesoID) | IX_PortalExternoAcceso_Cesado; IX_PortalExternoAcceso_Empleado; IX_PortalExternoAcceso_Expira; UX_PortalAcceso_Token | CK_PortalExternoAcceso_Estado | Sí | 13/0/2/74/68 | src\Ibr.Domain\Entities\CesadoProceso.cs; src\Ibr.Domain\Entities\PortalExternoEntities.cs; src\Ibr.Infrastructure\External\Ceses\ExternalCesesAccessService.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalExternoConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `PortalExternoConsultaLog` | 15 | 0.07 | 0.02 | Auditoría (otro módulo) | Conservar sin tocar | PK__PortalEx__7D0B7DAC795D862A(ConsultaID) | AccesoID→PortalExternoAcceso(AccesoID); CesadoProcesoID→CesadoProceso(CesadoProcesoID) | IX_PortalExternoConsultaLog_Acceso; IX_PortalExternoConsultaLog_Cesado; IX_PortalLog_Ip | — | Sí | 9/0/2/31/57 | src\Ibr.Domain\Entities\PortalExternoEntities.cs; src\Ibr.Infrastructure\External\Ceses\ExternalCesesAccessService.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalExternoConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `Portals` | 4 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Portals__B87D5813282D65C6(PortalId) | — | UX_Portals_Code | — | Sí | 160/64/16/25/195 | src\Ibr.Application\Auth\PortalPolicies.cs; src\Ibr.Application\Ibri\Context\IbriContextFactory.cs; src\Ibr.Application\Portals\IPortalAccessService.cs; src\Ibr.Application\Portals\IPortalService.cs; src\Ibr.Application\Portals\PortalDto.cs; src\Ibr.Infrastructure\Auth\CurrentUserAccessor.cs; src\Ibr.Infrastructure\DependencyInjection.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Maestros\MaestrosService.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Portals\PortalAccessService.cs; src\Ibr.Infrastructure\Portals\PortalCache.cs; src\Ibr.Infrastructure\Portals\PortalService.cs; src\Ibr.Infrastructure\Vacations\Alerts\VacationAlertReportBuilder.cs; src\Ibr.Web\Auth\PortalAccessHandler.cs; src\Ibr.Web\Components\_Imports.razor; src\Ibr.Web\Components\Ibri\Core\IbriAssistant.razor; src\Ibr.Web\Components\Ibri\Demo\IbriDemo.razor; src\Ibr.Web\Components\Ibri\Modules\Vacations\IbriBalancesGuide.razor; src\Ibr.Web\Components\Layout\PortalLayout.razor; src\Ibr.Web\Components\Layout\PortalSwitcher.razor; src\Ibr.Web\Components\Pages\Dashboard.razor; src\Ibr.Web\Components\Pages\PortalHome.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesActivos.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesAuditoria.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesAuditoriaTimeline.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesConciliacion.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesConfiguracion.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesDashboard.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesEquipoItem.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesLiberacionResult.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesLiquidaciones.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesSolicitudTimeline.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesUi.cs; src\Ibr.Web\Components\Portals\CesesLiquidaciones\ExpedienteDetalle.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\Expedientes.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\RegistrarCese.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\ComparadorEscenarios.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\EditorBloques.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\LineaTiempoPlan.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\PanelBolsas.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanificacionColaborador.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanificacionSyncUi.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanificacionTabs.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanMonthCard.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningCenterPresenter.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningDistributionBuilder.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningImpactPresentation.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningPeriodIndicators.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningPeriodPresentation.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningSelectionState.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningVisibility.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\PlanningZoneVisuals.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\TarjetaImpacto.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\TarjetaRecomendacion.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationFractionationProgress.razor; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationCenter.razor; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationFlowUi.cs; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationUi.cs; src\Ibr.Web\Components\Portals\GestionMaestros\BaseMaestra.razor; src\Ibr.Web\Components\Portals\GestionMaestros\EndpointRunDialog.razor; src\Ibr.Web\Components\Portals\GestionMaestros\FlowEditorModels.cs; src\Ibr.Web\Components\Portals\GestionMaestros\IntegrationConnections.razor; src\Ibr.Web\Components\Portals\GestionMaestros\MasterData.razor; src\Ibr.Web\Components\Portals\GestionMaestros\PortalManagement.razor; src\Ibr.Web\Components\Portals\GestionMaestros\PortalManagementDetail.razor; src\Ibr.Web\Components\Portals\GestionMaestros\PortalSections.razor; src\Ibr.Web\Components\Portals\PortalUi.cs; src\Ibr.Web\Components\Portals\Remuneraciones\OperationalIssueList.cs; src\Ibr.Web\Components\Portals\Remuneraciones\RemuneracionesConvenios.razor; src\Ibr.Web\Components\Portals\Remuneraciones\RemuneracionesGestionAlertas.razor; src\Ibr.Web\Components\Portals\Remuneraciones\RemuneracionesSaldos.razor; src\Ibr.Web\Components\Portals\Remuneraciones\RemuneracionesUi.cs; src\Ibr.Web\Components\Portals\Remuneraciones\SolicitudesEmpleadoDialog.razor; src\Ibr.Web\Components\Portals\Remuneraciones\VacacionesLedgerPanel.razor; src\Ibr.Web\Components\Portals\Remuneraciones\VacationFunctionalPeriods.razor; src\Ibr.Web\Components\Portals\VacationUi.cs; src\Ibr.Web\Program.cs; src\Ibr.Web\Services\DatabaseWarmupService.c |
| `PortalSections` | 31 | 0.20 | 0.05 | Operativa indispensable | Conservar | PK__PortalSe__80EF0872E832EE4E(SectionId) | PortalId→Portals(PortalId) | — | — | Sí | 11/1/3/34/71 | src\Ibr.Application\Auth\PortalPolicies.cs; src\Ibr.Application\Portals\PortalDto.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalSectionConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\Components\Layout\PortalLayout.razor; src\Ibr.Web\Components\Pages\PortalHome.razor; src\Ibr.Web\Components\Portals\GestionMaestros\BaseMaestra.razor; src\Ibr.Web\Components\Portals\GestionMaestros\MasterData.razor; src\Ibr.Web\Components\Portals\PortalUi.c |
| `Remapeo_Lotes` | 2647 | 1.26 | 1.20 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Remapeo_Lotes(LoteID) | EmployeeID→Empleados(EmployeeID) | UX_Remapeo_Lotes_Empleado_Abierto | CK_Remapeo_Lotes_Estado; CK_Remapeo_Lotes_Politica | No | 11/21/0/22/52 | src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningStagingWriter.c |
| `Remuneraciones_Historico_Auditoria` | 455 | 0.20 | 0.15 | Auditoría indispensable (corte/incorporación histórica) | Conservar | PK_Remuneraciones_Historico_Auditoria(Id) | EmployeeID→Empleados(EmployeeID) | IX_Hist_Audit_SourceRecordKey; IX_Hist_Audit_Tipo_Fecha | — | Sí | 2/3/0/11/20 | src\Ibr.Domain\Entities\HistoricalIncorporationAudit.cs; src\Ibr.Infrastructure\Persistence\Configurations\HistoricalIncorporationAuditConfiguration.c |
| `Roles` | 3 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Roles__8AFACE3AE076A757(RoleID) | — | UQ__Roles__8A2B61603C543E02 | — | Sí | 52/34/0/6/78 | src\Ibr.Api\Auth\AuthPrincipalFactory.cs; src\Ibr.Api\Controllers\VacationsController.cs; src\Ibr.Application\Auth\AuthenticatedUserDto.cs; src\Ibr.Application\Auth\EffectiveUserContext.cs; src\Ibr.Application\Auth\PortalPolicies.cs; src\Ibr.Application\Auth\ResolvedAppUser.cs; src\Ibr.Application\Ibri\Capabilities\IbriCapabilityRegistry.cs; src\Ibr.Application\Ibri\Context\IbriContextFactory.cs; src\Ibr.Application\Ibri\Contracts\IbriCapability.cs; src\Ibr.Application\Ibri\Contracts\IbriContext.cs; src\Ibr.Domain\Entities\AppUser.cs; src\Ibr.Domain\Entities\User.cs; src\Ibr.Infrastructure\Auth\AppUserDirectory.cs; src\Ibr.Infrastructure\Auth\AuthService.cs; src\Ibr.Infrastructure\Auth\CurrentUserAccessor.cs; src\Ibr.Infrastructure\Buk\BukApiClient.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Persistence\Configurations\AppUserConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\UserConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Portals\PortalService.cs; src\Ibr.Web\Auth\EffectiveAuthorizationHandlers.cs; src\Ibr.Web\Components\Ibri\Demo\IbriDemo.razor; src\Ibr.Web\Components\Pages\Login.razor; src\Ibr.Web\Services\DatabaseWarmupService.c |
| `Solicitud_Asignaciones` | 537 | 0.20 | 0.12 | Operativa indispensable (detalle solicitud) | Conservar | PK_Solicitud_Asignaciones(AsignacionID) | MovimientoID→Vacaciones_Movimientos(MovimientoID); VacationID→Solicitudes_Vacaciones(VacationID) | IX_Asig_Movimiento; IX_Asig_Vacation; UX_Asig_Detalle | CK_Asig_Bolsa; CK_Asig_Dias_Positivo | Sí | 10/14/0/113/56 | src\Ibr.Application\Vacations\IVacationMatrixService.cs; src\Ibr.Application\Vacations\IVacationMovementService.cs; src\Ibr.Domain\Entities\VacationMovement.cs; src\Ibr.Domain\Entities\VacationRequestAssignment.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationRequestAssignmentConfiguration.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.cs; src\Ibr.Infrastructure\Vacations\VacationMatrixService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.c |
| `Solicitud_Asignaciones_Temp` | 921 | 0.32 | 0.23 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Solicitud_Asignaciones_Temp(TempAsignacionID) | LoteID→Remapeo_Lotes(LoteID); TempMovimientoID→Vacaciones_Movimientos_Temp(TempMovimientoID); VacationID→Solicitudes_Vacaciones(VacationID) | UX_Asig_Temp_Detalle | CK_Asig_Temp_Dias; CK_Asig_Temp_Estado | No | 6/10/0/24/22 | src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningStagingWriter.c |
| `Solicitudes_Vacaciones` | 5276 | 0.88 | 0.79 | Operativa indispensable | Conservar | PK__Solicitu__E420DF8457018502(VacationID) | EmployeeID→Empleados(EmployeeID) | IX_Solicitudes_EstadoMapeo_EmployeeID; IX_Solicitudes_Vacaciones_Employee_Status | CK_Solicitudes_EstadoMapeo | Sí | 5/15/0/120/86 | src\Ibr.Domain\Entities\VacationRequest.cs; src\Ibr.Domain\Entities\VacationRequestAssignment.cs; src\Ibr.Infrastructure\Buk\VacationSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationRequestConfiguration.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `SyncBukLog` | 28 | 0.20 | 0.11 | Operativa y auditoría indispensable | Conservar | PK_SyncBukLog(SyncBukLogID) | — | IX_SyncBukLog_StartedAt | CK_SyncBukLog_Status | Sí | 10/1/0/14/53 | src\Ibr.Domain\Entities\SyncBukLog.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\SyncBukLogConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `TrasladoActivos` | 15 | 0.07 | 0.03 | Operativa (otro módulo) | Conservar sin tocar | PK__Traslado__199FA09BAFBB74D9(TrasladoID) | CesadoID→CesadoProceso(CesadoProcesoID); ZohoKardexID→ZohoKardex(ZohoKardexID) | IX_TrasladoActivos_Cesado; IX_TrasladoActivos_Doc; IX_TrasladoActivos_Estado; IX_TrasladoActivos_Kardex; IX_TrasladoActivos_Solicitud; UX_TrasladoActivos_Zoho | — | Sí | 28/1/3/196/100 | src\Ibr.Application\Zoho\ZohoOptions.cs; src\Ibr.Domain\Entities\CesadoProceso.cs; src\Ibr.Domain\Entities\CesadoProcesoActivo.cs; src\Ibr.Domain\Entities\TrasladoActivos.cs; src\Ibr.Domain\Entities\ZohoKardex.cs; src\Ibr.Infrastructure\Ceses\CesadoService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Ceses\CesesEvaluador.cs; src\Ibr.Infrastructure\Ceses\ZohoTrasladoSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\TrasladoActivosConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Web\appsettings.jso |
| `TrasladoActivosHistorial` | 15 | 0.07 | 0.02 | Operativa y auditoría (otro módulo) | Conservar sin tocar | PK__Traslado__975206EF09211816(HistorialID) | TrasladoID→TrasladoActivos(TrasladoID) | UX_TrasladoHist | — | Sí | 9/0/0/7/41 | src\Ibr.Domain\Entities\TrasladoActivos.cs; src\Ibr.Infrastructure\Ceses\ZohoTrasladoSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\TrasladoActivosConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `UserPortals` | 24 | 0.20 | 0.04 | Operativa indispensable | Conservar | PK_UserPortals(UserID,PortalID) | PortalID→Portals(PortalId); UserID→Usuarios(UserID) | — | — | Sí | 4/2/0/7/39 | src\Ibr.Application\Portals\IPortalService.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalConfiguration.cs; src\Ibr.Infrastructure\Portals\PortalService.c |
| `Usuarios` | 865 | 0.26 | 0.20 | Operativa indispensable | Conservar | PK__Usuarios__1788CCAC8A99C4AB(UserID) | EmployeeID→Empleados(EmployeeID) | UX_Usuarios_EmailCorporativo; UX_Usuarios_IdentidadExterna | CK_Usuarios_AuthenticationSource | Sí | 40/18/0/64/125 | src\Ibr.Api\Controllers\ImpersonationController.cs; src\Ibr.Application\Auth\AuthenticatedUserDto.cs; src\Ibr.Application\Auth\IAuthService.cs; src\Ibr.Application\Auth\IUserSessionValidator.cs; src\Ibr.Application\Buk\IBukSyncService.cs; src\Ibr.Application\Users\UserDto.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\AppUserAuthentication.cs; src\Ibr.Domain\Entities\ImpersonationLog.cs; src\Ibr.Infrastructure\Auth\AuthService.cs; src\Ibr.Infrastructure\Auth\ImpersonationService.cs; src\Ibr.Infrastructure\Buk\BukJobs.cs; src\Ibr.Infrastructure\Buk\BukSyncService.cs; src\Ibr.Infrastructure\Maestros\MaestrosCatalogRegistry.cs; src\Ibr.Infrastructure\Persistence\Configurations\AppUserConfiguration.cs; src\Ibr.Infrastructure\Persistence\Configurations\PortalConfiguration.cs; src\Ibr.Infrastructure\Users\UserService.cs; src\Ibr.Web\Auth\EntraOidcEvents.cs; src\Ibr.Web\Components\Pages\Login.razor; src\Ibr.Web\Components\Pages\PortalHome.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesAuditoria.razor; src\Ibr.Web\Components\Portals\CesesLiquidaciones\CesesDashboard.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\Indicators.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationAlerts.razor; src\Ibr.Web\Components\Portals\ControlVacaciones\VacationDashboard.razor; src\Ibr.Web\Components\Portals\GestionMaestros\AutomationProcessCatalog.cs; src\Ibr.Web\Services\DatabaseWarmupService.c |
| `Usuarios_Roles` | 4 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Usuarios__AF27604F14A5C61E(UserID,RoleID) | RoleID→Roles(RoleID); UserID→Usuarios(UserID) | — | — | Sí | 1/3/0/3/29 | src\Ibr.Infrastructure\Persistence\Configurations\AppUserConfiguration.cs
| `Vacaciones_Alertas` | 0 | 0.00 | 0.00 | Operativa implementada sin uso | Conservar | PK_Vacaciones_Alertas(AlertID) | AprobadorEmployeeID→Empleados(EmployeeID); AprobadorOriginalEmployeeID→Empleados(EmployeeID); GerenteEmployeeID→Empleados(EmployeeID) | IX_Vacaciones_Alertas_Estado_Vencimiento; UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador | CK_Vacaciones_Alertas_Dias; CK_Vacaciones_Alertas_Etapa; CK_Vacaciones_Alertas_Tipo | Sí | 1/4/0/16/43 | src\Ibr.Infrastructure\Persistence\Configurations\VacationAlertConfiguration.cs
| `Vacaciones_Alertas_Detalle` | 0 | 0.00 | 0.00 | Operativa implementada sin uso | Conservar | PK_Vacaciones_Alertas_Detalle(DetalleID) | AlertID→Vacaciones_Alertas(AlertID); BossEmployeeIDActual→Empleados(EmployeeID); EmployeeID→Empleados(EmployeeID) | IX_Vacaciones_Alertas_Detalle_Empleado; UX_Vacaciones_Alertas_Detalle_Alerta_Empleado | CK_Vacaciones_Alertas_Detalle_Dias | Sí | 1/3/0/14/24 | src\Ibr.Infrastructure\Persistence\Configurations\VacationAlertDetailConfiguration.cs
| `Vacaciones_Apertura_Reemplazos` | 0 | 0.07 | 0.02 | Temporal de reconstrucción (0 filas; código muerto) | Eliminar tras retirar código | PK_Apertura_Reemplazos(ReemplazoID) | — | UX_Apertura_Reemplazo_Ledger; UX_Apertura_Reemplazo_Movimiento | CK_Apertura_Reemplazos_Referencia; CK_Apertura_Reemplazos_Tipo | No | 7/3/0/30/10 | src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs
| `Vacaciones_Apertura_Reemplazos_Historico` | 5099 | 0.70 | 0.56 | Histórica no operativa | Archivar externo y eliminar | PK_Vacaciones_Apertura_Reemplazos_Historico(ReemplazoID) | — | IX_AperturaReemplazosHistorico_Ledger; IX_AperturaReemplazosHistorico_Run | — | No | 0/0/0/11/6 | —
| `Vacaciones_ApiBuk` | 2616 | 0.51 | 0.41 | Operativa indispensable (fuente Buk C3) | Conservar | PK_Vacaciones_ApiBuk(ApiPeriodoID) | EmployeeID→Empleados(EmployeeID) | IX_ApiBuk_EmployeeID | — | Sí | 11/20/0/22/41 | src\Ibr.Application\Buk\IVacationSyncService.cs; src\Ibr.Application\Vacations\IVacationLedgerConsolidator.cs; src\Ibr.Application\Vacations\VacationPolicyResolver.cs; src\Ibr.Domain\Entities\VacationApiBuk.cs; src\Ibr.Infrastructure\Buk\VacationSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationApiBukConfiguration.cs; src\Ibr.Infrastructure\Vacations\BukDefinitionBag.cs; src\Ibr.Infrastructure\Vacations\VacationMovementService.c |
| `Vacaciones_Cierres` | 1216 | 0.51 | 0.50 | Operativa y auditoría indispensable | Conservar | PK_Vacaciones_Cierres(CierreID) | EmpleadoPeriodoID→EmpleadoPeriodos(PeriodoID); EmployeeID→Empleados(EmployeeID); MovimientoID→Vacaciones_Movimientos(MovimientoID) | IX_Cierre_Empleado_Fecha; UX_Cierre_Empleado_Vinculo_Periodo | — | Sí | 2/10/0/60/58 | src\Ibr.Domain\Entities\VacationClosure.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationClosureConfiguration.c |
| `Vacaciones_Consolidacion_Evidencia` | 584 | 0.63 | 0.59 | Auditoría y operativa indispensable | Conservar | PK_Vacaciones_Consolidacion_Evidencia(EvidenciaID) | EmployeeID→Empleados(EmployeeID); IntegrationRunID→IntegrationRuns(RunID); SeguimientoID→Vacaciones_Consolidacion_Seguimiento(SeguimientoID) | IX_VacConsolidacionEvidencia_IntegrationRun; IX_VacConsolidacionEvidencia_Periodo_Consultado | CK_VacConsolidacionEvidencia_Evaluacion; CK_VacConsolidacionEvidencia_Json; CK_VacConsolidacionEvidencia_Resultado | Sí | 1/7/0/8/19 | src\Ibr.Infrastructure\Persistence\Configurations\VacationConsolidationEvidenceConfiguration.cs
| `Vacaciones_Consolidacion_Seguimiento` | 67 | 0.07 | 0.04 | Operativa y auditoría indispensable | Conservar | PK_Vacaciones_Consolidacion_Seguimiento(SeguimientoID) | CierreID→Vacaciones_Cierres(CierreID); EmployeeID→Empleados(EmployeeID); EvidenciaAceptadaID→Vacaciones_Consolidacion_Evidencia(EvidenciaID); UltimaEvidenciaEvaluadaID→Vacaciones_Consolidacion_Evidencia(EvidenciaID) | IX_VacConsolidacionSeguimiento_ProximaConsulta; UX_VacConsolidacionSeguimiento_Identidad | CK_VacConsolidacionSeguimiento_Estado; CK_VacConsolidacionSeguimiento_Identidad; CK_VacConsolidacionSeguimiento_Intentos | Sí | 1/7/0/11/9 | src\Ibr.Infrastructure\Persistence\Configurations\VacationConsolidationTrackingConfiguration.cs
| `Vacaciones_Definitions` | 7 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK__Vacacion__9D6655340851DB61(DefinitionID) | — | — | — | Sí | 7/2/0/7/39 | src\Ibr.Application\Buk\IVacationSyncService.cs; src\Ibr.Application\Vacations\IVacationDefinitionCache.cs; src\Ibr.Application\Vacations\VacationPolicyResolver.cs; src\Ibr.Domain\Entities\VacationApiBuk.cs; src\Ibr.Domain\Entities\VacationRequest.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationDefinitionConfiguration.cs; src\Ibr.Infrastructure\Vacations\VacationFifoEngine.c |
| `Vacaciones_Fraccionamiento_Atribucion` | 3 | 0.07 | 0.02 | Operativa indispensable | Conservar | PK_VacFraccAtribucion(AtribucionID) | EmployeeID,VinculoLaboralId,EarningPeriodId→Vacaciones_Fraccionamiento_Politica(EmployeeID,VinculoLaboralId,EarningPeriodId) | IX_VacFraccAtribucion_Periodo; UX_VacFraccAtribucion_OrigenBloque | CK_VacFraccAtribucion_Atribucion; CK_VacFraccAtribucion_Bloque; CK_VacFraccAtribucion_Compra; CK_VacFraccAtribucion_Confirmada; CK_VacFraccAtribucion_Dias; CK_VacFraccAtribucion_Json; CK_VacFraccAtribucion_OrigenTipo; CK_VacFraccAtribucion_Resolucion | Sí | 3/2/0/9/12 | src\Ibr.Infrastructure\Persistence\Configurations\VacationFractionationAttributionConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `Vacaciones_Fraccionamiento_Atribucion_Historial` | 13 | 0.07 | 0.02 | Auditoría estructural (system-versioning) | Conservar | — | — | ix_Vacaciones_Fraccionamiento_Atribucion_Historial | — | No | 1/2/0/5/8 | src\Ibr.Infrastructure\Persistence\IbrDbContext.cs
| `Vacaciones_Fraccionamiento_Politica` | 385 | 0.26 | 0.20 | Operativa indispensable | Conservar | PK_VacFraccPolitica(EmployeeID,VinculoLaboralId,EarningPeriodId) | EmployeeID→Empleados(EmployeeID) | — | CK_VacFraccPolitica_Derecho; CK_VacFraccPolitica_Identidad; CK_VacFraccPolitica_Origen; CK_VacFraccPolitica_Politica | Sí | 3/2/0/5/8 | src\Ibr.Infrastructure\Persistence\Configurations\VacationFractionationPolicyConfiguration.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.c |
| `Vacaciones_Fraccionamiento_Politica_Historial` | 0 | 0.00 | 0.00 | Auditoría estructural (system-versioning) | Conservar | — | — | ix_Vacaciones_Fraccionamiento_Politica_Historial | — | No | 1/2/0/5/5 | src\Ibr.Infrastructure\Persistence\IbrDbContext.cs
| `Vacaciones_LedgerFinal` | 2290 | 2.07 | 1.37 | Operativa indispensable (proyección oficial) | Conservar y normalizar columnas | PK_Vacaciones_LedgerFinal(LedgerID) | EmployeeID→Empleados(EmployeeID) | IX_Ledger_EmployeeID; IX_Ledger_EsVigente; IX_Ledger_OpeningRun; IX_Ledger_Vinculo_Periodo; UX_Ledger_Empleado_Periodo_Tipo | CK_Ledger_Tipo | Sí | 27/23/0/273/109 | src\Ibr.Application\Buk\VacationSyncResult.cs; src\Ibr.Application\Remuneraciones\IRemuneracionesWorkbenchService.cs; src\Ibr.Application\Remuneraciones\RemuneracionesWorkbenchDtos.cs; src\Ibr.Application\Vacations\IVacationHistoryService.cs; src\Ibr.Application\Vacations\IVacationLedgerReferenceService.cs; src\Ibr.Application\Vacations\VacationLedgerProjector.cs; src\Ibr.Application\Vacations\VacationTeamDtos.cs; src\Ibr.Domain\Entities\VacationLedgerFinal.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationLedgerFinalConfiguration.cs; src\Ibr.Infrastructure\Remuneraciones\VacationHistoricalReconciler.cs; src\Ibr.Infrastructure\Vacations\Indicators\IndicatorSnapshotService.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.cs; src\Ibr.Infrastructure\Vacations\VacationLedgerConsolidatorService.cs; src\Ibr.Infrastructure\Vacations\VacationLedgerReferenceService.cs; src\Ibr.Infrastructure\Vacations\VacationMovementService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs; src\Ibr.Web\Components\Portals\ControlVacaciones\CollaboratorDetailDialog.razor; src\Ibr.Web\Components\Portals\VacationUi.c |
| `Vacaciones_LedgerFinal_Historico` | 4252 | 2.07 | 2.02 | Histórica no operativa | Archivar externo y eliminar | PK_Vacaciones_LedgerFinal_Historico(LedgerID) | — | IX_LedgerFinalHistorico_EmpleadoPeriodoTipo; IX_LedgerFinalHistorico_OpeningRun | — | No | 0/5/0/46/6 | —
| `Vacaciones_LedgerFinal_Temp` | 6515 | 2.88 | 2.85 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Vacaciones_LedgerFinal_Temp(TempLedgerID) | EmployeeID→Empleados(EmployeeID); LoteID→Remapeo_Lotes(LoteID) | IX_Ledger_Temp_Vinculo_Periodo; UX_Ledger_Temp_Lote_Empleado_Periodo_Tipo | CK_Ledger_Temp_EstadoTemp | No | 12/10/0/67/26 | src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningStagingWriter.c |
| `Vacaciones_Movimientos` | 15380 | 10.57 | 10.52 | Operativa indispensable (libro de asientos) | Conservar | PK_Vacaciones_Movimientos(MovimientoID) | EmployeeID→Empleados(EmployeeID); MovimientoAnteriorID→Vacaciones_Movimientos(MovimientoID); ReversalOfMovementId→Vacaciones_Movimientos(MovimientoID) | IX_Mov_Empleado_Bolsa_Periodo; IX_Mov_Empleado_Fecha; IX_Mov_MovimientoAnterior; IX_Mov_OpeningRun; IX_Mov_Referencia; IX_Mov_Source; IX_Mov_Vinculo_Periodo_Bolsa; UX_Mov_Idempotencia_Legacy; UX_Mov_PostingKey; UX_Mov_Reverso | CK_Mov_Anulacion; CK_Mov_Bolsa; CK_Mov_Compensacion_Legales; CK_Mov_Devengo_Positivo; CK_Mov_Dias_NoCero; CK_Mov_Estado; CK_Mov_Goce_Solicitud; CK_Mov_Reverso_NoSelf; CK_Mov_Tipo; CK_Mov_Traspaso_Referencia | Sí | 30/30/0/357/146 | src\Ibr.Application\Vacations\IVacationDraftService.cs; src\Ibr.Application\Vacations\IVacationHistoryService.cs; src\Ibr.Application\Vacations\IVacationMatrixService.cs; src\Ibr.Application\Vacations\IVacationQueueService.cs; src\Ibr.Application\Vacations\VacationLedgerProjector.cs; src\Ibr.Domain\Entities\VacationMovement.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationMovementConfiguration.cs; src\Ibr.Infrastructure\Remuneraciones\RemuneracionesWorkbenchService.cs; src\Ibr.Infrastructure\Remuneraciones\VacationHistoricalReconciler.cs; src\Ibr.Infrastructure\Vacations\VacationFifoProposalService.cs; src\Ibr.Infrastructure\Vacations\VacationFractionationConcurrencyLocks.cs; src\Ibr.Infrastructure\Vacations\VacationHistoryService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.c |
| `Vacaciones_Movimientos_Temp` | 21523 | 12.32 | 12.20 | Temporal de reconstrucción | Archivar externo y eliminar | PK_Vacaciones_Movimientos_Temp(TempMovimientoID) | EmployeeID→Empleados(EmployeeID); LoteID→Remapeo_Lotes(LoteID) | IX_Mov_Temp_Empleado_Periodo; IX_Mov_Temp_Lote_Empleado; IX_Mov_Temp_Vinculo_Periodo_Bolsa; UX_Mov_Temp_PostingKey | CK_Mov_Temp_Dias; CK_Mov_Temp_Estado | No | 5/16/0/59/35 | src\Ibr.Infrastructure\Vacations\VacationOpeningPromotionService.cs; src\Ibr.Infrastructure\Vacations\VacationOpeningStagingWriter.c |
| `Vacaciones_Notificaciones` | 0 | 0.00 | 0.00 | Operativa implementada sin uso | Conservar | PK_Vacaciones_Notificaciones(NotificacionID) | AlertID→Vacaciones_Alertas(AlertID) | IX_Vacaciones_Notificaciones_Alerta; IX_Vacaciones_Notificaciones_Outbox; UX_Vacaciones_Notificaciones_Idempotencia | CK_Vacaciones_Notificaciones_Intentos | Sí | 2/0/0/6/61 | src\Ibr.Application\Vacations\Alerts\IVacationAlertNotificationDispatcher.cs; src\Ibr.Infrastructure\Persistence\Configurations\VacationAlertNotificationConfiguration.c |
| `ZohoKardex` | 2 | 0.07 | 0.02 | Operativa (otro módulo) | Conservar sin tocar | PK_ZohoKardex(ZohoKardexID) | EmployeeID→Empleados(EmployeeID) | IX_ZohoKardex_Documento; IX_ZohoKardex_Empleado; IX_ZohoKardex_Fechas; UX_ZohoKardex_Record | CK_ZohoKardex_EstatusGeneralTrabajador; CK_ZohoKardex_ValidacionFinanzas | Sí | 27/0/1/20/73 | src\Ibr.Domain\Entities\CesadoProcesoActivo.cs; src\Ibr.Domain\Entities\TrasladoActivos.cs; src\Ibr.Domain\Entities\ZohoKardex.cs; src\Ibr.Infrastructure\Ceses\CesadoService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Ceses\CesesEvaluador.cs; src\Ibr.Infrastructure\Ceses\ZohoKardexSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\CesadoProcesoConfigurations.cs; src\Ibr.Infrastructure\Persistence\Configurations\TrasladoActivosConfigurations.cs; src\Ibr.Infrastructure\Persistence\Configurations\ZohoKardexConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `ZohoKardexDetalle` | 7 | 0.07 | 0.02 | Operativa (otro módulo) | Conservar sin tocar | PK_ZohoKardexDetalle(ZohoKardexDetalleID) | ZohoKardexID→ZohoKardex(ZohoKardexID) | IX_ZohoKardexDetalle_Estado; IX_ZohoKardexDetalle_Fechas; IX_ZohoKardexDetalle_Identificador; UX_ZohoKardexDetalle_Record | CK_ZohoKardexDetalle_EstatusActivo | Sí | 19/0/1/15/51 | src\Ibr.Domain\Entities\CesadoProcesoActivo.cs; src\Ibr.Domain\Entities\ZohoKardex.cs; src\Ibr.Infrastructure\Ceses\ActivoVerificacionService.cs; src\Ibr.Infrastructure\Ceses\CesesDiagnosticoService.cs; src\Ibr.Infrastructure\Ceses\CesesEvaluador.cs; src\Ibr.Infrastructure\Ceses\ZohoKardexSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\CesadoProcesoConfigurations.cs; src\Ibr.Infrastructure\Persistence\Configurations\ZohoKardexConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `ZohoKardexHistorial` | 7 | 0.07 | 0.02 | Operativa y auditoría (otro módulo) | Conservar sin tocar | PK_ZohoKardexHistorial(ZohoKardexHistorialID) | ZohoKardexDetalleID→ZohoKardexDetalle(ZohoKardexDetalleID); ZohoKardexID→ZohoKardex(ZohoKardexID) | IX_ZohoKardexHistorial_Detalle; IX_ZohoKardexHistorial_Kardex_Fecha; IX_ZohoKardexHistorial_Publico; UX_ZohoKardexHistorial_Evento | — | Sí | 13/0/1/11/55 | src\Ibr.Domain\Entities\ZohoKardex.cs; src\Ibr.Infrastructure\Ceses\ZohoKardexSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\ZohoKardexConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `ZohoSyncEstado` | 2 | 0.07 | 0.02 | Operativa (otro módulo) | Conservar sin tocar | PK__ZohoSync__D47F63DC95E2F4B0(Modulo) | — | — | — | Sí | 8/0/1/22/41 | src\Ibr.Domain\Entities\ZohoSyncEntities.cs; src\Ibr.Infrastructure\Ceses\ZohoKardexSyncService.cs; src\Ibr.Infrastructure\Ceses\ZohoTrasladoSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\ZohoSyncConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |
| `ZohoSyncLog` | 10 | 0.07 | 0.02 | Operativa y auditoría (otro módulo) | Conservar sin tocar | PK__ZohoSync__7E50DEA6789122A3(SyncID) | — | IX_ZohoSyncLog_Modulo; IX_ZohoSyncLog_Modulo_Documento | — | Sí | 12/0/1/21/56 | src\Ibr.Domain\Entities\ZohoSyncEntities.cs; src\Ibr.Infrastructure\Ceses\ZohoKardexSyncService.cs; src\Ibr.Infrastructure\Ceses\ZohoTrasladoSyncService.cs; src\Ibr.Infrastructure\Persistence\Configurations\ZohoSyncConfigurations.cs; src\Ibr.Infrastructure\Persistence\IbrDbContext.c |

## 2. Tablas configuradas en EF Core ausentes en producción

| Tabla ausente | Evidencia en repositorio | Clasificación | Acción propuesta |
|---|---|---|---|
| `Auditoria_Discrepancias` | `IbrDbContext.cs:11`; configuración `AuditDiscrepancyConfiguration`; script 19 la eliminó | Obsoleta | Retirar entidad/configuración y tipos asociados. |
| `Positions` | `IbrDbContext.cs:67`; `PositionConfiguration`; `UserService` ya hace sonda defensiva | Obsoleta/legado | Retirar del modelo y del catálogo `posiciones` cuando se cierre identidad legacy. |
| `UserRoles` | `UserConfiguration` (join `ToTable("UserRoles")`); entidad `User` | Obsoleta/legado | Retirar junto con `Users`. |
| `Users` | `IbrDbContext.cs:82`; `UserConfiguration`; `UserService`/`UsersController` | Obsoleta/legado | Retirar endpoint/catálogo legacy o decidir migración de identidad. |
| `Vacaciones_AsignacionBorrador` | `IbrDbContext.cs:45`; `VacationAssignmentDraftConfiguration`; `VacationDraftService`; `VacationDraftsController`; UI `RemuneracionesSaldos.razor` | Pendiente de determinar (funcionalidad activa referenciada) | No recrear ni eliminar código en esta fase; decidir con negocio si se restaura tabla o se retira borrador. |
| `Vacaciones_Conciliacion` | `IbrDbContext.cs:41`; `VacationConciliacionConfiguration`; `VacationLedgerConsolidatorService`; `RemuneracionesWorkbenchService`; `RemuneracionesController` | Pendiente de determinar (entrelazada con rediseño Conciliación) | **No tocar en esta etapa**; resolver dentro del rediseño de Conciliación Vacacional. |
| `Vacaciones_MasterSnapshot` | `IbrDbContext.cs:35`; `VacationMasterSnapshotConfiguration`; comentario en `VacationMasterCutoff.cs:6` | Obsoleta | Retirar entidad/configuración. |
| `Vacaciones_MasterState` | `IbrDbContext.cs:36`; `VacationMasterStateConfiguration`; comentario en `VacationMasterCutoff.cs:6` | Obsoleta | Retirar entidad/configuración. |
| `Vacaciones_Movimientos_Auditoria` | `IbrDbContext.cs:43`; `VacationMovementAuditConfiguration`; solo referenciada en pruebas | Obsoleta | Retirar entidad/configuración y pruebas asociadas. |
| `Vacaciones_Periodos` | `IbrDbContext.cs:37`; `VacationPeriodConfiguration`; comentario en `VacationAdminService.cs:143` | Obsoleta | Retirar entidad/configuración. |
| `Vacaciones_ReporteExcel` | `IbrDbContext.cs:38`; `VacationReporteExcelConfiguration`; `ReporteExcelImportService`; `VacationLedgerConsolidatorService`; `MasterDataController` devuelve 410 | Obsoleta (flujos C1 retirados) | Retirar C1/importador y simplificar consolidador sin tocar Conciliación. |

## 3. Diccionario de columnas de tablas críticas

### `Vacaciones_LedgerFinal`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `LedgerID` | int | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `Periodo` | nvarchar(20) | False | False | — |
| 4 | `InicioPeriodo` | date | True | False | — |
| 5 | `FinPeriodo` | date | True | False | — |
| 6 | `MaximoGoce` | date | True | False | — |
| 7 | `Tipo` | varchar(15) | False | False | — |
| 8 | `Ganadas` | decimal(12,4) | False | False | `((0))` |
| 9 | `Tomadas` | decimal(12,4) | False | False | `((0))` |
| 10 | `Compensadas` | decimal(12,4) | False | False | `((0))` |
| 11 | `Adelantadas` | decimal(12,4) | False | False | `((0))` |
| 12 | `Vencidas` | decimal(12,4) | False | False | `((0))` |
| 13 | `Truncas` | decimal(12,4) | False | False | `((0))` |
| 14 | `Acumuladas` | decimal(12,4) | False | False | `((0))` |
| 15 | `SaldoPendiente` | decimal(12,4) | False | False | `((0))` |
| 16 | `LoteOrigen` | int | True | False | — |
| 17 | `CalculadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 18 | `EsVigente` | bit | False | False | `((1))` |
| 19 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 20 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 21 | `OpeningRunId` | int | True | False | — |
| 22 | `ReservasAprobadas` | decimal(12,4) | False | False | `((0))` |
| 23 | `Suspense` | decimal(12,4) | False | False | `((0))` |
| 24 | `Confianza` | varchar(5) | True | False | — |

### `Vacaciones_Movimientos`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `MovimientoID` | int | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `TipoMovimiento` | varchar(10) | False | False | — |
| 4 | `Bolsa` | varchar(15) | True | False | — |
| 5 | `Periodo` | nvarchar(20) | True | False | — |
| 6 | `Fecha` | date | False | False | — |
| 7 | `Dias` | decimal(12,4) | False | False | — |
| 8 | `ReferenciaTipo` | varchar(10) | True | False | — |
| 9 | `ReferenciaID` | int | True | False | — |
| 10 | `Motivo` | nvarchar(500) | True | False | — |
| 11 | `Estado` | varchar(7.5) | False | False | `('Vigente')` |
| 12 | `CreadoPor` | nvarchar(150) | True | False | — |
| 13 | `CreadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 14 | `AnuladoPor` | nvarchar(150) | True | False | — |
| 15 | `AnuladoEl` | datetime2 | True | False | — |
| 16 | `MotivoAnulacion` | nvarchar(500) | True | False | — |
| 17 | `EsAcumulada` | bit | False | False | `((0))` |
| 18 | `MovimientoAnteriorID` | int | True | False | — |
| 19 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 20 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 21 | `PostingKey` | nvarchar(200) | True | False | — |
| 22 | `ReversalOfMovementId` | int | True | False | — |
| 23 | `SourceSystem` | varchar(15) | True | False | — |
| 24 | `SourceRecordKey` | nvarchar(200) | True | False | — |
| 25 | `SourceHash` | varchar(32) | True | False | — |
| 26 | `OpeningRunId` | int | True | False | — |
| 27 | `Confianza` | varchar(5) | True | False | — |
| 28 | `EstadoRevision` | varchar(15) | True | False | — |

### `Vacaciones_LedgerFinal_Temp`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `TempLedgerID` | int | False | True | — |
| 2 | `LoteID` | int | False | False | — |
| 3 | `EmployeeID` | int | False | False | — |
| 4 | `Periodo` | nvarchar(20) | False | False | — |
| 5 | `InicioPeriodo` | date | True | False | — |
| 6 | `FinPeriodo` | date | True | False | — |
| 7 | `MaximoGoce` | date | True | False | — |
| 8 | `Tipo` | varchar(15) | False | False | — |
| 9 | `Ganadas` | decimal(12,4) | False | False | `((0))` |
| 10 | `Tomadas` | decimal(12,4) | False | False | `((0))` |
| 11 | `Compensadas` | decimal(12,4) | False | False | `((0))` |
| 12 | `Adelantadas` | decimal(12,4) | False | False | `((0))` |
| 13 | `Vencidas` | decimal(12,4) | False | False | `((0))` |
| 14 | `Truncas` | decimal(12,4) | False | False | `((0))` |
| 15 | `Acumuladas` | decimal(12,4) | False | False | `((0))` |
| 16 | `SaldoPendiente` | decimal(12,4) | False | False | `((0))` |
| 17 | `EstadoTemp` | varchar(10) | False | False | `('Borrador')` |
| 18 | `CalculadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 19 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 20 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 21 | `OpeningRunId` | int | True | False | — |
| 22 | `SourceHash` | varchar(32) | True | False | — |
| 23 | `Confianza` | varchar(5) | True | False | — |
| 24 | `ReservasAprobadas` | decimal(12,4) | False | False | `((0))` |
| 25 | `Suspense` | decimal(12,4) | False | False | `((0))` |

### `Vacaciones_Movimientos_Temp`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `TempMovimientoID` | int | False | True | — |
| 2 | `LoteID` | int | False | False | — |
| 3 | `EmployeeID` | int | False | False | — |
| 4 | `TipoMovimiento` | varchar(10) | False | False | — |
| 5 | `Bolsa` | varchar(15) | True | False | — |
| 6 | `Periodo` | nvarchar(20) | True | False | — |
| 7 | `Fecha` | date | False | False | — |
| 8 | `Dias` | decimal(12,4) | False | False | — |
| 9 | `ReferenciaTipo` | varchar(10) | True | False | — |
| 10 | `ReferenciaID` | int | True | False | — |
| 11 | `EstadoTemp` | varchar(10) | False | False | `('Borrador')` |
| 12 | `MovimientoOficialID` | int | True | False | — |
| 13 | `CreatedAt` | datetime2 | False | False | `(sysutcdatetime())` |
| 14 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 15 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 16 | `PostingKey` | nvarchar(200) | True | False | — |
| 17 | `ReversalOfMovementId` | int | True | False | — |
| 18 | `SourceSystem` | varchar(15) | True | False | — |
| 19 | `SourceRecordKey` | nvarchar(200) | True | False | — |
| 20 | `SourceHash` | varchar(32) | True | False | — |
| 21 | `OpeningRunId` | int | True | False | — |
| 22 | `Confianza` | varchar(5) | True | False | — |
| 23 | `EstadoRevision` | varchar(15) | True | False | — |

### `Vacaciones_LedgerFinal_Historico`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `LedgerID` | int | False | False | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `Periodo` | nvarchar(20) | False | False | — |
| 4 | `InicioPeriodo` | date | True | False | — |
| 5 | `FinPeriodo` | date | True | False | — |
| 6 | `MaximoGoce` | date | True | False | — |
| 7 | `Tipo` | varchar(15) | False | False | — |
| 8 | `Ganadas` | decimal(12,4) | False | False | — |
| 9 | `Tomadas` | decimal(12,4) | False | False | — |
| 10 | `Compensadas` | decimal(12,4) | False | False | — |
| 11 | `Adelantadas` | decimal(12,4) | False | False | — |
| 12 | `Vencidas` | decimal(12,4) | False | False | — |
| 13 | `Truncas` | decimal(12,4) | False | False | — |
| 14 | `Acumuladas` | decimal(12,4) | False | False | — |
| 15 | `SaldoPendiente` | decimal(12,4) | False | False | — |
| 16 | `LoteOrigen` | int | True | False | — |
| 17 | `CalculadoEl` | datetime2 | False | False | — |
| 18 | `EsVigente` | bit | False | False | — |
| 19 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 20 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 21 | `OpeningRunId` | int | True | False | — |
| 22 | `ReservasAprobadas` | decimal(12,4) | False | False | — |
| 23 | `Suspense` | decimal(12,4) | False | False | — |
| 24 | `Confianza` | varchar(5) | True | False | — |
| 25 | `ArchivadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 26 | `ArchivadoPor` | nvarchar(150) | True | False | — |
| 27 | `MotivoArchivo` | varchar(20) | False | False | — |

### `Vacaciones_Apertura_Reemplazos`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `ReemplazoID` | int | False | True | — |
| 2 | `OpeningRunId` | int | False | False | — |
| 3 | `MovimientoID` | int | True | False | — |
| 4 | `LedgerID` | int | True | False | — |
| 5 | `Tipo` | varchar(10) | False | False | — |
| 6 | `CreadoEl` | datetime2 | False | False | `(sysutcdatetime())` |

### `Vacaciones_Apertura_Reemplazos_Historico`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `ReemplazoID` | int | False | False | — |
| 2 | `OpeningRunId` | int | False | False | — |
| 3 | `MovimientoID` | int | True | False | — |
| 4 | `LedgerID` | int | True | False | — |
| 5 | `Tipo` | varchar(10) | False | False | — |
| 6 | `CreadoEl` | datetime2 | False | False | — |
| 7 | `ArchivadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 8 | `ArchivadoPor` | nvarchar(150) | True | False | — |
| 9 | `MotivoArchivo` | varchar(20) | False | False | — |

### `Vacaciones_Consolidacion_Seguimiento`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `SeguimientoID` | bigint | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `VinculoLaboralId` | nvarchar(80) | False | False | — |
| 4 | `EarningPeriodId` | nvarchar(40) | False | False | — |
| 5 | `FechaAniversario` | date | False | False | — |
| 6 | `Estado` | nvarchar(30) | False | False | — |
| 7 | `UltimoIntentoEl` | datetime2 | True | False | — |
| 8 | `ProximaConsultaEl` | datetime2 | True | False | — |
| 9 | `NumeroIntentos` | int | False | False | `((0))` |
| 10 | `CierreID` | int | True | False | — |
| 11 | `ConsolidadoEl` | date | True | False | — |
| 12 | `ConvalidacionPrevistaEl` | date | True | False | — |
| 13 | `ConvalidadoEl` | date | True | False | — |
| 14 | `EvidenciaAceptadaID` | bigint | True | False | — |
| 15 | `UltimaEvidenciaEvaluadaID` | bigint | True | False | — |
| 16 | `CreadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 17 | `ActualizadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 18 | `VersionFila` | timestamp | False | False | — |

### `Vacaciones_Consolidacion_Evidencia`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `EvidenciaID` | bigint | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `VinculoLaboralId` | nvarchar(80) | False | False | — |
| 4 | `EarningPeriodId` | nvarchar(40) | False | False | — |
| 5 | `IntegrationRunID` | int | True | False | — |
| 6 | `ConsultadoEl` | datetime2 | False | False | — |
| 7 | `ResultadoConsulta` | nvarchar(30) | False | False | — |
| 8 | `RespuestaCompleta` | bit | False | False | — |
| 9 | `EvidenciaNormalizadaJson` | nvarchar(max) | True | False | — |
| 10 | `DiasEfectivosObservados` | decimal(12,4) | True | False | — |
| 11 | `HuellaSha256` | char(32) | True | False | — |
| 12 | `Evaluacion` | nvarchar(20) | False | False | — |
| 13 | `Detalle` | nvarchar(1000) | True | False | — |
| 14 | `SeguimientoID` | bigint | True | False | — |

### `Remapeo_Lotes`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `LoteID` | int | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `Estado` | varchar(10) | False | False | `('Abierto')` |
| 4 | `Politica` | varchar(5) | False | False | `('False')` |
| 5 | `Alcance` | nvarchar(100) | True | False | — |
| 6 | `Huella` | varchar(32) | True | False | — |
| 7 | `IniciadoPor` | nvarchar(150) | True | False | — |
| 8 | `IniciadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 9 | `CerradoEl` | datetime2 | True | False | — |
| 10 | `RowVersion` | timestamp | False | False | — |

### `Solicitud_Asignaciones_Temp`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `TempAsignacionID` | int | False | True | — |
| 2 | `LoteID` | int | False | False | — |
| 3 | `VacationID` | int | False | False | — |
| 4 | `TempMovimientoID` | int | False | False | — |
| 5 | `Bolsa` | varchar(15) | False | False | — |
| 6 | `Periodo` | nvarchar(20) | True | False | — |
| 7 | `Dias` | decimal(12,4) | False | False | — |
| 8 | `Politica` | varchar(5) | True | False | — |
| 9 | `EstadoTemp` | varchar(10) | False | False | `('Borrador')` |
| 10 | `CreatedAt` | datetime2 | False | False | `(sysutcdatetime())` |
| 11 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 12 | `EarningPeriodId` | nvarchar(40) | True | False | — |

### `Convenios_Acumulacion_Temp`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `TempConvenioID` | int | False | True | — |
| 2 | `LoteID` | int | False | False | — |
| 3 | `EmployeeID` | int | False | False | — |
| 4 | `PeriodoAcumulado` | nvarchar(20) | False | False | — |
| 5 | `DiasAcumulados` | decimal(10,2) | False | False | — |
| 6 | `FechaDocumento` | date | False | False | — |
| 7 | `NumeroDocumentoLegal` | nvarchar(50) | True | False | — |
| 8 | `Estado` | varchar(10) | False | False | `('Activo')` |
| 9 | `DocumentoSubidoBuk` | bit | False | False | `((0))` |
| 10 | `DocumentoFirmado` | bit | False | False | `((0))` |
| 11 | `TempMovimientoID` | int | True | False | — |
| 12 | `MovimientoOficialID` | int | True | False | — |
| 13 | `EstadoTemp` | varchar(10) | False | False | `('Borrador')` |
| 14 | `CreatedAt` | datetime2 | False | False | `(sysutcdatetime())` |
| 15 | `VinculoLaboralId` | nvarchar(80) | True | False | — |

### `Acuerdos_Compra_Temp`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `TempAcuerdoID` | int | False | True | — |
| 2 | `LoteID` | int | False | False | — |
| 3 | `EmployeeID` | int | False | False | — |
| 4 | `PeriodoComprado` | nvarchar(20) | False | False | — |
| 5 | `DiasComprados` | decimal(10,2) | False | False | — |
| 6 | `MontoPagado` | decimal(18,2) | True | False | — |
| 7 | `FechaDocumento` | date | False | False | — |
| 8 | `NumeroDocumentoLegal` | nvarchar(50) | True | False | — |
| 9 | `Estado` | varchar(10) | False | False | `('Aprobado')` |
| 10 | `DocumentoSubidoBuk` | bit | False | False | `((0))` |
| 11 | `DocumentoFirmado` | bit | False | False | `((0))` |
| 12 | `TempMovimientoID` | int | True | False | — |
| 13 | `MovimientoOficialID` | int | True | False | — |
| 14 | `EstadoTemp` | varchar(10) | False | False | `('Borrador')` |
| 15 | `CreatedAt` | datetime2 | False | False | `(sysutcdatetime())` |

### `Vacaciones_Cierres`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `CierreID` | int | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `EmpleadoPeriodoID` | int | True | False | — |
| 4 | `VinculoLaboralId` | nvarchar(80) | True | False | — |
| 5 | `EarningPeriodId` | nvarchar(40) | True | False | — |
| 6 | `Periodo` | nvarchar(20) | True | False | — |
| 7 | `FechaCorte` | date | False | False | — |
| 8 | `DiasDevengados` | decimal(12,4) | False | False | `((0))` |
| 9 | `DiasGozados` | decimal(12,4) | False | False | `((0))` |
| 10 | `DerechosReconocidos` | decimal(12,4) | False | False | `((0))` |
| 11 | `DiasCompensados` | decimal(12,4) | False | False | `((0))` |
| 12 | `SaldoCierre` | decimal(12,4) | False | False | `((0))` |
| 13 | `MovimientoID` | int | True | False | — |
| 14 | `CerradoPor` | nvarchar(150) | True | False | — |
| 15 | `CerradoEl` | datetime2 | False | False | `(sysutcdatetime())` |

### `Vacaciones_ApiBuk`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `ApiPeriodoID` | int | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `VacationDefinitionID` | int | True | False | — |
| 4 | `PeriodStartDate` | date | False | False | — |
| 5 | `PeriodEndDate` | date | True | False | — |
| 6 | `EarnedDays` | decimal(12,4) | False | False | — |
| 7 | `IsProportional` | bit | False | False | `((0))` |
| 8 | `EarnedAt` | date | True | False | — |
| 9 | `Compensated` | bit | False | False | `((0))` |
| 10 | `ExpirationDate` | date | True | False | — |
| 11 | `SincronizadoEl` | datetime2 | False | False | `(sysutcdatetime())` |

### `Vacaciones_Fraccionamiento_Politica`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `EmployeeID` | int | False | False | — |
| 2 | `VinculoLaboralId` | nvarchar(80) | False | False | — |
| 3 | `EarningPeriodId` | nvarchar(40) | False | False | — |
| 4 | `Politica` | nvarchar(30) | False | False | — |
| 5 | `PoliticaVersion` | nvarchar(20) | False | False | — |
| 6 | `DerechoEspecial` | decimal(10,4) | True | False | — |
| 7 | `AdoptadaEl` | datetime2 | False | False | — |
| 8 | `Motivo` | nvarchar(500) | False | False | — |
| 9 | `Origen` | nvarchar(30) | False | False | — |
| 10 | `ResponsableEmployeeID` | int | True | False | — |
| 11 | `ResponsableEmail` | nvarchar(150) | True | False | — |
| 12 | `CreadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 13 | `ModificadoEl` | datetime2 | True | False | — |
| 14 | `ModificadoPorEmployeeID` | int | True | False | — |
| 15 | `ModificadoPorEmail` | nvarchar(150) | True | False | — |
| 16 | `RowVersion` | timestamp | False | False | — |
| 17 | `SysStartTime` | datetime2 | False | False | `(sysutcdatetime())` |
| 18 | `SysEndTime` | datetime2 | False | False | `('9999-12-31 23:59:59.9999999')` |

### `Vacaciones_Fraccionamiento_Atribucion`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `AtribucionID` | bigint | False | True | — |
| 2 | `EmployeeID` | int | False | False | — |
| 3 | `VinculoLaboralId` | nvarchar(80) | False | False | — |
| 4 | `EarningPeriodId` | nvarchar(40) | False | False | — |
| 5 | `OrigenTipo` | nvarchar(20) | False | False | — |
| 6 | `OrigenID` | int | False | False | — |
| 7 | `Bloque` | nvarchar(20) | False | False | — |
| 8 | `Dias` | decimal(10,4) | False | False | — |
| 9 | `Atribucion` | nvarchar(20) | False | False | — |
| 10 | `EvidenciaJson` | nvarchar(max) | True | False | — |
| 11 | `CreadoEl` | datetime2 | False | False | `(sysutcdatetime())` |
| 12 | `CreadoPorEmployeeID` | int | True | False | — |
| 13 | `CreadoPorEmail` | nvarchar(150) | True | False | — |
| 14 | `ModificadoEl` | datetime2 | True | False | — |
| 15 | `ModificadoPorEmployeeID` | int | True | False | — |
| 16 | `ModificadoPorEmail` | nvarchar(150) | True | False | — |
| 17 | `RowVersion` | timestamp | False | False | — |
| 18 | `SysStartTime` | datetime2 | False | False | `(sysutcdatetime())` |
| 19 | `SysEndTime` | datetime2 | False | False | `('9999-12-31 23:59:59.9999999')` |

### `Remuneraciones_Historico_Auditoria`

| # | Columna | Tipo | Nulable | Identidad | Default |
|---:|---|---|---|---|---|
| 1 | `Id` | int | False | True | — |
| 2 | `Accion` | varchar(20) | False | False | — |
| 3 | `Actor` | varchar(75) | False | False | — |
| 4 | `Tipo` | varchar(10) | False | False | — |
| 5 | `SourceRecordKey` | nvarchar(200) | False | False | — |
| 6 | `EmployeeID` | int | False | False | — |
| 7 | `Periodo` | varchar(10) | False | False | — |
| 8 | `Dias` | decimal(10,2) | False | False | — |
| 9 | `MovimientoID` | int | True | False | — |
| 10 | `Detalle` | varchar(1000) | True | False | — |
| 11 | `Fecha` | datetime2 | False | False | — |

## 4. Dependencias SQL declaradas

- **Vista:** `dbo.vw_Solicitudes_Vacaciones_Limpio` depende de `Solicitudes_Vacaciones` y `Empleados`.
- **Procedimientos/triggers/funciones de usuario:** ninguno.
- **Dependencias de módulos SQL sobre tablas candidatas:** ninguna.
- **Restricciones no confiables:** `FK_Empleados_BossMap` (`is_not_trusted = 1`, `is_disabled = 0`). No hay FKs deshabilitadas. No hay CHECK deshabilitados ni no confiables.
- **Huérfanos verificados:** 0 en `LedgerFinal`, `Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_Consolidacion_*`, `Vacaciones_Cierres`, `Vacaciones_LedgerFinal_Temp`.

## 5. Notas de datos relevantes

- `EmpleadoPeriodos` tiene solo **1 fila** en producción; los lectores oficiales resuelven vínculos con `Vacaciones_LaborLinkResolver` a partir de `Empleados`/períodos. No forma parte de esta limpieza; validar con negocio antes de tocarlo.
- `Vacaciones_LedgerFinal`: 2,290 filas vigentes, 955 colaboradores, 955 vínculos; 0 duplicados vigentes por `(EmployeeID, Periodo, Tipo)`; `Periodo = EarningPeriodId` en el 100% de las filas; saldo vigente total **17,120.3323**.
- `Vacaciones_Movimientos`: 15,380 filas (14,374 vigentes / 1,006 anuladas); 14 filas vigentes sin `PostingKey` y 9 vigentes sin `SourceSystem` (evidencia legacy); 904 filas sin `EarningPeriodId` (con `Periodo` no vacío); 604 filas vigentes con `Periodo <> EarningPeriodId`.
- `Vacaciones_Consolidacion_Evidencia`: 584 filas; `Vacaciones_Consolidacion_Seguimiento`: 67 filas (26 `Validated`, 35 `PendingEvidence`, 6 `EvidenceConflict`); job `vacation-consolidation` (EndpointID 11) activo por cron/manual.
- `Vacaciones_LedgerFinal_Historico` (4,252) y `Vacaciones_Apertura_Reemplazos_Historico` (5,099) coinciden con sus copias en `Backup_Corte20261214_*`; no tienen referencias en `src/`.
- `Remapeo_Lotes` (2,647): 846 `Descartado`, 846 `Promovido` (apertura 846/847) y 955 `Validado` (`Corte20261214`). Las tablas `*_Temp` contienen las fotos de apertura 846/847 y la foto post-corte 2026-12-14.
- `Cargos` tiene 432 filas reales (no 1,296: la vista de particiones sobrecontaba por allocation units en el inventario inicial).

