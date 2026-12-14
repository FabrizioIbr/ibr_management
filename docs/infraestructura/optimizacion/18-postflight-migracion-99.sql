/*
    Postflight de la migración 99 de Indicadores.
    SOLO LECTURA. Se ejecuta únicamente DESPUÉS de aplicar 99.
    No contiene DML/DDL ni modifica datos.
*/
SET NOCOUNT ON;

/* 1. Entorno y objetos nuevos. */
SELECT DB_NAME() AS BaseDatos,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(50)) AS VersionProducto,
       (SELECT compatibility_level FROM sys.databases WHERE database_id = DB_ID()) AS NivelCompatibilidad;

SELECT 'objeto nuevo' AS Tipo, 'Indicadores_Ciclo_Excepcion' AS Objeto,
       CASE WHEN OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion','U') IS NULL THEN 'BLOQUEO' ELSE 'OK' END AS Estado
UNION ALL
SELECT 'columna nueva', Tabla + '.' + Columna,
       CASE WHEN COL_LENGTH('dbo.' + Tabla, Columna) IS NULL THEN 'BLOQUEO' ELSE 'OK' END
FROM (VALUES
    ('Indicadores_Ciclo_Captura','UniversoEsperado'),
    ('Indicadores_Ciclo_Captura','UniversoEvaluado'),
    ('Indicadores_Ciclo_Captura','UniversoIndeterminado'),
    ('Indicadores_Ciclo_Captura','UniversoExcluidoJustificado'),
    ('Indicadores_Ciclo_Captura','CapturaVersion'),
    ('Indicadores_Snapshot_Mensual','CapturaVersion'),
    ('Indicadores_Snapshot_Mensual','EsProvisional'),
    ('Indicadores_Ciclo_Necesidad_Detalle','NeedKey')
) AS x(Tabla, Columna);

/* 2. Índices nuevos/actualizados: definición y unicidad. */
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
                      OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle'),
                      OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion'))
  AND i.name IN ('UX_Indicadores_Ciclo_Empleado','UX_Indicadores_Captura_Ciclo_Hito_Version',
                 'UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase','IX_Indicadores_Necesidad_NeedKey',
                 'IX_Indicadores_Excepcion_Captura_Empleado','IX_Indicadores_Excepcion_Empleado_Estado')
ORDER BY Tabla, Indice;

/* 3. Contadores de universo y backfill. */
EXEC sys.sp_executesql N'
    SELECT ''manifiestos finalizados sin evaluado'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Captura
    WHERE Finalizada = 1 AND UniversoEvaluado = 0;

    SELECT ''manifiestos finalizados con esperado cero'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Captura
    WHERE Finalizada = 1 AND UniversoEsperado = 0;

    SELECT ''contadores negativos'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Captura
    WHERE UniversoEvaluado < 0 OR UniversoIndeterminado < 0 OR UniversoExcluidoJustificado < 0;

    SELECT ''universo no cuadra (evaluado+indeterminado+excluido)'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Captura
    WHERE Finalizada = 1
      AND UniversoEsperado > 0
      AND UniversoEvaluado + UniversoIndeterminado + UniversoExcluidoJustificado <> UniversoEsperado;
';

/* 4. Versionado: no debe haber claves duplicadas y las fotos antiguas deben conservar versión. */
EXEC sys.sp_executesql N'
    SELECT ''snapshots sin versión'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Snapshot_Mensual
    WHERE CapturaVersion IS NULL OR CapturaVersion < 1;

    SELECT ''snapshots duplicados por versión'' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia, CapturaVersion
        FROM dbo.Indicadores_Snapshot_Mensual
        GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia, CapturaVersion
        HAVING COUNT(*) > 1
    ) AS d;

    SELECT ''fotos con más de una versión'' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT Anio, Mes, CicloHito, FechaFotografia
        FROM dbo.Indicadores_Snapshot_Mensual
        GROUP BY Anio, Mes, CicloHito, FechaFotografia
        HAVING COUNT(DISTINCT CapturaVersion) > 1
    ) AS d;
';

/* 5. Excepciones: no deben existir ceros sustitutos ni duplicados abiertos. */
EXEC sys.sp_executesql N'
    SELECT Estado, COUNT(*) AS Cantidad,
           SUM(CASE WHEN DiasIndeterminados = 1 AND DiasConocidos IS NULL THEN 1 ELSE 0 END) AS SinDiasConocidos,
           SUM(CASE WHEN DiasConocidos = 0 THEN 1 ELSE 0 END) AS CerosInvalidos
    FROM dbo.Indicadores_Ciclo_Excepcion
    GROUP BY Estado;

    SELECT ''excepciones abiertas duplicadas'' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT Anio, Mes, CicloHito, CapturaVersion, FechaFotografia, EmployeeID, TipoExcepcion
        FROM dbo.Indicadores_Ciclo_Excepcion
        WHERE Estado <> ''Resuelta''
        GROUP BY Anio, Mes, CicloHito, CapturaVersion, FechaFotografia, EmployeeID, TipoExcepcion
        HAVING COUNT(*) > 1
    ) AS d;
';

/* 6. NeedKey: persistencia, unicidad intra-foto e identidad laboral. */
EXEC sys.sp_executesql N'
    SELECT ''detalles sin NeedKey'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
    WHERE NeedKey IS NULL;

    SELECT ''NeedKey duplicada intra-foto'' AS Control, COUNT(*) AS Cantidad
    FROM (
        SELECT SnapshotID, NeedKey, Clasificacion
        FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
        WHERE NeedKey IS NOT NULL
        GROUP BY SnapshotID, NeedKey, Clasificacion
        HAVING COUNT(*) > 1
    ) AS d;

    SELECT ''NeedKey con identidad incompleta'' AS Control, COUNT(*) AS Cantidad
    FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
    WHERE NeedKey IS NOT NULL
      AND (VinculoLaboralId IS NULL OR EarningPeriodId IS NULL);

    SELECT COUNT(DISTINCT NeedKey) AS ClavesDistintas,
           COUNT(*) AS DetallesConClave
    FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
    WHERE NeedKey IS NOT NULL;
';

/* 7. Comparación de volumen: la migración no debe perder filas. */
SELECT 'filas' AS Control, 'Indicadores_Ciclo_Captura' AS Tabla, COUNT(*) AS Cantidad FROM dbo.Indicadores_Ciclo_Captura
UNION ALL
SELECT 'filas', 'Indicadores_Snapshot_Mensual', COUNT(*) FROM dbo.Indicadores_Snapshot_Mensual
UNION ALL
SELECT 'filas', 'Indicadores_Ciclo_Necesidad_Detalle', COUNT(*) FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
UNION ALL
SELECT 'filas', 'Indicadores_Ciclo_Excepcion', COUNT(*) FROM dbo.Indicadores_Ciclo_Excepcion;
