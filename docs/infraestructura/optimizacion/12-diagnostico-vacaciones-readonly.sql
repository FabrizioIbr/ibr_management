/*
   Diagnóstico adicional de Control de Vacaciones — solo lectura, Azure SQL.
   No crea objetos ni modifica Query Store/configuración/datos.
   Ejecutar primero en QA. DMVs requieren permisos y representan estado/retención disponibles.
   El bloque de Query Store busca nombres reales del esquema español y puede requerir ajustar
   el texto si EF genera SQL con aliases/nombres distintos. Anonimizar antes de compartir.
*/
SET NOCOUNT ON;

-- 1. Filas aproximadas por partición y tamaño de las tablas de los caminos analizados.
-- sys.dm_db_partition_stats evita COUNT(*) escaneando datos; incluye filas de índices clustered.
SELECT s.name AS Esquema, t.name AS Tabla,
       SUM(CASE WHEN ps.index_id IN (0, 1) THEN ps.row_count ELSE 0 END) AS FilasAproximadas,
       SUM(ps.reserved_page_count) * 8.0 / 1024 AS ReservadoMB,
       SUM(ps.used_page_count) * 8.0 / 1024 AS UsadoMB
FROM sys.dm_db_partition_stats AS ps
JOIN sys.tables AS t ON t.object_id = ps.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE t.name IN (
    N'Empleados', N'EmpleadoPeriodos', N'Vacaciones_LedgerFinal', N'Vacaciones_Movimientos',
    N'Solicitudes_Vacaciones', N'Solicitud_Asignaciones', N'Planificacion_Vacaciones',
    N'Vacaciones_Fraccionamiento_Politica', N'Vacaciones_Fraccionamiento_Atribucion',
    N'Vacaciones_Conciliacion', N'Planificacion_Conciliacion_Log', N'Vacaciones_Definitions')
GROUP BY s.name, t.name
ORDER BY t.name;

-- 2. Definición efectiva de índices para esas tablas: claves, INCLUDE, filtro y uso desde reset.
SELECT s.name AS Esquema, t.name AS Tabla, i.name AS Indice, i.type_desc,
       i.is_unique, i.is_primary_key, i.has_filter, i.filter_definition,
       STUFF((SELECT N', ' + QUOTENAME(c.name) +
                     CASE WHEN ic.is_descending_key = 1 THEN N' DESC' ELSE N' ASC' END
              FROM sys.index_columns AS ic
              JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
                AND ic.key_ordinal > 0
              ORDER BY ic.key_ordinal FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Claves,
       STUFF((SELECT N', ' + QUOTENAME(c.name)
              FROM sys.index_columns AS ic
              JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
                AND ic.is_included_column = 1
              ORDER BY ic.index_column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N'') AS Incluidas,
       COALESCE(u.user_seeks, 0) AS Seeks, COALESCE(u.user_scans, 0) AS Scans,
       COALESCE(u.user_lookups, 0) AS Lookups, COALESCE(u.user_updates, 0) AS Updates
FROM sys.indexes AS i
JOIN sys.tables AS t ON t.object_id = i.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
LEFT JOIN sys.dm_db_index_usage_stats AS u
  ON u.database_id = DB_ID() AND u.object_id = i.object_id AND u.index_id = i.index_id
WHERE t.name IN (
    N'Vacaciones_LedgerFinal', N'Solicitudes_Vacaciones', N'Planificacion_Vacaciones',
    N'Vacaciones_Fraccionamiento_Politica', N'Vacaciones_Fraccionamiento_Atribucion',
    N'Vacaciones_Conciliacion', N'Planificacion_Conciliacion_Log', N'Planificacion_Envios',
    N'Planificacion_Envios_Detalle')
  AND i.index_id > 0
ORDER BY t.name, i.index_id;

-- 3. Consultas de Query Store que mencionan tablas de vacaciones. Aggregates por query/plan;
-- revisar texto y plan para identificar sentencia exacta y parámetros, no solo este ranking.
IF EXISTS (SELECT 1 FROM sys.database_query_store_options
           WHERE actual_state_desc IN (N'READ_ONLY', N'READ_WRITE'))
BEGIN
    SELECT TOP (100)
           q.query_id, p.plan_id, SUM(rs.count_executions) AS Ejecuciones,
           SUM(CONVERT(decimal(38, 4), rs.avg_duration) * rs.count_executions)
             / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DuracionMediaMsPonderada,
           CONVERT(decimal(18, 2), MAX(rs.max_duration)) / 1000.0 AS DuracionMaximaMs,
           SUM(CONVERT(decimal(38, 4), rs.avg_cpu_time) * rs.count_executions)
             / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS CpuMediaMsPonderada,
           SUM(CONVERT(decimal(38, 4), rs.avg_logical_io_reads) * rs.count_executions)
             / NULLIF(SUM(rs.count_executions), 0) AS LecturasLogicasMediasPonderadas,
           MAX(rs.last_execution_time) AS UltimaEjecucion,
           qt.query_sql_text
    FROM sys.query_store_query_text AS qt
    JOIN sys.query_store_query AS q ON q.query_text_id = qt.query_text_id
    JOIN sys.query_store_plan AS p ON p.query_id = q.query_id
    JOIN sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
    WHERE qt.query_sql_text LIKE N'%Vacaciones_LedgerFinal%'
       OR qt.query_sql_text LIKE N'%Planificacion_Vacaciones%'
       OR qt.query_sql_text LIKE N'%Solicitudes_Vacaciones%'
       OR qt.query_sql_text LIKE N'%Vacaciones_Fraccionamiento_Atribucion%'
       OR qt.query_sql_text LIKE N'%Vacaciones_Conciliacion%'
    GROUP BY q.query_id, p.plan_id, qt.query_sql_text
    ORDER BY SUM(CONVERT(decimal(38, 4), rs.avg_duration) * rs.count_executions) DESC;
END;
ELSE
    PRINT N'Query Store no está en estado READ_ONLY/READ_WRITE; se omitió el bloque 3.';

-- 4. Presión instantánea: requests, waits de bloqueo, tiempo transcurrido y pool lógico.
-- No ejecutar repetidamente en intervalos cortos; esto es una fotografía, no una serie temporal.
SELECT r.session_id, DB_NAME(r.database_id) AS BaseDatos, r.status, r.command,
       r.wait_type, r.wait_time AS EsperaMs, r.blocking_session_id AS BloqueadoPor,
       r.cpu_time AS CpuMs, r.total_elapsed_time AS DuracionMs,
       r.logical_reads AS LecturasLogicas, r.reads, r.writes,
       SUBSTRING(txt.text,
          (r.statement_start_offset / 2) + 1,
          ((CASE r.statement_end_offset WHEN -1 THEN DATALENGTH(txt.text)
                ELSE r.statement_end_offset END - r.statement_start_offset) / 2) + 1) AS SentenciaActiva
FROM sys.dm_exec_requests AS r
OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS txt
WHERE r.database_id = DB_ID()
ORDER BY r.total_elapsed_time DESC;

-- 5. Conteo de sesiones conectadas a esta base por estado. Incluye sesiones inactivas.
SELECT s.status, s.is_user_process, COUNT(*) AS Sesiones,
       MAX(s.last_request_end_time) AS UltimaSolicitudFinalizada
FROM sys.dm_exec_sessions AS s
WHERE s.database_id = DB_ID()
GROUP BY s.status, s.is_user_process
ORDER BY s.is_user_process DESC, s.status;
