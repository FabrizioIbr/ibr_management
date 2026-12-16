-- =============================================================================
-- 101 - Huella deterministica de las 31 tablas candidatas a eliminar (SOLO LECTURA)
-- =============================================================================
-- Objetivo: obtener una huella SHA-256 reproducible de los datos que el script
-- 101 eliminaria. Debe ejecutarse con la misma version sobre:
--   1) la base restaurada desde el respaldo externo, y
--   2) la base origen antes de APLICAR.
-- Si ambas huellas coinciden y la ruta/hash SHA-256 del respaldo son validos,
-- existe correspondencia verificable entre respaldo y datos a eliminar.
-- No modifica datos ni esquema.
-- =============================================================================
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

DECLARE @Candidatas TABLE (Tabla sysname NOT NULL PRIMARY KEY);
INSERT @Candidatas (Tabla) VALUES
    (N'Backup_Corte20261214_Acuerdos_Compra'),
    (N'Backup_Corte20261214_Acuerdos_Compra_Temp'),
    (N'Backup_Corte20261214_Convenios_Acumulacion'),
    (N'Backup_Corte20261214_Convenios_Acumulacion_Temp'),
    (N'Backup_Corte20261214_Manifest'),
    (N'Backup_Corte20261214_Planificacion_Vacaciones'),
    (N'Backup_Corte20261214_Remapeo_Lotes'),
    (N'Backup_Corte20261214_Solicitud_Asignaciones'),
    (N'Backup_Corte20261214_Solicitud_Asignaciones_Temp'),
    (N'Backup_Corte20261214_Solicitudes_Vacaciones'),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos'),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico'),
    (N'Backup_Corte20261214_Vacaciones_ApiBuk'),
    (N'Backup_Corte20261214_Vacaciones_Cierres'),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia'),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento'),
    (N'Backup_Corte20261214_Vacaciones_Definitions'),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal'),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Historico'),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Temp'),
    (N'Backup_Corte20261214_Vacaciones_Movimientos'),
    (N'Backup_Corte20261214_Vacaciones_Movimientos_Temp'),
    (N'Remapeo_Lotes'),
    (N'Vacaciones_Movimientos_Temp'),
    (N'Vacaciones_LedgerFinal_Temp'),
    (N'Solicitud_Asignaciones_Temp'),
    (N'Convenios_Acumulacion_Temp'),
    (N'Acuerdos_Compra_Temp'),
    (N'Vacaciones_Apertura_Reemplazos'),
    (N'Vacaciones_Apertura_Reemplazos_Historico'),
    (N'Vacaciones_LedgerFinal_Historico');

IF (SELECT COUNT(*) FROM @Candidatas) <> 31
    THROW 51250, 'Inventario interno de huella invalido: se esperaban 31 tablas candidatas.', 1;

IF EXISTS (SELECT 1 FROM @Candidatas c WHERE OBJECT_ID(N'dbo.' + c.Tabla, N'U') IS NULL)
    THROW 51251, 'Faltan tablas candidatas: no se puede calcular la huella completa de los datos a eliminar.', 1;

DECLARE @Tabla sysname, @Cols nvarchar(max), @OrderBy nvarchar(max), @Sql nvarchar(max);
DECLARE @Json nvarchar(max), @Filas bigint, @HashTabla varbinary(32);
DECLARE @Acumulado nvarchar(max) = N'';

DECLARE cur CURSOR LOCAL FAST_FORWARD FOR SELECT Tabla FROM @Candidatas ORDER BY Tabla;
OPEN cur;
FETCH NEXT FROM cur INTO @Tabla;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @Cols = NULL;
    SET @OrderBy = NULL;

    SELECT @Cols = STUFF((
        SELECT N',' + QUOTENAME(c.name)
        FROM sys.columns c
        WHERE c.object_id = OBJECT_ID(N'dbo.' + @Tabla)
        ORDER BY c.column_id
        FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N'');

    SELECT @OrderBy = STUFF((
        SELECT N',' + CASE
            WHEN t.name IN (N'xml', N'text', N'ntext', N'image', N'geography', N'geometry', N'hierarchyid')
                 OR c.max_length = -1
                THEN N'CONVERT(varbinary(max), ' + QUOTENAME(c.name) + N')'
            ELSE QUOTENAME(c.name) END
        FROM sys.columns c
        JOIN sys.types t ON t.user_type_id = c.user_type_id
        WHERE c.object_id = OBJECT_ID(N'dbo.' + @Tabla)
        ORDER BY c.column_id
        FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N'');

    IF @Cols IS NULL OR @OrderBy IS NULL
        THROW 51252, 'No se pudieron determinar columnas de una tabla candidata.', 1;

    SET @Sql = N'SELECT @Json = (SELECT ' + @Cols + N' FROM dbo.' + QUOTENAME(@Tabla)
             + N' ORDER BY ' + @OrderBy + N' FOR JSON PATH, INCLUDE_NULL_VALUES);'
             + N'SELECT @Filas = COUNT_BIG(*) FROM dbo.' + QUOTENAME(@Tabla) + N';';
    SET @Json = NULL;
    SET @Filas = 0;
    EXEC sp_executesql @Sql, N'@Json nvarchar(max) OUTPUT, @Filas bigint OUTPUT',
         @Json = @Json OUTPUT, @Filas = @Filas OUTPUT;

    SET @HashTabla = HASHBYTES('SHA2_256', ISNULL(@Json, N''));
    SET @Acumulado = @Acumulado + @Tabla + N'|' + CONVERT(nvarchar(20), @Filas) + N'|'
                   + LOWER(CONVERT(char(64), @HashTabla, 2)) + NCHAR(10);

    FETCH NEXT FROM cur INTO @Tabla;
END;
CLOSE cur;
DEALLOCATE cur;

DECLARE @Huella char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @Acumulado), 2));
SELECT DB_NAME() AS BaseDatos, SYSUTCDATETIME() AS FechaServidorUtc,
       31 AS TablasCandidatas, @Huella AS HuellaDatosCandidatas;
GO
