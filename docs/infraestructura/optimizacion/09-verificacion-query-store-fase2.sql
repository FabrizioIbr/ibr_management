/* =====================================================================================
   09 · VERIFICACIÓN QUERY STORE — FASE 2 (SOLO LECTURA)
   -------------------------------------------------------------------------------------
   Objetivo: confirmar el texto/plan/cardinalidad de los QueryID analizados y recoger
   metadatos de índices y volúmenes antes de implementar cualquier optimización.
   Motor: Azure SQL Database / SQL Server 2017+ con Query Store activo.
   SEGURIDAD: 100% lectura. No crea, altera, fuerza ni borra nada.
   Ejecutar en la base de datos de producción (no en master), salvo la sección 0.
   ===================================================================================== */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* =====================================================================================
   0 · ESTADO DE QUERY STORE Y VENTANA
   ===================================================================================== */
PRINT '=== 0. Estado de Query Store ===';
SELECT
    desired_state_desc,
    actual_state_desc,
    readonly_reason,
    current_storage_size_mb,
    max_storage_size_mb,
    interval_length_minutes,
    stale_query_threshold_days,
    size_based_cleanup_mode_desc
FROM sys.database_query_store_options;

SELECT
    SYSUTCDATETIME() AS utc_consulta,
    MIN(rsi.start_time) AS desde,
    MAX(rsi.end_time)   AS hasta,
    DATEDIFF(day, MIN(rsi.start_time), MAX(rsi.end_time)) AS dias_cubiertos
FROM sys.query_store_runtime_stats_interval rsi;

/* =====================================================================================
   1 · TOP 30 POR CPU (últimos 7 días) CON TEXTO
   Confirma la correspondencia QueryID -> consulta.
   ===================================================================================== */
PRINT '=== 1. Top consultas por CPU (7 días) ===';
WITH ventana AS (
    SELECT MAX(rsi.end_time) AS fin
    FROM sys.query_store_runtime_stats_interval rsi
)
SELECT TOP (30)
    q.query_id,
    p.plan_id,
    LEFT(REPLACE(REPLACE(qt.query_sql_text, CHAR(13), ' '), CHAR(10), ' '), 500) AS texto,
    SUM(rs.count_executions)                                   AS ejecuciones,
    CAST(SUM(rs.avg_cpu_time * rs.count_executions) / 1000.0 AS decimal(18,2)) AS cpu_ms,
    SUM(rs.avg_logical_io_reads * rs.count_executions)         AS lecturas_logicas,
    CAST(SUM(CAST(rs.avg_duration AS decimal(38,6)) * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS decimal(18,2)) AS duracion_prom_ms,
    CAST(MAX(rs.max_duration) / 1000.0 AS decimal(18,2))       AS duracion_max_ms,
    -- avg_query_max_used_memory viene en páginas de 8 KB: páginas * 8 / 1024 = MB.
    CAST(SUM(rs.avg_query_max_used_memory * rs.count_executions) * 8.0 / 1024.0 AS decimal(18,2)) AS memoria_mb,
    MAX(rs.last_execution_time)                                AS ultima_ejecucion
FROM sys.query_store_runtime_stats rs
JOIN sys.query_store_runtime_stats_interval rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
JOIN sys.query_store_plan p                     ON p.plan_id = rs.plan_id
JOIN sys.query_store_query q                    ON q.query_id = p.query_id
JOIN sys.query_store_query_text qt              ON qt.query_text_id = q.query_text_id
CROSS JOIN ventana v
WHERE rsi.start_time >= DATEADD(day, -7, v.fin)
GROUP BY q.query_id, p.plan_id, qt.query_sql_text
ORDER BY cpu_ms DESC;

/* =====================================================================================
   2 · DETALLE DE LOS QueryID DEL ENCARGO
   Confirma texto, variantes de plan y costo por plan.
   ===================================================================================== */
PRINT '=== 2. Detalle por QueryID del encargo ===';
WITH ventana AS (SELECT MAX(end_time) AS fin FROM sys.query_store_runtime_stats_interval),
ids AS (
    SELECT query_id FROM (VALUES
        (3151),(3150),(3252),(6065),(5891),(6064),(5890),(5940),(6081),
        (6679),(5023),(6080),(6683),(872),(1733),(3395),(6623),(6290)
    ) v(query_id)
)
SELECT
    q.query_id,
    p.plan_id,
    q.query_hash,
    p.query_plan_hash,
    p.is_forced_plan,
    p.compatibility_level,
    SUM(rs.count_executions)                                    AS ejecuciones,
    CAST(SUM(rs.avg_cpu_time * rs.count_executions) / 1000.0 AS decimal(18,2)) AS cpu_ms,
    SUM(rs.avg_logical_io_reads * rs.count_executions)          AS lecturas_logicas,
    CAST(SUM(CAST(rs.avg_duration AS decimal(38,6)) * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS decimal(18,2)) AS duracion_prom_ms,
    CAST(MAX(rs.max_duration) / 1000.0 AS decimal(18,2))        AS duracion_max_ms,
    -- avg_query_max_used_memory viene en páginas de 8 KB: páginas * 8 / 1024 = MB.
    CAST(SUM(rs.avg_query_max_used_memory * rs.count_executions) * 8.0 / 1024.0 AS decimal(18,2)) AS memoria_mb,
    MAX(rs.last_execution_time)                                 AS ultima_ejecucion,
    LEFT(REPLACE(REPLACE(qt.query_sql_text, CHAR(13), ' '), CHAR(10), ' '), 1200) AS texto
FROM ids
JOIN sys.query_store_query q                    ON q.query_id = ids.query_id
JOIN sys.query_store_query_text qt              ON qt.query_text_id = q.query_text_id
JOIN sys.query_store_plan p                     ON p.query_id = q.query_id
JOIN sys.query_store_runtime_stats rs           ON rs.plan_id = p.plan_id
JOIN sys.query_store_runtime_stats_interval rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
CROSS JOIN ventana v
WHERE rsi.start_time >= DATEADD(day, -7, v.fin)
GROUP BY q.query_id, p.plan_id, q.query_hash, p.query_plan_hash, p.is_forced_plan,
         p.compatibility_level, qt.query_sql_text
ORDER BY q.query_id, cpu_ms DESC;

/* =====================================================================================
   3 · PLANES DE EJECUCIÓN (XML) — revisar seeks/scans, warnings, memory grant
   Puede devolver XML grande; ejecutar por query_id puntual.
   ===================================================================================== */
PRINT '=== 3. Planes XML (ejemplo: editar la lista de query_id) ===';
SELECT
    q.query_id,
    p.plan_id,
    p.query_plan_hash,
    p.is_forced_plan,
    TRY_CAST(p.query_plan AS xml) AS plan_xml
FROM sys.query_store_plan p
JOIN sys.query_store_query q ON q.query_id = p.query_id
WHERE q.query_id IN (872, 3151, 3150, 3252, 6065, 6064, 5940, 6679, 6080, 1733, 3395, 6623, 6290)
ORDER BY q.query_id, p.plan_id;

/* =====================================================================================
   4 · VARIABILIDAD POR PLAN (posible parameter sniffing / cardinalidad)
   ===================================================================================== */
PRINT '=== 4. Variabilidad por plan ===';
WITH ventana AS (SELECT MAX(end_time) AS fin FROM sys.query_store_runtime_stats_interval)
SELECT
    q.query_id,
    rs.plan_id,
    COUNT(*)                                                    AS intervalos,
    MIN(rs.count_executions)                                    AS ejec_min,
    MAX(rs.count_executions)                                    AS ejec_max,
    CAST(MIN(rs.avg_cpu_time) / 1000.0 AS decimal(18,2))        AS cpu_min_ms,
    CAST(MAX(rs.avg_cpu_time) / 1000.0 AS decimal(18,2))        AS cpu_max_ms,
    MIN(rs.avg_logical_io_reads)                                AS lecturas_min,
    MAX(rs.avg_logical_io_reads)                                AS lecturas_max,
    -- Páginas de 8 KB convertidas a MB.
    CAST(MIN(rs.avg_query_max_used_memory) * 8.0 / 1024.0 AS decimal(18,2)) AS memoria_min_mb,
    CAST(MAX(rs.avg_query_max_used_memory) * 8.0 / 1024.0 AS decimal(18,2)) AS memoria_max_mb
FROM sys.query_store_runtime_stats rs
JOIN sys.query_store_runtime_stats_interval rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
JOIN sys.query_store_plan p                     ON p.plan_id = rs.plan_id
JOIN sys.query_store_query q                    ON q.query_id = p.query_id
CROSS JOIN ventana v
WHERE rsi.start_time >= DATEADD(day, -7, v.fin)
  AND q.query_id IN (3151,3150,3252,6065,5891,6064,5890,5940,6081,6679,5023,6080,6683,872,1733,3395,6623,6290)
GROUP BY q.query_id, rs.plan_id
ORDER BY q.query_id, cpu_max_ms DESC;

/* =====================================================================================
   5 · ESPERAS POR CONSULTA (si la versión las expone)
   ===================================================================================== */
PRINT '=== 5. Esperas por QueryID ===';
SELECT
    q.query_id,
    ws.wait_category_desc,
    COUNT(*)                                             AS intervalos,
    SUM(ws.total_query_wait_time_ms)                     AS espera_total_ms,
    CAST(AVG(ws.avg_query_wait_time_ms) AS decimal(18,2)) AS espera_prom_ms,
    MAX(ws.last_query_wait_time_ms)                      AS ultima_espera_ms
FROM sys.query_store_wait_stats ws
JOIN sys.query_store_plan p  ON p.plan_id = ws.plan_id
JOIN sys.query_store_query q ON q.query_id = p.query_id
WHERE q.query_id IN (872,3151,3150,3252,6065,5891,6064,5890,5940,6081,6679,5023,6080,6683,1733,3395,6623,6290)
GROUP BY q.query_id, ws.wait_category_desc
ORDER BY q.query_id, espera_total_ms DESC;

/* =====================================================================================
   6 · ÍNDICES REALES Y USO (tablas relevantes)
   ===================================================================================== */
PRINT '=== 6a. Índices existentes por tabla/columnas ===';
SELECT
    OBJECT_SCHEMA_NAME(i.object_id) AS esquema,
    OBJECT_NAME(i.object_id)        AS tabla,
    i.name                          AS indice,
    i.type_desc                     AS tipo,
    i.is_unique                     AS es_unico,
    i.has_filter                    AS tiene_filtro,
    i.filter_definition             AS filtro,
    STUFF((
        SELECT ', ' + c.name + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE '' END
        FROM sys.index_columns ic
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
        ORDER BY ic.key_ordinal
        FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS columnas_clave,
    STUFF((
        SELECT ', ' + c.name
        FROM sys.index_columns ic
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1
        FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS columnas_include
FROM sys.indexes i
WHERE i.object_id IN (
    OBJECT_ID(N'dbo.Empleados'),
    OBJECT_ID(N'dbo.EmpleadoPeriodos'),
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'),
    OBJECT_ID(N'dbo.Solicitud_Asignaciones'),
    OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID(N'dbo.Indicadores_Snapshot_Mensual'),
    OBJECT_ID(N'dbo.Solicitudes_Vacaciones'),
    OBJECT_ID(N'dbo.Planificacion_Vacaciones'),
    OBJECT_ID(N'dbo.Vacaciones_Definitions')
)
AND i.index_id > 0
ORDER BY tabla, indice;

PRINT '=== 6b. Uso de índices (desde el último reinicio) ===';
SELECT
    OBJECT_NAME(s.object_id) AS tabla,
    i.name                   AS indice,
    s.user_seeks, s.user_scans, s.user_lookups, s.user_updates,
    s.last_user_seek, s.last_user_scan, s.last_user_update
FROM sys.dm_db_index_usage_stats s
JOIN sys.indexes i ON i.object_id = s.object_id AND i.index_id = s.index_id
WHERE s.database_id = DB_ID()
  AND s.object_id IN (
    OBJECT_ID(N'dbo.Empleados'),
    OBJECT_ID(N'dbo.EmpleadoPeriodos'),
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'),
    OBJECT_ID(N'dbo.Solicitud_Asignaciones'),
    OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID(N'dbo.Indicadores_Snapshot_Mensual'),
    OBJECT_ID(N'dbo.Solicitudes_Vacaciones'),
    OBJECT_ID(N'dbo.Planificacion_Vacaciones'),
    OBJECT_ID(N'dbo.Vacaciones_Definitions')
  )
ORDER BY (s.user_seeks + s.user_scans + s.user_lookups) ASC, s.user_updates DESC;

/* =====================================================================================
   7 · VOLÚMENES Y DISTRIBUCIÓN FUNCIONAL
   ===================================================================================== */
PRINT '=== 7a. Volúmenes base ===';
SELECT N'Empleados activos (CompanyID=2)' AS metrica, COUNT(*) AS valor
FROM dbo.Empleados WHERE CompanyID = 2 AND Status = 'activo'
UNION ALL
SELECT N'Empleados totales', COUNT(*) FROM dbo.Empleados
UNION ALL
SELECT N'Vacaciones_Definitions', COUNT(*) FROM dbo.Vacaciones_Definitions
UNION ALL
SELECT N'Vacaciones_Movimientos', COUNT(*) FROM dbo.Vacaciones_Movimientos
UNION ALL
SELECT N'Solicitud_Asignaciones', COUNT(*) FROM dbo.Solicitud_Asignaciones
UNION ALL
SELECT N'Vacaciones_LedgerFinal vigentes', COUNT(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL
SELECT N'Indicadores_Snapshot_Mensual', COUNT(*) FROM dbo.Indicadores_Snapshot_Mensual
UNION ALL
SELECT N'Solicitudes_Vacaciones', COUNT(*) FROM dbo.Solicitudes_Vacaciones
UNION ALL
SELECT N'Planificacion_Vacaciones', COUNT(*) FROM dbo.Planificacion_Vacaciones
UNION ALL
SELECT N'EmpleadoPeriodos', COUNT(*) FROM dbo.EmpleadoPeriodos;

PRINT '=== 7b. Movimientos en revisión y ledger de confianza Baja ===';
SELECT
    (SELECT COUNT(DISTINCT EmployeeID) FROM dbo.Vacaciones_Movimientos
     WHERE Estado = 'Vigente' AND EstadoRevision = 'Revision') AS empleados_con_revision,
    (SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos
     WHERE Estado = 'Vigente' AND EstadoRevision = 'Revision') AS movimientos_en_revision,
    (SELECT COUNT(DISTINCT EmployeeID) FROM dbo.Vacaciones_LedgerFinal
     WHERE EsVigente = 1 AND Confianza = 'Baja') AS empleados_ledger_baja,
    (SELECT COUNT(*) FROM dbo.Vacaciones_LedgerFinal
     WHERE EsVigente = 1 AND Confianza = 'Baja') AS filas_ledger_baja;

PRINT '=== 7c. Top empleados por solicitudes/movimientos (dimensiona N+1) ===';
SELECT TOP (20)
    r.EmployeeID,
    COUNT(*) AS solicitudes
FROM dbo.Solicitudes_Vacaciones r
GROUP BY r.EmployeeID
ORDER BY solicitudes DESC;

SELECT TOP (20)
    m.EmployeeID,
    COUNT(*) AS movimientos_vigentes
FROM dbo.Vacaciones_Movimientos m
WHERE m.Estado = 'Vigente'
GROUP BY m.EmployeeID
ORDER BY movimientos_vigentes DESC;

PRINT '=== 7d. Vencimientos por empleado (dimensiona el fan-out de meses) ===';
SELECT
    COUNT(*) AS empleados_con_ledger,
    AVG(CAST(vencimientos AS decimal(10,2))) AS promedio_vencimientos,
    MAX(vencimientos) AS max_vencimientos
FROM (
    SELECT EmployeeID, COUNT(DISTINCT EOMONTH(MaxUseDate)) AS vencimientos
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1 AND MaxUseDate IS NOT NULL
    GROUP BY EmployeeID
) x;

/* =====================================================================================
   8 · SUGERENCIAS DEL OPTIMIZADOR (cautela; no crear índices sin análisis)
   ===================================================================================== */
PRINT '=== 8. Missing indexes (solo referencia) ===';
SELECT TOP (30)
    OBJECT_NAME(mid.object_id) AS tabla,
    migs.avg_user_impact,
    migs.user_seeks,
    migs.user_scans,
    CAST(migs.avg_total_user_cost AS decimal(18,2)) AS costo_prom,
    mid.equality_columns,
    mid.inequality_columns,
    mid.included_columns
FROM sys.dm_db_missing_index_details mid
JOIN sys.dm_db_missing_index_groups mig ON mig.index_handle = mid.index_handle
JOIN sys.dm_db_missing_index_group_stats migs ON migs.group_handle = mig.index_group_handle
WHERE mid.database_id = DB_ID()
  AND mid.object_id IN (
    OBJECT_ID(N'dbo.Empleados'),
    OBJECT_ID(N'dbo.EmpleadoPeriodos'),
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'),
    OBJECT_ID(N'dbo.Solicitud_Asignaciones'),
    OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID(N'dbo.Indicadores_Snapshot_Mensual')
  )
ORDER BY migs.avg_user_impact DESC;

PRINT '=== FIN DE LA VERIFICACIÓN ===';
