/* ============================================================================
   06_uso_indices_y_estadisticas.sql
   ----------------------------------------------------------------------------
   Objetivo : Medir qué índices se usan de verdad, cuáles no, qué índices falta
              y cómo está la fragmentación. Es el paso previo obligatorio a
              cualquier recomendación de docs/database/09-indices-y-mantenimiento.md
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ----------------------------------------------------------------------------
   NOTA IMPORTANTE: sys.dm_db_index_usage_stats se reinicia al reiniciar el
   servicio y al desatachar/restaurar la base. Interpretar junto con
   sqlserver_start_time. Un índice con 0 lecturas puede deberse a un reinicio
   reciente, NO a que no se use.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   0. Contexto: desde cuándo se acumulan las estadísticas.
      Si el uptime es de horas, NO se puede concluir nada sobre índices sin uso.
   --------------------------------------------------------------------------- */
SELECT
    sqlserver_start_time,
    DATEDIFF(hour, sqlserver_start_time, GETDATE()) AS HorasDeUptime,
    CASE WHEN DATEDIFF(day, sqlserver_start_time, GETDATE()) < 7
         THEN 'ADVERTENCIA: menos de 7 dias de uptime; los contadores no son concluyentes'
         ELSE 'Uptime suficiente para interpretar contadores' END AS Veredicto
FROM sys.dm_os_sys_info;

/* ---------------------------------------------------------------------------
   1. USO POR ÍNDICE: lecturas vs escrituras.
      Un índice con 0 seeks/scans/lookups y user_updates alto = candidato a retiro
      (solo tras confirmar uptime suficiente y medir en un ciclo completo).
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(i.object_id)                          AS Tabla,
    i.name                                            AS Indice,
    i.type_desc,
    i.is_unique,
    i.has_filter,
    i.filter_definition,
    ISNULL(s.user_seeks,   0)                         AS Seeks,
    ISNULL(s.user_scans,   0)                         AS Scans,
    ISNULL(s.user_lookups, 0)                         AS Lookups,
    ISNULL(s.user_updates, 0)                         AS Updates,
    ISNULL(s.user_seeks,0) + ISNULL(s.user_scans,0) + ISNULL(s.user_lookups,0) AS Lecturas,
    ISNULL(s.last_user_seek,  s.last_user_scan)       AS UltimaLectura,
    ISNULL(s.last_user_update, NULL)                  AS UltimaEscritura,
    CASE
        WHEN i.is_primary_key = 1 THEN 'PK: no tocar'
        WHEN i.is_unique_constraint = 1 THEN 'UNIQUE: no tocar'
        WHEN s.index_id IS NULL THEN 'SIN ESTADISTICAS (nunca usado desde el arranque)'
        WHEN ISNULL(s.user_seeks,0) + ISNULL(s.user_scans,0) + ISNULL(s.user_lookups,0) = 0
             AND ISNULL(s.user_updates,0) > 0 THEN 'CANDIDATO A REVISAR (0 lecturas, muchas escrituras)'
        WHEN ISNULL(s.user_seeks,0) + ISNULL(s.user_scans,0) + ISNULL(s.user_lookups,0) = 0
             THEN 'SIN LECTURAS'
        ELSE 'EN USO'
    END                                               AS Veredicto
FROM sys.indexes AS i
LEFT JOIN sys.dm_db_index_usage_stats AS s
       ON s.object_id = i.object_id
      AND s.index_id  = i.index_id
      AND s.database_id = DB_ID()
WHERE i.is_ms_shipped = 0
  AND i.type > 0                       -- excluye heaps (type 0)
  AND OBJECTPROPERTY(i.object_id, 'IsUserTable') = 1
ORDER BY Lecturas ASC, Updates DESC, Tabla, Indice;

/* ---------------------------------------------------------------------------
   2. Resumen: índices candidatos a retiro y tablas con más escritura.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name                   AS Indice,
    ISNULL(s.user_updates, 0) AS Updates,
    ISNULL(s.user_seeks,0) + ISNULL(s.user_scans,0) + ISNULL(s.user_lookups,0) AS Lecturas
FROM sys.indexes AS i
LEFT JOIN sys.dm_db_index_usage_stats AS s
       ON s.object_id = i.object_id AND s.index_id = i.index_id AND s.database_id = DB_ID()
WHERE i.is_ms_shipped = 0
  AND i.type > 0
  AND i.is_primary_key = 0
  AND i.is_unique_constraint = 0
  AND ISNULL(s.user_seeks,0) + ISNULL(s.user_scans,0) + ISNULL(s.user_lookups,0) = 0
  AND ISNULL(s.user_updates,0) > 100
ORDER BY Updates DESC;

/* ---------------------------------------------------------------------------
   3. ÍNDICES FALTANTES según el optimizador (acumulado desde el arranque).
      Es una sugerencia, NO una orden: contrastar con 09-indices §3.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(mid.object_id)                                 AS Tabla,
    migs.avg_total_user_cost * migs.avg_user_impact
        * (migs.user_seeks + migs.user_scans)                  AS ImpactoEstimado,
    migs.user_seeks, migs.user_scans,
    migs.avg_total_user_cost, migs.avg_user_impact,
    mid.equality_columns                                        AS ColumnasIgualdad,
    mid.inequality_columns                                      AS ColumnasRango,
    mid.included_columns                                        AS ColumnasIncluidas
FROM sys.dm_db_missing_index_details AS mid
JOIN sys.dm_db_missing_index_groups AS mig ON mig.index_handle = mid.index_handle
JOIN sys.dm_db_missing_index_group_stats AS migs ON migs.group_handle = mig.index_group_handle
WHERE mid.database_id = DB_ID()
  AND mid.statement LIKE '%[ibr_management]%' OR mid.database_id = DB_ID()
ORDER BY ImpactoEstimado DESC;

/* ---------------------------------------------------------------------------
   4. FRAGMENTACIÓN por índice (solo tablas relevantes, para no tardar).
      Umbrales de mantenimiento: REORGANIZE 10–30 %, REBUILD > 30 %.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(ips.object_id) AS Tabla,
    i.name                     AS Indice,
    ips.index_type_desc,
    CAST(ips.avg_fragmentation_in_percent AS decimal(6,2)) AS FragmentacionPct,
    ips.page_count             AS Paginas,
    CASE
        WHEN ips.avg_fragmentation_in_percent > 30 THEN 'REBUILD'
        WHEN ips.avg_fragmentation_in_percent > 10 THEN 'REORGANIZE'
        ELSE 'OK'
    END                        AS AccionSugerida
FROM sys.dm_db_index_physical_stats(DB_ID(), NULL, NULL, NULL, 'SAMPLED') AS ips
JOIN sys.indexes AS i ON i.object_id = ips.object_id AND i.index_id = ips.index_id
WHERE ips.page_count > 100                 -- ignora índices diminutos
  AND OBJECTPROPERTY(ips.object_id, 'IsUserTable') = 1
  AND OBJECT_NAME(ips.object_id) IN (
      'Empleados','Solicitudes_Vacaciones','Vacaciones_Movimientos','Vacaciones_LedgerFinal',
      'Vacaciones_ReporteExcel','Vacaciones_ApiBuk','Planificacion_Vacaciones',
      'Indicadores_Snapshot_Mensual','Vacaciones_Alertas','IntegrationRuns','SyncBukLog',
      'Convenios_Acumulacion','Acuerdos_Compra','Vacaciones_Conciliacion'
  )
ORDER BY ips.avg_fragmentation_in_percent DESC, Tabla, Indice;

/* ---------------------------------------------------------------------------
   5. ESTADÍSTICAS: cuándo se actualizaron por última vez.
      Las tablas de carga masiva deberían tener estadísticas recientes.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(st.object_id) AS Tabla,
    st.name                   AS Estadistica,
    st.auto_created,
    st.user_created,
    sp.last_updated,
    sp.rows,
    sp.rows_sampled,
    CASE WHEN sp.rows > 0
         THEN CAST(100.0 * sp.rows_sampled / sp.rows AS decimal(6,2))
         ELSE NULL END        AS PctMuestreado,
    sp.modification_counter   AS ModificacionesDesdeUltimaActualizacion
FROM sys.stats AS st
CROSS APPLY sys.dm_db_stats_properties(st.object_id, st.stats_id) AS sp
WHERE OBJECTPROPERTY(st.object_id, 'IsUserTable') = 1
  AND OBJECT_NAME(st.object_id) IN (
      'Empleados','Solicitudes_Vacaciones','Vacaciones_Movimientos','Vacaciones_LedgerFinal',
      'Vacaciones_ReporteExcel','Planificacion_Vacaciones','Indicadores_Snapshot_Mensual'
  )
ORDER BY sp.last_updated ASC, Tabla;

/* ---------------------------------------------------------------------------
   6. Índices filtrados: confirmar que existen los que garantizan idempotencia.
      Si falta alguno, el modelo permite duplicados que el código asume imposibles.
   --------------------------------------------------------------------------- */
SELECT
    v.Indice, v.Tabla,
    CASE WHEN EXISTS (SELECT 1 FROM sys.indexes AS i
                      WHERE i.name = v.Indice
                        AND i.object_id = OBJECT_ID(N'dbo.' + v.Tabla))
         THEN 'EXISTE' ELSE '*** FALTA ***' END AS Estado
FROM (VALUES
    ('UX_Mov_Idempotencia',              'Vacaciones_Movimientos'),
    ('UX_Ledger_Empleado_Periodo_Tipo',  'Vacaciones_LedgerFinal'),
    ('UX_Remapeo_Lotes_Empleado_Abierto','Remapeo_Lotes'),
    ('UX_MPAV_Bloques_Vivos_Orden',      'MPAV_Bloques'),
    ('UX_Planificacion_Envios_Idempotencia','Planificacion_Envios'),
    ('UX_Vacaciones_Notificaciones_Idempotencia','Vacaciones_Notificaciones'),
    ('IX_Planificacion_Vacaciones_Vigentes','Planificacion_Vacaciones')
) AS v(Indice, Tabla);

/* ---------------------------------------------------------------------------
   7. Tamaño de la base y crecimiento de archivos (dimensiona el mantenimiento)
   --------------------------------------------------------------------------- */
SELECT
    DB_NAME()                        AS Base,
    name                             AS Archivo,
    type_desc,
    CAST(size * 8.0 / 1024 AS decimal(12,2))     AS TamanoMB,
    CAST(FILEPROPERTY(name,'SpaceUsed') * 8.0 / 1024 AS decimal(12,2)) AS UsadoMB,
    growth,
    CASE WHEN is_percent_growth = 1 THEN 'porcentaje' ELSE 'paginas' END AS TipoCrecimiento,
    physical_name
FROM sys.database_files;

/* ---------------------------------------------------------------------------
   8. Última copia de seguridad (seguridad antes de cualquier fase destructiva)
   --------------------------------------------------------------------------- */
SELECT
    database_name,
    type          AS TipoBackup,
    backup_finish_date,
    DATEDIFF(day, backup_finish_date, GETDATE()) AS DiasDesdeBackup,
    CASE WHEN DATEDIFF(day, backup_finish_date, GETDATE()) > 7
         THEN '*** BACKUP ANTIGUO: no iniciar Fase 4 ***'
         ELSE 'OK' END AS Veredicto
FROM msdb.dbo.backupset
WHERE database_name = DB_NAME()
ORDER BY backup_finish_date DESC;
