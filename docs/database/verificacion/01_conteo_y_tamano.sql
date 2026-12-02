/* ============================================================================
   01_conteo_y_tamano.sql
   ----------------------------------------------------------------------------
   Objetivo : Conteo de filas, tamaño y densidad por tabla. Cierra el "no se
              pudieron medir filas ni tamaño" de la auditoría.
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ----------------------------------------------------------------------------
   Uso: ejecutar por partes. El bloque B usa SQL dinámico SOLO para COUNT_BIG;
   no hay ninguna sentencia de escritura en la cadena generada.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   A. Tamaño y filas estimadas (instantáneo, sin escanear tablas).
      row_count de dm_db_partition_stats es exacto salvo para tablas con
      inserciones concurrentes; reserved_mb es una aproximación útil.
   --------------------------------------------------------------------------- */
SELECT
    SCHEMA_NAME(t.schema_id)                          AS Esquema,
    t.name                                            AS Tabla,
    SUM(CASE WHEN p.index_id IN (0,1) THEN p.rows ELSE 0 END)  AS Filas,
    CAST(SUM(a.total_pages) * 8.0 / 1024 AS decimal(12,2))     AS TotalMB,
    CAST(SUM(a.data_pages)  * 8.0 / 1024 AS decimal(12,2))     AS DatosMB,
    CAST(SUM(a.used_pages)  * 8.0 / 1024 AS decimal(12,2))     AS UsadoMB,
    COUNT(DISTINCT i.index_id)                        AS NumIndices
FROM sys.tables AS t
JOIN sys.indexes AS i        ON i.object_id = t.object_id
JOIN sys.partitions AS p     ON p.object_id = t.object_id AND p.index_id = i.index_id
JOIN sys.allocation_units AS a ON a.container_id = p.partition_id
WHERE t.is_ms_shipped = 0
GROUP BY t.schema_id, t.name
ORDER BY Filas DESC, TotalMB DESC;

/* ---------------------------------------------------------------------------
   B. Conteo EXACTO de filas por tabla (SQL dinámico de solo lectura).
      Genera y ejecuta 'SELECT COUNT_BIG(*) FROM <tabla>' por cada tabla.
      Resultado: una fila por tabla con su conteo exacto.
      Si se prefiere no usar SQL dinámico, usar solo el bloque A.
   --------------------------------------------------------------------------- */
DECLARE @sql nvarchar(max) = N'';

SELECT @sql = STRING_AGG(
           CONVERT(nvarchar(max),
               N'SELECT N''' + REPLACE(SCHEMA_NAME(schema_id) + '.' + name, '''', '''''')
             + N''' AS Tabla, COUNT_BIG(*) AS Filas FROM ' + QUOTENAME(SCHEMA_NAME(schema_id))
             + N'.' + QUOTENAME(name)),
           N' UNION ALL ')
FROM sys.tables
WHERE is_ms_shipped = 0;

IF @sql IS NOT NULL
    EXEC sys.sp_executesql @sql;

/* ---------------------------------------------------------------------------
   C. Tablas clave: cuántas filas tienen realmente.
      Estos conteos deciden si una tabla puede declararse "vacía" (requisito
      de la Fase 4 del plan de limpieza).
   --------------------------------------------------------------------------- */
DECLARE @clave TABLE (Tabla sysname PRIMARY KEY);

INSERT INTO @clave (Tabla)
SELECT name FROM sys.tables WHERE name IN (
    'Vacaciones_EstadoEmpleado',
    'Vacaciones_Movimientos_Auditoria',
    'Vacaciones_Cierres',
    'Vacaciones_StgLote',
    'Vacaciones_StgReporteExcel',
    'Vacaciones_StgMapeoSolicitudes',
    'Vacaciones_ReporteExcel',
    'Vacaciones_ApiBuk',
    'Vacaciones_LedgerFinal',
    'Vacaciones_Conciliacion',
    'Remapeo_Lotes',
    'Vacaciones_Movimientos_Temp',
    'Solicitud_Asignaciones_Temp',
    'Convenios_Acumulacion_Temp',
    'Acuerdos_Compra_Temp',
    'Vacaciones_LedgerFinal_Temp',
    'Vacaciones_Periodos_Bak_20261114',
    'Empleados_Historico_Backup_20261127',
    'CesadoProceso',
    'ZohoKardex',
    'PortalExternoAcceso'
);

DECLARE @t sysname, @c bigint, @out TABLE (Tabla sysname, Filas bigint);

DECLARE cur CURSOR LOCAL FAST_FORWARD FOR SELECT Tabla FROM @clave;
OPEN cur;
FETCH NEXT FROM cur INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @c = NULL;
    DECLARE @q nvarchar(300) = N'SELECT @n = COUNT_BIG(*) FROM ' + QUOTENAME(@t) + N';';
    EXEC sys.sp_executesql @q, N'@n bigint OUTPUT', @n = @c OUTPUT;
    INSERT INTO @out VALUES (@t, @c);
    FETCH NEXT FROM cur INTO @t;
END
CLOSE cur; DEALLOCATE cur;

SELECT Tabla, Filas,
       CASE WHEN Filas = 0 THEN 'VACIA' ELSE 'CON DATOS' END AS Estado
FROM @out
ORDER BY Tabla;

/* ---------------------------------------------------------------------------
   D. Volumen por dominio (para dimensionar el mantenimiento)
   --------------------------------------------------------------------------- */
SELECT 'Empleados / padrón' AS Dominio, COUNT_BIG(*) AS Filas FROM dbo.Empleados
UNION ALL SELECT 'Usuarios (cuentas)', COUNT_BIG(*) FROM dbo.Usuarios
UNION ALL SELECT 'Solicitudes', COUNT_BIG(*) FROM dbo.Solicitudes_Vacaciones
UNION ALL SELECT 'Planes', COUNT_BIG(*) FROM dbo.Planificacion_Vacaciones
UNION ALL SELECT 'Movimientos (libro)', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos
UNION ALL SELECT 'Ledger C4 (vigente)', COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Indicadores mensuales', COUNT_BIG(*) FROM dbo.Indicadores_Snapshot_Mensual;
