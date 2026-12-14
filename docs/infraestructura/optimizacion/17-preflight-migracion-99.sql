/*
    Preflight de la migración 99 de Indicadores.
    SOLO LECTURA. Se ejecuta sobre el esquema ANTERIOR a 99.
    No contiene DML/DDL ni modifica datos.
*/
SET NOCOUNT ON;

/* 1. Entorno y compatibilidad. STRING_AGG requiere SQL Server 2017 o superior. */
SELECT DB_NAME() AS BaseDatos,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(50)) AS VersionProducto,
       CAST(SERVERPROPERTY('Edition') AS varchar(100)) AS Edicion,
       (SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID()) AS NivelCompatibilidad,
       CASE WHEN CAST(SERVERPROPERTY('ProductMajorVersion') AS int) >= 14
            THEN 'OK: STRING_AGG disponible' ELSE 'BLOQUEO: se requiere SQL Server 2017+' END AS Compatibilidad;

/* 2. Requisitos base: tablas y columnas existentes antes de 99. */
SELECT 'Indicadores_Ciclo_Captura' AS Tabla, OBJECT_ID('dbo.Indicadores_Ciclo_Captura','U') AS ObjectId,
       CASE WHEN OBJECT_ID('dbo.Indicadores_Ciclo_Captura','U') IS NULL THEN 'BLOQUEO' ELSE 'OK' END AS Estado
UNION ALL
SELECT 'Indicadores_Snapshot_Mensual', OBJECT_ID('dbo.Indicadores_Snapshot_Mensual','U'),
       CASE WHEN OBJECT_ID('dbo.Indicadores_Snapshot_Mensual','U') IS NULL THEN 'BLOQUEO' ELSE 'OK' END
UNION ALL
SELECT 'Indicadores_Ciclo_Necesidad_Detalle', OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle','U'),
       CASE WHEN OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle','U') IS NULL THEN 'BLOQUEO' ELSE 'OK' END
UNION ALL
SELECT 'Empleados', OBJECT_ID('dbo.Empleados','U'),
       CASE WHEN OBJECT_ID('dbo.Empleados','U') IS NULL THEN 'BLOQUEO' ELSE 'OK' END;

SELECT 'columna base' AS Tipo, Tabla, Columna,
       CASE WHEN COL_LENGTH('dbo.' + Tabla, Columna) IS NULL THEN 'BLOQUEO' ELSE 'OK' END AS Estado
FROM (VALUES
    ('Indicadores_Ciclo_Captura','CaptureID'),
    ('Indicadores_Ciclo_Captura','Anio'),
    ('Indicadores_Ciclo_Captura','Mes'),
    ('Indicadores_Ciclo_Captura','CicloHito'),
    ('Indicadores_Ciclo_Captura','VersionCalculo'),
    ('Indicadores_Ciclo_Captura','FechaFotografia'),
    ('Indicadores_Ciclo_Captura','UniversoEsperado'),
    ('Indicadores_Ciclo_Captura','FilasCapturadas'),
    ('Indicadores_Ciclo_Captura','Finalizada'),
    ('Indicadores_Snapshot_Mensual','SnapshotID'),
    ('Indicadores_Snapshot_Mensual','Anio'),
    ('Indicadores_Snapshot_Mensual','Mes'),
    ('Indicadores_Snapshot_Mensual','EmployeeID'),
    ('Indicadores_Snapshot_Mensual','CicloHito'),
    ('Indicadores_Snapshot_Mensual','VersionCalculo'),
    ('Indicadores_Snapshot_Mensual','FechaFotografia'),
    ('Indicadores_Ciclo_Necesidad_Detalle','DetailID'),
    ('Indicadores_Ciclo_Necesidad_Detalle','SnapshotID'),
    ('Indicadores_Ciclo_Necesidad_Detalle','EmployeeID'),
    ('Indicadores_Ciclo_Necesidad_Detalle','LedgerID'),
    ('Indicadores_Ciclo_Necesidad_Detalle','Clasificacion'),
    ('Indicadores_Ciclo_Necesidad_Detalle','DiasNecesarios')
) AS x(Tabla, Columna)
ORDER BY Tabla, Columna;

/* 3. Objetos que la migración 99 agregará: en preflight deben estar ausentes. */
SELECT 'objeto nuevo' AS Tipo, Nombre,
       CASE WHEN OBJECT_ID('dbo.' + Nombre,'U') IS NULL THEN 'AUSENTE (esperado)' ELSE 'YA EXISTE (revisar)' END AS Estado
FROM (VALUES ('Indicadores_Ciclo_Excepcion')) AS x(Nombre)
UNION ALL
SELECT 'columna nueva', Tabla + '.' + Columna,
       CASE WHEN COL_LENGTH('dbo.' + Tabla, Columna) IS NULL THEN 'AUSENTE (esperado)' ELSE 'YA EXISTE (revisar)' END
FROM (VALUES
    ('Indicadores_Ciclo_Captura','UniversoEvaluado'),
    ('Indicadores_Ciclo_Captura','UniversoIndeterminado'),
    ('Indicadores_Ciclo_Captura','UniversoExcluidoJustificado'),
    ('Indicadores_Ciclo_Captura','CapturaVersion'),
    ('Indicadores_Snapshot_Mensual','CapturaVersion'),
    ('Indicadores_Snapshot_Mensual','EsProvisional'),
    ('Indicadores_Ciclo_Necesidad_Detalle','NeedKey')
) AS x(Tabla, Columna);

/* 4. Índices actuales relevantes. La migración solo debe recrearlos si la definición no coincide. */
SELECT OBJECT_NAME(i.object_id) AS Tabla, i.name AS Indice, i.is_unique, i.has_filter,
       STUFF((SELECT ',' + c.name
              FROM sys.index_columns ic
              JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
              ORDER BY ic.key_ordinal
              FOR XML PATH('')), 1, 1, '') AS Columnas
FROM sys.indexes i
WHERE i.object_id IN (OBJECT_ID('dbo.Indicadores_Ciclo_Captura'),
                      OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'),
                      OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle'))
  AND i.name IN ('UX_Indicadores_Ciclo_Empleado','UX_Indicadores_Captura_Ciclo_Hito_Version',
                 'UX_Indicadores_Necesidad_Snapshot_Ledger_Clase')
ORDER BY Tabla, Indice;

/* 5. Duplicados que podrían bloquear los índices únicos existentes o nuevos. */
IF OBJECT_ID('dbo.Indicadores_Snapshot_Mensual','U') IS NOT NULL
BEGIN
    SELECT 'snapshot duplicado viejo' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
        FROM dbo.Indicadores_Snapshot_Mensual
        GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
        HAVING COUNT(*) > 1
    ) AS d;
END

IF OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle','U') IS NOT NULL
BEGIN
    SELECT 'detalle duplicado' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT SnapshotID, LedgerID, Clasificacion
        FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
        GROUP BY SnapshotID, LedgerID, Clasificacion
        HAVING COUNT(*) > 1
    ) AS d;
END

/* 6. Integridad histórica previa. Solo referencia UniversoEsperado si ya existe. */
IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura','UniversoEsperado') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT ''manifiestos finalizados con universo cero'' AS Control, COUNT(*) AS Cantidad
        FROM dbo.Indicadores_Ciclo_Captura
        WHERE Finalizada = 1 AND UniversoEsperado = 0;
        SELECT ''manifiestos con filas mayores al universo'' AS Control, COUNT(*) AS Cantidad
        FROM dbo.Indicadores_Ciclo_Captura
        WHERE Finalizada = 1 AND FilasCapturadas > UniversoEsperado;';
END
ELSE
BEGIN
    SELECT 'UniversoEsperado ausente' AS Control, 'La migración 99 lo agregará; el preflight no puede evaluar el numerador histórico.' AS Detalle;
END

/* 7. Volumen actual para comparación posterior. */
SELECT 'filas' AS Control, 'Indicadores_Ciclo_Captura' AS Tabla, COUNT(*) AS Cantidad FROM dbo.Indicadores_Ciclo_Captura
UNION ALL
SELECT 'filas', 'Indicadores_Snapshot_Mensual', COUNT(*) FROM dbo.Indicadores_Snapshot_Mensual
UNION ALL
SELECT 'filas', 'Indicadores_Ciclo_Necesidad_Detalle', COUNT(*) FROM dbo.Indicadores_Ciclo_Necesidad_Detalle;
