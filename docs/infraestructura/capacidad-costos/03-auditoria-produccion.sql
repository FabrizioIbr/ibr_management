/* =====================================================================================
   03 · AUDITORÍA DE CAPACIDAD EN PRODUCCIÓN  ·  Ibr.Management
   -------------------------------------------------------------------------------------
   PROPÓSITO : recopilar evidencia real de filas, almacenamiento, índices, crecimiento
               mensual y distribución por módulo para construir la proyección de costos.
   MOTOR     : Azure SQL Database (compatible con SQL Server 2016+).
   SEGURIDAD : 100% SOLO LECTURA. No crea, altera ni borra objetos ni datos.
               Solo usa SELECT sobre catálogos/DMV y funciones de metadatos.
   EJECUCIÓN : manual, por secciones o completo. Cada sección devuelve su propio resultset.
   NOTA      : usar una ventana de baja actividad; algunas DMV (fragmentación) son costosas.
   ===================================================================================== */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;   -- lectura sucia: no bloquea a la app

/* =====================================================================================
   SECCIÓN 0 · CONTEXTO DE LA BASE
   ===================================================================================== */
PRINT '=== 0. Contexto de la base ===';
SELECT
    DB_NAME()                              AS base_datos,
    SUSER_SNAME()                          AS login_ejecutor,
    @@VERSION                              AS version_motor,
    (SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()) AS compatibility_level,
    SYSUTCDATETIME()                       AS utc_consulta,
    SYSDATETIMEOFFSET()                    AS hora_local_servidor;

-- Service objective / edición (Azure SQL). Si falla en un motor no Azure, ignorar esta fila.
SELECT
    database_name,
    edition,
    service_objective,
    elastic_pool_name,
    max_size_bytes / 1073741824.0 AS max_size_gb
FROM sys.database_service_objectives;

-- Límites y consumo del gobierno de recursos (Azure SQL). Puede no existir en otros motores.
SELECT *
FROM sys.dm_user_db_resource_governance;

/* =====================================================================================
   SECCIÓN 1 · ARCHIVOS Y ESPACIO ASIGNADO
   ===================================================================================== */
PRINT '=== 1. Archivos de la base ===';
SELECT
    name,
    type_desc,
    physical_name,
    CAST(size * 8.0 / 1024 AS decimal(18,2)) AS size_mb,
    CAST(FILEPROPERTY(name, 'SpaceUsed') * 8.0 / 1024 AS decimal(18,2)) AS space_used_mb,
    max_size,
    growth,
    is_percent_growth
FROM sys.database_files
ORDER BY type_desc, name;

/* =====================================================================================
   SECCIÓN 2 · FILAS Y ALMACENAMIENTO POR TABLA
   reserved = total asignado (datos + índices + LOB); used = páginas efectivamente usadas
   ===================================================================================== */
PRINT '=== 2. Filas y almacenamiento por tabla ===';
WITH filas AS (
    SELECT
        p.object_id,
        SUM(p.rows) AS row_count
    FROM sys.partitions p
    WHERE p.index_id IN (0, 1)             -- heap o clúster: una fila por registro real
    GROUP BY p.object_id
),
espacio AS (
    SELECT
        p.object_id,
        SUM(a.total_pages) AS total_pages,
        SUM(a.used_pages)  AS used_pages,
        SUM(a.data_pages)  AS data_pages
    FROM sys.partitions p
    JOIN sys.allocation_units a ON a.container_id = p.partition_id
    GROUP BY p.object_id
)
SELECT
    s.name                                   AS tabla,
    f.row_count                              AS filas,
    CAST(e.total_pages * 8.0 / 1024 AS decimal(18,2)) AS reservado_mb,
    CAST(e.used_pages  * 8.0 / 1024 AS decimal(18,2)) AS usado_mb,
    CAST(e.data_pages  * 8.0 / 1024 AS decimal(18,2)) AS datos_mb,
    CAST((e.used_pages - e.data_pages) * 8.0 / 1024 AS decimal(18,2)) AS indices_mb,
    CASE WHEN f.row_count > 0
         THEN CAST(e.used_pages * 8192.0 / f.row_count AS decimal(18,2))
         ELSE NULL END                       AS bytes_promedio_por_fila
FROM sys.tables s
LEFT JOIN filas  f ON f.object_id = s.object_id
LEFT JOIN espacio e ON e.object_id = s.object_id
WHERE s.is_ms_shipped = 0
ORDER BY e.used_pages DESC;

/* =====================================================================================
   SECCIÓN 3 · TAMAÑO DE ÍNDICES POR TABLA
   ===================================================================================== */
PRINT '=== 3. Tamaño de índices ===';
SELECT
    OBJECT_NAME(p.object_id)                 AS tabla,
    i.name                                   AS indice,
    i.type_desc                              AS tipo,
    p.partition_number,
    p.row_count                              AS filas_indice,
    CAST(p.reserved_page_count * 8.0 / 1024 AS decimal(18,2)) AS reservado_mb,
    CAST(p.used_page_count     * 8.0 / 1024 AS decimal(18,2)) AS usado_mb
FROM sys.dm_db_partition_stats p
JOIN sys.indexes i
    ON i.object_id = p.object_id AND i.index_id = p.index_id
WHERE OBJECTPROPERTY(p.object_id, 'IsUserTable') = 1
ORDER BY p.used_page_count DESC;

/* =====================================================================================
   SECCIÓN 4 · PESO EFECTIVO POR REGISTRO (tabla completa e índices)
   ===================================================================================== */
PRINT '=== 4. Peso efectivo por registro ===';
WITH base AS (
    SELECT
        p.object_id,
        SUM(p.rows) AS row_count,
        SUM(p.used_page_count) AS used_pages
    FROM sys.dm_db_partition_stats p
    WHERE p.index_id IN (0, 1)
    GROUP BY p.object_id
),
total AS (
    SELECT
        p.object_id,
        SUM(p.used_page_count) AS total_used_pages
    FROM sys.dm_db_partition_stats p
    GROUP BY p.object_id
)
SELECT
    s.name AS tabla,
    b.row_count AS filas,
    CAST(b.used_pages * 8192.0 / NULLIF(b.row_count,0) AS decimal(18,2)) AS bytes_fila_datos,
    CAST(t.total_used_pages * 8192.0 / NULLIF(b.row_count,0) AS decimal(18,2)) AS bytes_fila_con_indices,
    CAST(b.used_pages * 8.0 / 1024 AS decimal(18,2)) AS datos_mb,
    CAST(t.total_used_pages * 8.0 / 1024 AS decimal(18,2)) AS total_mb
FROM sys.tables s
LEFT JOIN base  b ON b.object_id = s.object_id
LEFT JOIN total t ON t.object_id = s.object_id
WHERE s.is_ms_shipped = 0
ORDER BY t.total_used_pages DESC;

/* =====================================================================================
   SECCIÓN 5 · CRECIMIENTO HISTÓRICO MENSUAL
   Cada bloque mide altas por mes usando la columna de fecha de creación/registro.
   Si una tabla no existe, el bloque no devuelve resultset.
   NOTA: para tablas enormes, añadir un rango (p. ej. >= '2024-01-01').
   ===================================================================================== */
PRINT '=== 5. Crecimiento histórico mensual ===';

IF OBJECT_ID(N'dbo.Vacaciones_Movimientos') IS NOT NULL
SELECT N'Vacaciones_Movimientos' AS tabla,
       YEAR(CreadoEl) AS anio, MONTH(CreadoEl) AS mes, COUNT(*) AS filas
FROM dbo.Vacaciones_Movimientos
GROUP BY YEAR(CreadoEl), MONTH(CreadoEl)
ORDER BY anio, mes;

IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') IS NOT NULL
SELECT N'Vacaciones_LedgerFinal', YEAR(CalculadoEl), MONTH(CalculadoEl), COUNT(*)
FROM dbo.Vacaciones_LedgerFinal
GROUP BY YEAR(CalculadoEl), MONTH(CalculadoEl)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Solicitudes_Vacaciones') IS NOT NULL
SELECT N'Solicitudes_Vacaciones', YEAR(CreatedAt), MONTH(CreatedAt), COUNT(*)
FROM dbo.Solicitudes_Vacaciones
GROUP BY YEAR(CreatedAt), MONTH(CreatedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Planificacion_Vacaciones') IS NOT NULL
SELECT N'Planificacion_Vacaciones', YEAR(CreatedAt), MONTH(CreatedAt), COUNT(*)
FROM dbo.Planificacion_Vacaciones
GROUP BY YEAR(CreatedAt), MONTH(CreatedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Planificacion_Envios') IS NOT NULL
SELECT N'Planificacion_Envios', YEAR(FechaEnvio), MONTH(FechaEnvio), COUNT(*)
FROM dbo.Planificacion_Envios
GROUP BY YEAR(FechaEnvio), MONTH(FechaEnvio)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Notificaciones') IS NOT NULL
SELECT N'Vacaciones_Notificaciones', YEAR(CreatedAt), MONTH(CreatedAt), COUNT(*)
FROM dbo.Vacaciones_Notificaciones
GROUP BY YEAR(CreatedAt), MONTH(CreatedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Alertas') IS NOT NULL
SELECT N'Vacaciones_Alertas', YEAR(CreatedAt), MONTH(CreatedAt), COUNT(*)
FROM dbo.Vacaciones_Alertas
GROUP BY YEAR(CreatedAt), MONTH(CreatedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Alertas_Detalle') IS NOT NULL
SELECT N'Vacaciones_Alertas_Detalle', YEAR(CreatedAt), MONTH(CreatedAt), COUNT(*)
FROM dbo.Vacaciones_Alertas_Detalle
GROUP BY YEAR(CreatedAt), MONTH(CreatedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Indicadores_Snapshot_Mensual') IS NOT NULL
SELECT N'Indicadores_Snapshot_Mensual', YEAR(ActualizadoEn), MONTH(ActualizadoEn), COUNT(*)
FROM dbo.Indicadores_Snapshot_Mensual
GROUP BY YEAR(ActualizadoEn), MONTH(ActualizadoEn)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.IntegrationRuns') IS NOT NULL
SELECT N'IntegrationRuns', YEAR(StartedAt), MONTH(StartedAt), COUNT(*)
FROM dbo.IntegrationRuns
GROUP BY YEAR(StartedAt), MONTH(StartedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.IntegrationFlowRuns') IS NOT NULL
SELECT N'IntegrationFlowRuns', YEAR(StartedAt), MONTH(StartedAt), COUNT(*)
FROM dbo.IntegrationFlowRuns
GROUP BY YEAR(StartedAt), MONTH(StartedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.IntegrationFlowRunSteps') IS NOT NULL
SELECT N'IntegrationFlowRunSteps', YEAR(StartedAt), MONTH(StartedAt), COUNT(*)
FROM dbo.IntegrationFlowRunSteps
GROUP BY YEAR(StartedAt), MONTH(StartedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.SyncBukLog') IS NOT NULL
SELECT N'SyncBukLog', YEAR(StartedAt), MONTH(StartedAt), COUNT(*)
FROM dbo.SyncBukLog
GROUP BY YEAR(StartedAt), MONTH(StartedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.ZohoSyncLog') IS NOT NULL
SELECT N'ZohoSyncLog', YEAR(IniciadoEl), MONTH(IniciadoEl), COUNT(*)
FROM dbo.ZohoSyncLog
GROUP BY YEAR(IniciadoEl), MONTH(IniciadoEl)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Evidencia') IS NOT NULL
SELECT N'Vacaciones_Consolidacion_Evidencia', YEAR(ConsultadoEl), MONTH(ConsultadoEl), COUNT(*)
FROM dbo.Vacaciones_Consolidacion_Evidencia
GROUP BY YEAR(ConsultadoEl), MONTH(ConsultadoEl)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Seguimiento') IS NOT NULL
SELECT N'Vacaciones_Consolidacion_Seguimiento', YEAR(CreadoEl), MONTH(CreadoEl), COUNT(*)
FROM dbo.Vacaciones_Consolidacion_Seguimiento
GROUP BY YEAR(CreadoEl), MONTH(CreadoEl)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.CesadoProcesoHistorial') IS NOT NULL
SELECT N'CesadoProcesoHistorial', YEAR(FechaEvento), MONTH(FechaEvento), COUNT(*)
FROM dbo.CesadoProcesoHistorial
GROUP BY YEAR(FechaEvento), MONTH(FechaEvento)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.ZohoKardexHistorial') IS NOT NULL
SELECT N'ZohoKardexHistorial', YEAR(FechaEvento), MONTH(FechaEvento), COUNT(*)
FROM dbo.ZohoKardexHistorial
GROUP BY YEAR(FechaEvento), MONTH(FechaEvento)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.TrasladoActivosHistorial') IS NOT NULL
SELECT N'TrasladoActivosHistorial', YEAR(FechaEstado), MONTH(FechaEstado), COUNT(*)
FROM dbo.TrasladoActivosHistorial
GROUP BY YEAR(FechaEstado), MONTH(FechaEstado)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.PortalExternoConsultaLog') IS NOT NULL
SELECT N'PortalExternoConsultaLog', YEAR(FechaHora), MONTH(FechaHora), COUNT(*)
FROM dbo.PortalExternoConsultaLog
GROUP BY YEAR(FechaHora), MONTH(FechaHora)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Log_Impersonation') IS NOT NULL
SELECT N'Log_Impersonation', YEAR(StartedAt), MONTH(StartedAt), COUNT(*)
FROM dbo.Log_Impersonation
GROUP BY YEAR(StartedAt), MONTH(StartedAt)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Planificacion_Conciliacion_Log') IS NOT NULL
SELECT N'Planificacion_Conciliacion_Log', YEAR(Fecha), MONTH(Fecha), COUNT(*)
FROM dbo.Planificacion_Conciliacion_Log
GROUP BY YEAR(Fecha), MONTH(Fecha)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Remuneraciones_Historico_Auditoria') IS NOT NULL
SELECT N'Remuneraciones_Historico_Auditoria', YEAR(Fecha), MONTH(Fecha), COUNT(*)
FROM dbo.Remuneraciones_Historico_Auditoria
GROUP BY YEAR(Fecha), MONTH(Fecha)
ORDER BY 2, 3;

IF OBJECT_ID(N'dbo.Vacaciones_Fraccionamiento_Atribucion_Historial') IS NOT NULL
SELECT N'Vacaciones_Fraccionamiento_Atribucion_Historial', YEAR(SysStartTime), MONTH(SysStartTime), COUNT(*)
FROM dbo.Vacaciones_Fraccionamiento_Atribucion_Historial
GROUP BY YEAR(SysStartTime), MONTH(SysStartTime)
ORDER BY 2, 3;

/* =====================================================================================
   SECCIÓN 6 · DISTRIBUCIÓN DEL ALMACENAMIENTO POR MÓDULO
   Mapa tabla -> módulo -> categoría. Se cruza con el tamaño real de la Sección 2.
   ===================================================================================== */
PRINT '=== 6. Distribución por módulo ===';
WITH mapa(tabla, modulo, categoria) AS (
    SELECT * FROM (VALUES
        (N'Areas','Identidad y organización','MAESTRA'),
        (N'Cargos','Identidad y organización','MAESTRA'),
        (N'Cargos_Areas','Identidad y organización','MAESTRA'),
        (N'Companies','Identidad y organización','MAESTRA'),
        (N'Empleados','Identidad y organización','MAESTRA'),
        (N'Usuarios','Identidad y organización','MAESTRA'),
        (N'Usuarios_Roles','Identidad y organización','MAESTRA'),
        (N'Roles','Identidad y organización','MAESTRA'),
        (N'Permissions','Identidad y organización','MAESTRA'),
        (N'Portals','Identidad y organización','MAESTRA'),
        (N'PortalSections','Identidad y organización','MAESTRA'),
        (N'UserPortals','Identidad y organización','MAESTRA'),
        (N'Log_Impersonation','Seguridad y suplantación','AUDITORIA'),
        (N'Users','Identidad legacy','HISTORICA'),
        (N'UserRoles','Identidad legacy','HISTORICA'),
        (N'Positions','Identidad legacy','MAESTRA'),
        (N'IntegrationConnections','Integraciones','MAESTRA'),
        (N'IntegrationEndpoints','Integraciones','MAESTRA'),
        (N'IntegrationRuns','Integraciones','AUDITORIA'),
        (N'IntegrationSchedulerHeartbeat','Integraciones','AUDITORIA'),
        (N'IntegrationFlows','Integraciones','MAESTRA'),
        (N'IntegrationFlowSteps','Integraciones','MAESTRA'),
        (N'IntegrationFlowRuns','Integraciones','AUDITORIA'),
        (N'IntegrationFlowRunSteps','Integraciones','AUDITORIA'),
        (N'SyncBukLog','Integraciones','AUDITORIA'),
        (N'ZohoSyncEstado','Integraciones','MAESTRA'),
        (N'ZohoSyncLog','Integraciones','AUDITORIA'),
        (N'EmpleadoPeriodos','Organización laboral','TRANSACCIONAL'),
        (N'Vacaciones_Definitions','Organización laboral','MAESTRA'),
        (N'Solicitudes_Vacaciones','Solicitudes y planificación','TRANSACCIONAL'),
        (N'Planificacion_Vacaciones','Solicitudes y planificación','TRANSACCIONAL'),
        (N'Planificacion_Envios','Solicitudes y planificación','AUDITORIA'),
        (N'Planificacion_Envios_Detalle','Solicitudes y planificación','AUDITORIA'),
        (N'Planificacion_Conciliacion_Log','Solicitudes y planificación','AUDITORIA'),
        (N'Vacaciones_Movimientos','Libro vacacional v2','TRANSACCIONAL'),
        (N'Solicitud_Asignaciones','Libro vacacional v2','TRANSACCIONAL'),
        (N'Vacaciones_AsignacionBorrador','Libro vacacional v2','STAGING'),
        (N'Vacaciones_Cierres','Libro vacacional v2','HISTORICA'),
        (N'Vacaciones_Movimientos_Auditoria','Libro vacacional v2','AUDITORIA'),
        (N'Vacaciones_ReporteExcel','Cadena Excel / remuneraciones','HISTORICA'),
        (N'Vacaciones_ApiBuk','Cadena Excel / remuneraciones','TRANSACCIONAL'),
        (N'Vacaciones_LedgerFinal','Cadena Excel / remuneraciones','TRANSACCIONAL'),
        (N'Vacaciones_Conciliacion','Cadena Excel / remuneraciones','AUDITORIA'),
        (N'Convenios_Acumulacion','Cadena Excel / remuneraciones','TRANSACCIONAL'),
        (N'Acuerdos_Compra','Cadena Excel / remuneraciones','TRANSACCIONAL'),
        (N'Remuneraciones_Historico_Auditoria','Cadena Excel / remuneraciones','AUDITORIA'),
        (N'Vacaciones_Alertas','Alertas e indicadores','TRANSACCIONAL'),
        (N'Vacaciones_Alertas_Detalle','Alertas e indicadores','TRANSACCIONAL'),
        (N'Vacaciones_Notificaciones','Alertas e indicadores','AUDITORIA'),
        (N'Indicadores_Snapshot_Mensual','Alertas e indicadores','HISTORICA'),
        (N'Indicadores_PoliticaVencidos','Alertas e indicadores','MAESTRA'),
        (N'MPAV_Periodos','MPAV','TRANSACCIONAL'),
        (N'MPAV_Bloques','MPAV','TRANSACCIONAL'),
        (N'MPAV_Config','MPAV','MAESTRA'),
        (N'MPAV_Auditoria','MPAV','AUDITORIA'),
        (N'CesadoProceso','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'CesadoProcesoActivos','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'CesadoProcesoHistorial','Ceses / Zoho / portal externo','AUDITORIA'),
        (N'TrasladoActivos','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'TrasladoActivosHistorial','Ceses / Zoho / portal externo','AUDITORIA'),
        (N'PortalExternoAcceso','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'PortalExternoConsultaLog','Ceses / Zoho / portal externo','AUDITORIA'),
        (N'ZohoKardex','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'ZohoKardexDetalle','Ceses / Zoho / portal externo','TRANSACCIONAL'),
        (N'ZohoKardexHistorial','Ceses / Zoho / portal externo','AUDITORIA'),
        (N'Vacaciones_Consolidacion_Seguimiento','Consolidación / fraccionamiento','TRANSACCIONAL'),
        (N'Vacaciones_Consolidacion_Evidencia','Consolidación / fraccionamiento','AUDITORIA'),
        (N'Vacaciones_Fraccionamiento_Politica','Consolidación / fraccionamiento','MAESTRA'),
        (N'Vacaciones_Fraccionamiento_Politica_Historial','Consolidación / fraccionamiento','HISTORICA'),
        (N'Vacaciones_Fraccionamiento_Atribucion','Consolidación / fraccionamiento','TRANSACCIONAL'),
        (N'Vacaciones_Fraccionamiento_Atribucion_Historial','Consolidación / fraccionamiento','HISTORICA'),
        (N'Vacaciones_Apertura_Reemplazos','Archivo / apertura','HISTORICA'),
        (N'Vacaciones_LedgerFinal_Historico','Archivo / apertura','HISTORICA'),
        (N'Vacaciones_Apertura_Reemplazos_Historico','Archivo / apertura','HISTORICA'),
        (N'Remapeo_Lotes','Staging / remapeo','STAGING'),
        (N'Vacaciones_Movimientos_Temp','Staging / remapeo','STAGING'),
        (N'Solicitud_Asignaciones_Temp','Staging / remapeo','STAGING'),
        (N'Convenios_Acumulacion_Temp','Staging / remapeo','STAGING'),
        (N'Acuerdos_Compra_Temp','Staging / remapeo','STAGING'),
        (N'Vacaciones_LedgerFinal_Temp','Staging / remapeo','STAGING'),
        (N'Vacaciones_StgLote','Staging / remapeo','STAGING'),
        (N'Vacaciones_StgReporteExcel','Staging / remapeo','STAGING'),
        (N'Vacaciones_StgMapeoSolicitudes','Staging / remapeo','STAGING'),
        (N'Vacaciones_EstadoEmpleado','Staging / remapeo','STAGING'),
        (N'Vacaciones_Periodos_Bak_20261114','Respaldos','RESPALDO'),
        (N'Empleados_Historico_Backup_20261127','Respaldos','RESPALDO'),
        (N'Portal_Notificaciones','Externas / preparadas','MAESTRA'),
        (N'Notificaciones_Log','Externas / preparadas','AUDITORIA'),
        (N'Vacaciones_Periodos','Obsoletas (no existen)','OBSOLETA'),
        (N'Vacaciones_MasterSnapshot','Obsoletas (no existen)','OBSOLETA'),
        (N'Vacaciones_MasterState','Obsoletas (no existen)','OBSOLETA'),
        (N'Auditoria_Discrepancias','Obsoletas (no existen)','OBSOLETA')
    ) v(tabla, modulo, categoria)
),
tam AS (
    SELECT
        s.name AS tabla,
        f.row_count,
        SUM(a.used_pages) AS used_pages
    FROM sys.tables s
    LEFT JOIN sys.partitions p ON p.object_id = s.object_id AND p.index_id IN (0,1)
    LEFT JOIN sys.allocation_units a ON a.container_id = p.partition_id
    LEFT JOIN (SELECT object_id, SUM(rows) row_count FROM sys.partitions
               WHERE index_id IN (0,1) GROUP BY object_id) f ON f.object_id = s.object_id
    WHERE s.is_ms_shipped = 0
    GROUP BY s.name, f.row_count
)
SELECT
    m.modulo,
    COUNT(t.tabla)                                   AS tablas_con_datos,
    SUM(ISNULL(t.row_count,0))                       AS filas_totales,
    CAST(SUM(ISNULL(t.used_pages,0)) * 8.0 / 1024 AS decimal(18,2)) AS usado_mb
FROM mapa m
LEFT JOIN tam t ON t.tabla = m.tabla
GROUP BY m.modulo
ORDER BY usado_mb DESC;

/* =====================================================================================
   SECCIÓN 7 · VOLUMEN POR CATEGORÍA (históricos, auditorías, snapshots, staging)
   ===================================================================================== */
PRINT '=== 7. Volumen por categoría ===';
WITH mapa(tabla, categoria) AS (
    SELECT * FROM (VALUES
        (N'Areas','MAESTRA'),(N'Cargos','MAESTRA'),(N'Cargos_Areas','MAESTRA'),
        (N'Companies','MAESTRA'),(N'Empleados','MAESTRA'),(N'Usuarios','MAESTRA'),
        (N'Usuarios_Roles','MAESTRA'),(N'Roles','MAESTRA'),(N'Permissions','MAESTRA'),
        (N'Portals','MAESTRA'),(N'PortalSections','MAESTRA'),(N'UserPortals','MAESTRA'),
        (N'Log_Impersonation','AUDITORIA'),(N'Users','HISTORICA'),(N'UserRoles','HISTORICA'),
        (N'Positions','MAESTRA'),(N'IntegrationConnections','MAESTRA'),(N'IntegrationEndpoints','MAESTRA'),
        (N'IntegrationRuns','AUDITORIA'),(N'IntegrationSchedulerHeartbeat','AUDITORIA'),
        (N'IntegrationFlows','MAESTRA'),(N'IntegrationFlowSteps','MAESTRA'),
        (N'IntegrationFlowRuns','AUDITORIA'),(N'IntegrationFlowRunSteps','AUDITORIA'),
        (N'SyncBukLog','AUDITORIA'),(N'ZohoSyncEstado','MAESTRA'),(N'ZohoSyncLog','AUDITORIA'),
        (N'EmpleadoPeriodos','TRANSACCIONAL'),(N'Vacaciones_Definitions','MAESTRA'),
        (N'Solicitudes_Vacaciones','TRANSACCIONAL'),(N'Planificacion_Vacaciones','TRANSACCIONAL'),
        (N'Planificacion_Envios','AUDITORIA'),(N'Planificacion_Envios_Detalle','AUDITORIA'),
        (N'Planificacion_Conciliacion_Log','AUDITORIA'),(N'Vacaciones_Movimientos','TRANSACCIONAL'),
        (N'Solicitud_Asignaciones','TRANSACCIONAL'),(N'Vacaciones_AsignacionBorrador','STAGING'),
        (N'Vacaciones_Cierres','HISTORICA'),(N'Vacaciones_Movimientos_Auditoria','AUDITORIA'),
        (N'Vacaciones_ReporteExcel','HISTORICA'),(N'Vacaciones_ApiBuk','TRANSACCIONAL'),
        (N'Vacaciones_LedgerFinal','TRANSACCIONAL'),(N'Vacaciones_Conciliacion','AUDITORIA'),
        (N'Convenios_Acumulacion','TRANSACCIONAL'),(N'Acuerdos_Compra','TRANSACCIONAL'),
        (N'Remuneraciones_Historico_Auditoria','AUDITORIA'),(N'Vacaciones_Alertas','TRANSACCIONAL'),
        (N'Vacaciones_Alertas_Detalle','TRANSACCIONAL'),(N'Vacaciones_Notificaciones','AUDITORIA'),
        (N'Indicadores_Snapshot_Mensual','HISTORICA'),(N'Indicadores_PoliticaVencidos','MAESTRA'),
        (N'MPAV_Periodos','TRANSACCIONAL'),(N'MPAV_Bloques','TRANSACCIONAL'),
        (N'MPAV_Config','MAESTRA'),(N'MPAV_Auditoria','AUDITORIA'),
        (N'CesadoProceso','TRANSACCIONAL'),(N'CesadoProcesoActivos','TRANSACCIONAL'),
        (N'CesadoProcesoHistorial','AUDITORIA'),(N'TrasladoActivos','TRANSACCIONAL'),
        (N'TrasladoActivosHistorial','AUDITORIA'),(N'PortalExternoAcceso','TRANSACCIONAL'),
        (N'PortalExternoConsultaLog','AUDITORIA'),(N'ZohoKardex','TRANSACCIONAL'),
        (N'ZohoKardexDetalle','TRANSACCIONAL'),(N'ZohoKardexHistorial','AUDITORIA'),
        (N'Vacaciones_Consolidacion_Seguimiento','TRANSACCIONAL'),
        (N'Vacaciones_Consolidacion_Evidencia','AUDITORIA'),
        (N'Vacaciones_Fraccionamiento_Politica','MAESTRA'),
        (N'Vacaciones_Fraccionamiento_Politica_Historial','HISTORICA'),
        (N'Vacaciones_Fraccionamiento_Atribucion','TRANSACCIONAL'),
        (N'Vacaciones_Fraccionamiento_Atribucion_Historial','HISTORICA'),
        (N'Vacaciones_Apertura_Reemplazos','HISTORICA'),
        (N'Vacaciones_LedgerFinal_Historico','HISTORICA'),
        (N'Vacaciones_Apertura_Reemplazos_Historico','HISTORICA'),
        (N'Remapeo_Lotes','STAGING'),(N'Vacaciones_Movimientos_Temp','STAGING'),
        (N'Solicitud_Asignaciones_Temp','STAGING'),(N'Convenios_Acumulacion_Temp','STAGING'),
        (N'Acuerdos_Compra_Temp','STAGING'),(N'Vacaciones_LedgerFinal_Temp','STAGING'),
        (N'Vacaciones_StgLote','STAGING'),(N'Vacaciones_StgReporteExcel','STAGING'),
        (N'Vacaciones_StgMapeoSolicitudes','STAGING'),(N'Vacaciones_EstadoEmpleado','STAGING'),
        (N'Vacaciones_Periodos_Bak_20261114','RESPALDO'),
        (N'Empleados_Historico_Backup_20261127','RESPALDO'),
        (N'Portal_Notificaciones','MAESTRA'),(N'Notificaciones_Log','AUDITORIA'),
        (N'Vacaciones_Periodos','OBSOLETA'),(N'Vacaciones_MasterSnapshot','OBSOLETA'),
        (N'Vacaciones_MasterState','OBSOLETA'),(N'Auditoria_Discrepancias','OBSOLETA')
    ) v(tabla, categoria)
),
tam AS (
    SELECT s.name AS tabla,
           (SELECT SUM(rows) FROM sys.partitions WHERE object_id = s.object_id AND index_id IN (0,1)) AS row_count,
           (SELECT SUM(a.used_pages) FROM sys.partitions p
            JOIN sys.allocation_units a ON a.container_id = p.partition_id
            WHERE p.object_id = s.object_id) AS used_pages
    FROM sys.tables s
    WHERE s.is_ms_shipped = 0
)
SELECT
    m.categoria,
    COUNT(t.tabla) AS tablas_con_datos,
    SUM(ISNULL(t.row_count,0)) AS filas_totales,
    CAST(SUM(ISNULL(t.used_pages,0)) * 8.0 / 1024 AS decimal(18,2)) AS usado_mb
FROM mapa m
LEFT JOIN tam t ON t.tabla = m.tabla
GROUP BY m.categoria
ORDER BY usado_mb DESC;

/* =====================================================================================
   SECCIÓN 8 · TOP 25 TABLAS POR TAMAÑO
   ===================================================================================== */
PRINT '=== 8. Top 25 tablas por tamaño ===';
WITH tam AS (
    SELECT s.name AS tabla,
           (SELECT SUM(rows) FROM sys.partitions WHERE object_id = s.object_id AND index_id IN (0,1)) AS row_count,
           (SELECT SUM(a.used_pages) FROM sys.partitions p
            JOIN sys.allocation_units a ON a.container_id = p.partition_id
            WHERE p.object_id = s.object_id) AS used_pages
    FROM sys.tables s
    WHERE s.is_ms_shipped = 0
)
SELECT TOP (25)
    tabla, row_count AS filas,
    CAST(used_pages * 8.0 / 1024 AS decimal(18,2)) AS usado_mb
FROM tam
ORDER BY used_pages DESC;

/* =====================================================================================
   SECCIÓN 9 · COLUMNAS DE PESO VARIABLE (JSON / HTML / MAX / BINARIOS)
   ===================================================================================== */
PRINT '=== 9. Columnas nvarchar(max) / varbinary(max) ===';
SELECT
    OBJECT_SCHEMA_NAME(c.object_id) AS esquema,
    OBJECT_NAME(c.object_id)         AS tabla,
    c.name                           AS columna,
    t.name                           AS tipo,
    c.max_length,
    c.is_nullable
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE OBJECTPROPERTY(c.object_id, 'IsUserTable') = 1
  AND c.max_length = -1                     -- (max)
ORDER BY tabla, columna;

/* Peso real de una columna concreta (opcional; editar el nombre de tabla/columna):
   SELECT COUNT(*) AS filas,
          AVG(CAST(DATALENGTH(CuerpoHtml) AS bigint))            AS bytes_promedio,
          MAX(DATALENGTH(CuerpoHtml))                            AS bytes_maximo,
          SUM(CAST(DATALENGTH(CuerpoHtml) AS bigint))/1048576.0  AS mb_totales
   FROM dbo.Planificacion_Envios;
*/

/* =====================================================================================
   SECCIÓN 10 · USO Y SALUD DE ÍNDICES
   ===================================================================================== */
PRINT '=== 10. Uso de índices (se reinicia con el servicio) ===';
SELECT
    OBJECT_NAME(s.object_id) AS tabla,
    i.name                   AS indice,
    i.type_desc              AS tipo,
    s.user_seeks, s.user_scans, s.user_lookups, s.user_updates,
    s.last_user_seek, s.last_user_scan, s.last_user_update
FROM sys.dm_db_index_usage_stats s
JOIN sys.indexes i ON i.object_id = s.object_id AND i.index_id = s.index_id
WHERE s.database_id = DB_ID()
  AND OBJECTPROPERTY(s.object_id, 'IsUserTable') = 1
ORDER BY (s.user_seeks + s.user_scans + s.user_lookups) ASC, s.user_updates DESC;

/* Fragmentación (costosa; ejecutar en ventana de baja actividad). LIMITADO a tablas > 1000 filas. */
PRINT '=== 10b. Fragmentación (SAMPLED) ===';
SELECT
    OBJECT_NAME(ps.object_id) AS tabla,
    i.name                    AS indice,
    ps.index_type_desc,
    ps.avg_fragmentation_in_percent,
    ps.page_count
FROM sys.dm_db_index_physical_stats(DB_ID(), NULL, NULL, NULL, 'SAMPLED') ps
JOIN sys.indexes i ON i.object_id = ps.object_id AND i.index_id = ps.index_id
WHERE ps.page_count > 128
  AND OBJECTPROPERTY(ps.object_id, 'IsUserTable') = 1
ORDER BY ps.avg_fragmentation_in_percent DESC;

/* =====================================================================================
   SECCIÓN 11 · CONEXIONES Y ACTIVIDAD ACTUAL
   Útil para explicar la no-pausa de Azure SQL Serverless.
   ===================================================================================== */
PRINT '=== 11. Conexiones y sesiones actuales ===';
SELECT
    DB_NAME(database_id) AS base_datos,
    COUNT(*) AS sesiones,
    SUM(CASE WHEN status = 'sleeping' THEN 1 ELSE 0 END) AS dormidas,
    SUM(CASE WHEN status = 'running'  THEN 1 ELSE 0 END) AS ejecutando
FROM sys.dm_exec_sessions
WHERE is_user_process = 1
GROUP BY database_id;

SELECT
    s.session_id,
    s.login_name,
    s.status,
    s.program_name,
    s.host_name,
    s.last_request_start_time,
    s.last_request_end_time,
    r.status AS request_status,
    r.command,
    r.wait_type,
    r.wait_time
FROM sys.dm_exec_sessions s
LEFT JOIN sys.dm_exec_requests r ON r.session_id = s.session_id
WHERE s.is_user_process = 1
ORDER BY s.last_request_end_time DESC;

/* =====================================================================================
   SECCIÓN 12 · MÉTRICAS DE RECURSOS (Azure SQL)
   ===================================================================================== */
PRINT '=== 12a. dm_db_resource_stats (última hora, 15 s) ===';
SELECT TOP (240)
    end_time,
    avg_cpu_percent,
    avg_data_io_percent,
    avg_log_write_percent,
    avg_memory_usage_percent,
    max_worker_percent,
    max_session_percent,
    dtu_limit,
    storage_in_use_mb
FROM sys.dm_db_resource_stats
ORDER BY end_time DESC;

/* 12b. sys.resource_stats (5 min, ~14 días). En Azure SQL Database esta vista vive en master;
       si se ejecuta aquí y falla, cambiarse a master o usar Azure Monitor (ver 05-metricas). */
PRINT '=== 12b. sys.resource_stats (histórico 14 días) ===';
SELECT TOP (500)
    database_name,
    start_time,
    end_time,
    avg_cpu_percent,
    avg_data_io_percent,
    avg_log_write_percent,
    avg_memory_usage_percent,
    max_worker_percent,
    max_session_percent,
    dtu_limit,
    storage_in_use_mb
FROM sys.resource_stats
WHERE database_name = DB_NAME()
ORDER BY start_time DESC;

PRINT '=== 12c. Esperas acumuladas (top 20) ===';
SELECT TOP (20)
    wait_type,
    waiting_tasks_count,
    wait_time_ms,
    max_wait_time_ms,
    signal_wait_time_ms
FROM sys.dm_db_wait_stats
WHERE wait_type NOT IN ('SLEEP_TASK','BROKER_TASK_STOP','BROKER_TO_FLUSH','BROKER_EVENTHANDLER',
                        'SQLTRACE_BUFFER_FLUSH','CLR_AUTO_EVENT','HADR_FILESTREAM_IOMGR_IOCOMPLETION',
                        'DIRTY_PAGE_POLL','QDS_PERSIST_TASK_MAIN_LOOP_SLEEP','QDS_SHUTDOWN_QUEUE')
ORDER BY wait_time_ms DESC;

/* =====================================================================================
   SECCIÓN 13 · INVENTARIO DE OBJETOS Y EXISTENCIA
   ===================================================================================== */
PRINT '=== 13. Tablas y objetos programables existentes ===';
SELECT
    s.name AS esquema,
    t.name AS tabla,
    t.create_date,
    t.modify_date
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE t.is_ms_shipped = 0
ORDER BY s.name, t.name;

SELECT o.type_desc, o.name, o.create_date, o.modify_date
FROM sys.objects o
WHERE o.is_ms_shipped = 0
  AND o.type IN ('P','FN','IF','TF','TR','V')
ORDER BY o.type_desc, o.name;

PRINT '=== FIN DE LA AUDITORÍA ===';
