/*
   Diagnóstico SQL de solo lectura — Azure SQL Database
   No crea objetos, no cambia configuración y no escribe datos.
   Ejecutar por bloques con identidad autorizada. DMV/query store availability depende del tier,
   permisos y retención. Anonimizar textos/planes antes de compartirlos.
*/

SET NOCOUNT ON;

-- 1. Base, compatibilidad, tamaño lógico y Query Store.
SELECT DB_NAME() AS DatabaseName,
       compatibility_level,
       state_desc,
       is_read_committed_snapshot_on
FROM sys.databases
WHERE database_id = DB_ID();

SELECT actual_state_desc, desired_state_desc, readonly_reason,
       current_storage_size_mb, max_storage_size_mb,
       interval_length_minutes, stale_query_threshold_days,
       query_capture_mode_desc, size_based_cleanup_mode_desc
FROM sys.database_query_store_options;

SELECT name, type_desc, size * 8.0 / 1024 AS SizeMB,
       max_size * 8.0 / 1024 AS MaxSizeMB, growth
FROM sys.database_files;

-- 2. Índices reales: claves, INCLUDE, filtro, unicidad y uso desde el último reset.
SELECT s.name AS SchemaName, t.name AS TableName, i.name AS IndexName,
       i.type_desc, i.is_unique, i.is_primary_key, i.has_filter, i.filter_definition,
       STUFF((SELECT ', ' + c.name + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE ' ASC' END
              FROM sys.index_columns ic
              JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
              ORDER BY ic.key_ordinal FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS KeyColumns,
       STUFF((SELECT ', ' + c.name
              FROM sys.index_columns ic
              JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1
              ORDER BY ic.index_column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS IncludeColumns,
       COALESCE(us.user_seeks, 0) AS UserSeeks,
       COALESCE(us.user_scans, 0) AS UserScans,
       COALESCE(us.user_lookups, 0) AS UserLookups,
       COALESCE(us.user_updates, 0) AS UserUpdates,
       us.last_user_seek, us.last_user_scan, us.last_user_update
FROM sys.indexes i
JOIN sys.tables t ON t.object_id = i.object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
LEFT JOIN sys.dm_db_index_usage_stats us
  ON us.database_id = DB_ID() AND us.object_id = i.object_id AND us.index_id = i.index_id
WHERE i.index_id > 0 AND t.is_ms_shipped = 0
ORDER BY s.name, t.name, i.index_id;

-- 3. Estadísticas de missing-index: es evidencia de generación, no DDL recomendado.
SELECT TOP (100)
       gs.last_user_seek, gs.user_seeks, gs.user_scans,
       CONVERT(decimal(18,2), gs.avg_total_user_cost) AS avg_total_user_cost,
       CONVERT(decimal(18,2), gs.avg_user_impact) AS avg_user_impact_percent,
       OBJECT_SCHEMA_NAME(d.object_id) AS SchemaName,
       OBJECT_NAME(d.object_id) AS TableName,
       d.equality_columns, d.inequality_columns, d.included_columns,
       gs.avg_total_user_cost * gs.avg_user_impact * (gs.user_seeks + gs.user_scans) AS RelativeBenefit
FROM sys.dm_db_missing_index_group_stats gs
JOIN sys.dm_db_missing_index_groups g ON g.index_group_handle = gs.group_handle
JOIN sys.dm_db_missing_index_details d ON d.index_handle = g.index_handle
WHERE d.database_id = DB_ID()
ORDER BY RelativeBenefit DESC;

-- 4. Tamaño/fila y cardinalidad de las tablas mencionadas; lectura agregada.
SELECT s.name AS SchemaName, t.name AS TableName,
       SUM(CASE WHEN ps.index_id IN (0,1) THEN ps.row_count ELSE 0 END) AS ApproxRows,
       SUM(ps.reserved_page_count) * 8.0 / 1024 AS ReservedMB,
       SUM(ps.used_page_count) * 8.0 / 1024 AS UsedMB
FROM sys.dm_db_partition_stats ps
JOIN sys.tables t ON t.object_id = ps.object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE t.name IN (N'Vacaciones_LedgerFinal', N'Empleados', N'Indicadores_Snapshot_Mensual',
                 N'Solicitudes_Vacaciones', N'Vacaciones_Movimientos', N'Remapeo_Lotes',
                 N'Vacaciones_Apertura_Reemplazos', N'Vacaciones_Consolidacion_Evidencia')
GROUP BY s.name, t.name
ORDER BY ReservedMB DESC;

-- 5. Query Store: top consultas por CPU y lecturas en ventana reciente (si QS está READ_WRITE).
DECLARE @since datetimeoffset = DATEADD(day, -7, SYSUTCDATETIME());
SELECT TOP (100)
       q.query_id, p.plan_id,
       SUM(rs.count_executions) AS Executions,
       CONVERT(decimal(18,2), SUM(rs.avg_cpu_time * rs.count_executions) / 1000.0) AS TotalCpuMs,
       CONVERT(decimal(18,2), MAX(rs.max_duration) / 1000.0) AS MaxDurationMs,
       CONVERT(decimal(18,2), SUM(rs.avg_logical_io_reads * rs.count_executions)) AS WeightedLogicalReads,
       MIN(rsi.start_time) AS FirstIntervalUtc, MAX(rsi.end_time) AS LastIntervalUtc,
       qt.query_sql_text
FROM sys.query_store_query q
JOIN sys.query_store_query_text qt ON qt.query_text_id = q.query_text_id
JOIN sys.query_store_plan p ON p.query_id = q.query_id
JOIN sys.query_store_runtime_stats rs ON rs.plan_id = p.plan_id
JOIN sys.query_store_runtime_stats_interval rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
WHERE rsi.start_time >= @since
GROUP BY q.query_id, p.plan_id, qt.query_sql_text
ORDER BY SUM(rs.avg_cpu_time * rs.count_executions) DESC;

-- 6. Runtime stats por consulta: no promediar planes distintos sin revisar plan_id.
DECLARE @query_id bigint = NULL; -- reemplazar por query_id obtenido arriba, si se desea
SELECT q.query_id, p.plan_id, rsi.start_time, rsi.end_time,
       rs.execution_type_desc, rs.count_executions,
       rs.avg_duration / 1000.0 AS AvgDurationMs,
       rs.max_duration / 1000.0 AS MaxDurationMs,
       rs.avg_cpu_time / 1000.0 AS AvgCpuMs,
       rs.avg_logical_io_reads, rs.avg_physical_io_reads,
       rs.avg_rowcount, rs.last_execution_time
FROM sys.query_store_query q
JOIN sys.query_store_plan p ON p.query_id = q.query_id
JOIN sys.query_store_runtime_stats rs ON rs.plan_id = p.plan_id
JOIN sys.query_store_runtime_stats_interval rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
WHERE @query_id IS NULL OR q.query_id = @query_id
ORDER BY q.query_id, rsi.start_time DESC;

-- 7. Plan XML para query_id/plan_id seleccionados. Manejar XML/texto como información sensible.
DECLARE @plan_query_id bigint = NULL, @plan_id bigint = NULL;
SELECT p.query_id, p.plan_id, p.is_forced_plan, p.force_failure_count,
       TRY_CONVERT(xml, p.query_plan) AS QueryPlanXml
FROM sys.query_store_plan p
WHERE (@plan_query_id IS NULL OR p.query_id = @plan_query_id)
  AND (@plan_id IS NULL OR p.plan_id = @plan_id);

-- 8. Esperas agregadas por categoría si DMV está disponible; reset/ventana deben documentarse.
SELECT TOP (100) wait_category_desc, wait_category,
       total_query_wait_time_ms, avg_query_wait_time_ms,
       last_query_wait_time_ms, query_count
FROM sys.query_store_wait_stats
ORDER BY total_query_wait_time_ms DESC;

-- 9. Métricas Azure SQL recientes desde DMV (cuando la plataforma las expone).
SELECT TOP (288)
       end_time, avg_cpu_percent, avg_data_io_percent, avg_log_write_percent,
       max_worker_percent, max_session_percent, dtu_limit
FROM sys.dm_db_resource_stats
ORDER BY end_time DESC;

/* Interpretación:
   - Usage stats se reinician al failover/restart y missing-index DMVs se pierden; guardar timestamp.
   - Query Store intervalos/planes requieren revisión por plan, parámetros y volumen.
   - No ejecutar CREATE/DROP INDEX, sp_query_store_force_plan ni ALTER DATABASE como parte de este archivo.
   - Para planes actuales de una sesión, usar SET STATISTICS IO/TIME y plan real solo en ambiente controlado;
     este script deliberadamente no ejecuta consultas de negocio.
*/
