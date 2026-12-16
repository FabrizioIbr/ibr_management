-- =============================================================================
-- 03 - Diagnostico productivo de solo lectura para release Database v2.0
-- =============================================================================
-- Objetivo: inspeccionar la base destino antes de autorizar el despliegue.
-- NO modifica datos ni esquema. NO ejecutar sin autorizacion explicita.
-- Uso sugerido (solo lectura):
--   sqlcmd -S <servidor> -d <base> -G -C -b -f 65001 -W -i db\verification\03_diagnostico_productivo.sql -o diagnostico.txt
-- =============================================================================
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

DECLARE @EsperadoColacion sysname = N'SQL_Latin1_General_CP1_CI_AS';
DECLARE @ColacionActual sysname = CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation'));
DECLARE @Compatibilidad int = (SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME());
DECLARE @EsperadoFingerprint char(64) = 'c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7';

DECLARE @TablasNegocio int = (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0 AND name <> N'SchemaMigrations');
DECLARE @TablasTotal int = (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0);
DECLARE @TieneVista bit = CASE WHEN OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio', N'V') IS NULL THEN 0 ELSE 1 END;
DECLARE @TieneLoteOrigen bit = CASE WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NULL THEN 0 ELSE 1 END;
DECLARE @TieneRegistro bit = CASE WHEN OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL THEN 0 ELSE 1 END;

-- 1) Contexto de instancia/base (solo lectura)
SELECT
    DB_NAME() AS BaseDatos,
    CONVERT(sysname, SERVERPROPERTY('ServerName')) AS Servidor,
    CONVERT(sysname, SERVERPROPERTY('ProductVersion')) AS ProductoVersion,
    CONVERT(sysname, SERVERPROPERTY('EngineEdition')) AS EngineEdition,
    SYSUTCDATETIME() AS FechaServidorUtc,
    @ColacionActual AS ColacionBaseDatos,
    @EsperadoColacion AS ColacionEsperada,
    CASE WHEN @ColacionActual = @EsperadoColacion THEN 1 ELSE 0 END AS ColacionCoincide,
    @Compatibilidad AS NivelCompatibilidadActual,
    CASE WHEN @Compatibilidad >= 140 THEN 1 ELSE 0 END AS NivelCompatibilidadSuficiente,
    (SELECT CASE WHEN snapshot_isolation_state = 1 THEN 1 ELSE 0 END FROM sys.databases WHERE name = DB_NAME()) AS SnapshotIsolationOn,
    (SELECT CASE WHEN is_read_committed_snapshot_on = 1 THEN 1 ELSE 0 END FROM sys.databases WHERE name = DB_NAME()) AS ReadCommittedSnapshotOn;

-- 2) Inventario de las 31 tablas candidatas del corte 100 y sus conteos esperados
DECLARE @Candidatas TABLE (Tabla sysname NOT NULL PRIMARY KEY, FilasEsperadas bigint NOT NULL);
INSERT @Candidatas (Tabla, FilasEsperadas) VALUES
    (N'Backup_Corte20261214_Acuerdos_Compra', 64),
    (N'Backup_Corte20261214_Acuerdos_Compra_Temp', 0),
    (N'Backup_Corte20261214_Convenios_Acumulacion', 136),
    (N'Backup_Corte20261214_Convenios_Acumulacion_Temp', 0),
    (N'Backup_Corte20261214_Manifest', 22),
    (N'Backup_Corte20261214_Planificacion_Vacaciones', 315),
    (N'Backup_Corte20261214_Remapeo_Lotes', 1692),
    (N'Backup_Corte20261214_Solicitud_Asignaciones', 306),
    (N'Backup_Corte20261214_Solicitud_Asignaciones_Temp', 399),
    (N'Backup_Corte20261214_Solicitudes_Vacaciones', 5276),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos', 0),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico', 5099),
    (N'Backup_Corte20261214_Vacaciones_ApiBuk', 2620),
    (N'Backup_Corte20261214_Vacaciones_Cierres', 1216),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia', 584),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento', 67),
    (N'Backup_Corte20261214_Vacaciones_Definitions', 7),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal', 2727),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Historico', 4252),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Temp', 4226),
    (N'Backup_Corte20261214_Vacaciones_Movimientos', 12280),
    (N'Backup_Corte20261214_Vacaciones_Movimientos_Temp', 7149),
    (N'Remapeo_Lotes', 2647),
    (N'Vacaciones_Movimientos_Temp', 21523),
    (N'Vacaciones_LedgerFinal_Temp', 6515),
    (N'Solicitud_Asignaciones_Temp', 921),
    (N'Convenios_Acumulacion_Temp', 45),
    (N'Acuerdos_Compra_Temp', 64),
    (N'Vacaciones_Apertura_Reemplazos', 0),
    (N'Vacaciones_Apertura_Reemplazos_Historico', 5099),
    (N'Vacaciones_LedgerFinal_Historico', 4252);

DECLARE @Conteos TABLE (Tabla sysname NOT NULL PRIMARY KEY, FilasEsperadas bigint NOT NULL, Existe bit NOT NULL, FilasReales bigint NULL);
DECLARE @Tabla sysname, @FilasEsperadas bigint, @Sql nvarchar(max), @FilasReales bigint;
DECLARE cur CURSOR LOCAL FAST_FORWARD FOR SELECT Tabla, FilasEsperadas FROM @Candidatas ORDER BY Tabla;
OPEN cur;
FETCH NEXT FROM cur INTO @Tabla, @FilasEsperadas;
WHILE @@FETCH_STATUS = 0
BEGIN
    IF OBJECT_ID(N'dbo.' + @Tabla, N'U') IS NULL
    BEGIN
        INSERT @Conteos VALUES (@Tabla, @FilasEsperadas, 0, NULL);
    END
    ELSE
    BEGIN
        SET @Sql = N'SELECT @n = COUNT_BIG(*) FROM dbo.' + QUOTENAME(@Tabla) + N';';
        SET @FilasReales = 0;
        EXEC sp_executesql @Sql, N'@n bigint OUTPUT', @n = @FilasReales OUTPUT;
        INSERT @Conteos VALUES (@Tabla, @FilasEsperadas, 1, @FilasReales);
    END;
    FETCH NEXT FROM cur INTO @Tabla, @FilasEsperadas;
END;
CLOSE cur;
DEALLOCATE cur;

SELECT Tabla, FilasEsperadas, Existe, FilasReales,
       CASE WHEN Existe = 1 AND FilasReales = FilasEsperadas THEN 1 ELSE 0 END AS ConteoCoincide
FROM @Conteos ORDER BY Tabla;

DECLARE @CandidatasPresentes int = (SELECT COUNT(*) FROM @Conteos WHERE Existe = 1);
DECLARE @CandidatasFaltantes int = (SELECT COUNT(*) FROM @Conteos WHERE Existe = 0);
DECLARE @ConteosMismatch int = (SELECT COUNT(*) FROM @Conteos WHERE Existe = 1 AND ISNULL(FilasReales, -1) <> FilasEsperadas);

-- 3) Registro SchemaMigrations: existencia, columnas, coherencia y saltos
CREATE TABLE #Reg
(
    Version int NOT NULL,
    ScriptName nvarchar(260) NULL,
    Kind varchar(20) NULL,
    ChecksumSha256 char(64) NULL,
    AppliedAtUtc datetime2(7) NULL,
    AppliedBy nvarchar(128) NULL,
    Notes nvarchar(500) NULL,
    ReferenceDataVersion int NULL,
    ReferenceDataInitializedAtUtc datetime2(7) NULL,
    ReferenceDataInitializedBy nvarchar(128) NULL,
    ColumnasCompletas bit NOT NULL
);
DECLARE @ColumnasCompletas bit = 0;
IF @TieneRegistro = 1 AND COL_LENGTH(N'dbo.SchemaMigrations', N'Version') IS NOT NULL
BEGIN
    SET @ColumnasCompletas = CASE WHEN
        COL_LENGTH(N'dbo.SchemaMigrations', N'ScriptName') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'Kind') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'ChecksumSha256') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'AppliedAtUtc') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'AppliedBy') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'Notes') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'ReferenceDataVersion') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'ReferenceDataInitializedAtUtc') IS NOT NULL
        AND COL_LENGTH(N'dbo.SchemaMigrations', N'ReferenceDataInitializedBy') IS NOT NULL
        THEN 1 ELSE 0 END;
    IF @ColumnasCompletas = 1
        SET @Sql = N'INSERT #Reg SELECT Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,ReferenceDataVersion,ReferenceDataInitializedAtUtc,ReferenceDataInitializedBy,1 FROM dbo.SchemaMigrations;';
    ELSE
        SET @Sql = N'INSERT #Reg SELECT Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,NULL,NULL,NULL,0 FROM dbo.SchemaMigrations;';
    EXEC sp_executesql @Sql;
END;


DECLARE @MaxVersion int = (SELECT MAX(Version) FROM #Reg);
DECLARE @MinVersion int = (SELECT MIN(Version) FROM #Reg);
DECLARE @TotalVersiones int = (SELECT COUNT(*) FROM #Reg);
DECLARE @Version101 int = (SELECT COUNT(*) FROM #Reg WHERE Version = 101);
DECLARE @Kind101 varchar(20) = (SELECT MAX(Kind) FROM #Reg WHERE Version = 101);
DECLARE @Checksum101 char(64) = (SELECT MAX(ChecksumSha256) FROM #Reg WHERE Version = 101);
DECLARE @Version101Coherente bit = CASE WHEN EXISTS
(
    SELECT 1 FROM #Reg
    WHERE Version = 101 AND Kind IN ('BASELINE','ADOPTION')
      AND ChecksumSha256 IS NOT NULL AND LEN(ChecksumSha256) = 64
      AND ChecksumSha256 NOT LIKE '%[^0-9a-fA-F]%'
) THEN 1 ELSE 0 END;
DECLARE @InicializacionReferenciaCompleta bit = CASE WHEN EXISTS
(
    SELECT 1 FROM #Reg
    WHERE Version = 101 AND ReferenceDataVersion = 101
      AND ReferenceDataInitializedAtUtc IS NOT NULL AND ReferenceDataInitializedBy IS NOT NULL
) THEN 1 ELSE 0 END;
DECLARE @ChecksumsInvalidos int = (SELECT COUNT(*) FROM #Reg WHERE ChecksumSha256 IS NULL OR LEN(ChecksumSha256) <> 64 OR ChecksumSha256 LIKE '%[^0-9a-fA-F]%');
DECLARE @VersionesInvalidas int = (SELECT COUNT(*) FROM #Reg WHERE Version <= 0 OR AppliedAtUtc IS NULL OR AppliedBy IS NULL OR LTRIM(RTRIM(AppliedBy)) = N'' OR ScriptName IS NULL OR LTRIM(RTRIM(ScriptName)) = N'');
DECLARE @SaltosSecuencia int = CASE WHEN @MaxVersion >= 101 THEN (@MaxVersion - 100) - (SELECT COUNT(*) FROM #Reg WHERE Version BETWEEN 101 AND @MaxVersion) ELSE 0 END;

SELECT
    @TieneRegistro AS SchemaMigrationsExiste,
    @ColumnasCompletas AS SchemaMigrationsColumnasCompletas,
    @TotalVersiones AS TotalVersiones,
    @MinVersion AS VersionMinima,
    @MaxVersion AS VersionMaxima,
    @Version101 AS FilasVersion101,
    @Kind101 AS KindVersion101,
    @Checksum101 AS ChecksumVersion101,
    @Version101Coherente AS Version101Coherente,
    @InicializacionReferenciaCompleta AS InicializacionReferenciaCompleta,
    @VersionesInvalidas AS VersionesInvalidas,
    @ChecksumsInvalidos AS ChecksumsInvalidos,
    @SaltosSecuencia AS SaltosSecuencia;

IF @TieneRegistro = 1
    SELECT Version, ScriptName, Kind, ChecksumSha256, AppliedAtUtc, AppliedBy, Notes,
           ReferenceDataVersion, ReferenceDataInitializedAtUtc, ReferenceDataInitializedBy
    FROM #Reg ORDER BY Version;

-- 4) Dependencias SQL y columnas LoteOrigen
IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NOT NULL
BEGIN
    DECLARE @LoteColumnId int = COLUMNPROPERTY(OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'), N'LoteOrigen', 'ColumnId');
    SELECT
        (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND ic.column_id = @LoteColumnId) AS IndicesLoteOrigen,
        (SELECT COUNT(*) FROM sys.default_constraints dc WHERE dc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND dc.parent_column_id = @LoteColumnId) AS DefaultsLoteOrigen,
        (SELECT COUNT(*) FROM sys.check_constraints cc WHERE cc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND cc.definition LIKE N'%LoteOrigen%') AS ChecksLoteOrigen,
        (SELECT COUNT(*) FROM sys.foreign_key_columns fkc WHERE fkc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND fkc.parent_column_id = @LoteColumnId) AS FkLoteOrigen,
        (SELECT COUNT(*) FROM sys.computed_columns col WHERE col.object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND col.definition LIKE N'%LoteOrigen%') AS ComputadasLoteOrigen,
        (SELECT COUNT(*) FROM sys.sql_expression_dependencies d WHERE d.referenced_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND d.referenced_minor_id = @LoteColumnId) AS DependenciasSqlLoteOrigen;
END;

SELECT COUNT(*) AS FkDesdeOperativaHaciaCandidata
FROM sys.foreign_keys fk
JOIN sys.tables referenced ON referenced.object_id = fk.referenced_object_id
JOIN @Candidatas c ON c.Tabla = referenced.name
JOIN sys.tables parent ON parent.object_id = fk.parent_object_id
WHERE NOT EXISTS (SELECT 1 FROM @Candidatas c2 WHERE c2.Tabla = parent.name);

SELECT COUNT(*) AS ModulosSqlDependientesDeCandidatas
FROM sys.sql_expression_dependencies d
JOIN sys.objects o ON o.object_id = d.referencing_id
JOIN sys.tables referenced ON referenced.object_id = d.referenced_id
JOIN @Candidatas c ON c.Tabla = referenced.name
WHERE o.type IN ('V','P','FN','IF','TF','TR');

SELECT DISTINCT o.type_desc AS TipoObjeto, SCHEMA_NAME(o.schema_id) AS Esquema, o.name AS Objeto
FROM sys.sql_expression_dependencies d
JOIN sys.objects o ON o.object_id = d.referencing_id
JOIN sys.tables referenced ON referenced.object_id = d.referenced_id
JOIN @Candidatas c ON c.Tabla = referenced.name
WHERE o.type IN ('V','P','FN','IF','TF','TR')
ORDER BY TipoObjeto, Esquema, Objeto;

-- 5) Estado de integraciones/automatizaciones (sin valores secretos)
IF OBJECT_ID(N'dbo.IntegrationConnections', N'U') IS NOT NULL
    EXEC sp_executesql N'SELECT ConnectionID, ConnectionName, Provider, BaseUrl, SecretKey AS NombreClaveSecreto, IsEnabled, AuthType FROM dbo.IntegrationConnections ORDER BY ConnectionID;';
IF OBJECT_ID(N'dbo.IntegrationEndpoints', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.IntegrationEndpoints', N'AutoRunEnabled') IS NOT NULL
    EXEC sp_executesql N'SELECT EndpointID, ConnectionID, Code, IsEnabled, AllowManualRun, AutoRunEnabled, LastFiredAt, CronExpression, TimeZoneId FROM dbo.IntegrationEndpoints ORDER BY EndpointID;';
IF OBJECT_ID(N'dbo.IntegrationFlows', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.IntegrationFlows', N'AutoRunEnabled') IS NOT NULL
    EXEC sp_executesql N'SELECT FlowID, Name, IsEnabled, AutoRunEnabled, AllowManualRun, LastFiredAt, CronExpression, TimeZoneId FROM dbo.IntegrationFlows ORDER BY FlowID;';
IF OBJECT_ID(N'dbo.IntegrationSchedulerHeartbeat', N'U') IS NOT NULL
    EXEC sp_executesql N'SELECT * FROM dbo.IntegrationSchedulerHeartbeat;';

-- 6) Diferencias frente al corte certificado y huella estructural actual
-- La huella se calcula con la misma definicion normalizada de 01_estructura_canonica.sql
-- (solo si el esquema actual es inspeccionable; siempre solo lectura).
DECLARE @FpActual char(64) = NULL;
DECLARE @Canonical nvarchar(max) = NULL;
;WITH Obj AS
(
    SELECT o.object_id, s.name AS SchemaName, o.name AS ObjectName, o.type
    FROM sys.objects o
    JOIN sys.schemas s ON s.schema_id = o.schema_id
    WHERE o.is_ms_shipped = 0
      AND o.type IN ('U', 'V')
),
Cols AS
(
    SELECT o.SchemaName, o.ObjectName, c.name AS ColumnName, ty.name AS DataType,
           c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity,
           c.is_computed, c.collation_name
    FROM Obj o
    JOIN sys.columns c ON c.object_id = o.object_id
    JOIN sys.types ty ON ty.user_type_id = c.user_type_id
)
, Base AS (
SELECT Linea FROM
(
    SELECT CAST(
        N'TABLA|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName
        + N'|tipo=' + t.temporal_type_desc
        + N'|historial=' + ISNULL(OBJECT_SCHEMA_NAME(t.history_table_id) + N'.' + OBJECT_NAME(t.history_table_id), N'')
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.tables t ON t.object_id = o.object_id
    WHERE o.type = 'U'
    UNION ALL
    SELECT CAST(
        N'COLUMNA|' COLLATE DATABASE_DEFAULT + c.SchemaName + N'.' + c.ObjectName + N'.' + c.ColumnName
        + N'|tipo=' + c.DataType
        + N'|longitud=' + CONVERT(nvarchar(20), c.max_length)
        + N'|precision=' + CONVERT(nvarchar(20), c.precision)
        + N'|escala=' + CONVERT(nvarchar(20), c.scale)
        + N'|nullable=' + CONVERT(nvarchar(1), c.is_nullable)
        + N'|identity=' + CONVERT(nvarchar(1), c.is_identity)
        + N'|computed=' + CONVERT(nvarchar(1), c.is_computed)
        + N'|collation=' + ISNULL(c.collation_name, N'')
        AS nvarchar(max)) AS Linea
    FROM Cols c
    UNION ALL
    SELECT CAST(
        N'IDENTIDAD|' COLLATE DATABASE_DEFAULT + c.SchemaName + N'.' + c.ObjectName + N'.' + c.ColumnName
        + N'|seed=' + CONVERT(nvarchar(100), ic.seed_value)
        + N'|increment=' + CONVERT(nvarchar(100), ic.increment_value)
        AS nvarchar(max)) AS Linea
    FROM Cols c
    JOIN sys.identity_columns ic ON ic.object_id = OBJECT_ID(c.SchemaName + N'.' + c.ObjectName) AND ic.name = c.ColumnName
    WHERE c.is_identity = 1
    UNION ALL
    SELECT CAST(
        N'DEFAULT|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName + N'.' + c.name
        + N'|nombre=' + CASE WHEN dc.name LIKE N'DF__%' THEN N'<SYSTEM>' ELSE dc.name END
        + N'|definicion=' + REPLACE(REPLACE(REPLACE(dc.definition, CHAR(13), N' '), CHAR(10), N' '), CHAR(9), N' ')
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.columns c ON c.object_id = o.object_id
    JOIN sys.default_constraints dc ON dc.parent_object_id = o.object_id AND dc.parent_column_id = c.column_id
    UNION ALL
    SELECT CAST(
        N'INDICE|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName + N'.' + CASE WHEN i.name LIKE N'PK__%' THEN N'<SYSTEM_PK>' WHEN i.name LIKE N'UQ__%' THEN N'<SYSTEM_UQ>' ELSE i.name END
        + N'|tipo=' + i.type_desc
        + N'|unico=' + CONVERT(nvarchar(1), i.is_unique)
        + N'|pk=' + CONVERT(nvarchar(1), i.is_primary_key)
        + N'|uq=' + CONVERT(nvarchar(1), i.is_unique_constraint)
        + N'|filtro=' + ISNULL(REPLACE(REPLACE(REPLACE(i.filter_definition, CHAR(13), N' '), CHAR(10), N' '), CHAR(9), N' '), N'')
        + N'|claves=' + ISNULL(STUFF((SELECT N',' COLLATE DATABASE_DEFAULT + c2.name + CASE WHEN ic.is_descending_key = 1 THEN N':DESC' ELSE N':ASC' END
            FROM sys.index_columns ic JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id
            WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0 ORDER BY ic.key_ordinal FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|incluidas=' + ISNULL(STUFF((SELECT N',' COLLATE DATABASE_DEFAULT + c2.name
            FROM sys.index_columns ic JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id
            WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1 ORDER BY ic.key_ordinal FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.indexes i ON i.object_id = o.object_id
    WHERE i.name IS NOT NULL
    UNION ALL
    SELECT CAST(
        N'FK|' COLLATE DATABASE_DEFAULT + CASE WHEN fk.name LIKE N'FK__%' THEN N'<SYSTEM_FK>' ELSE fk.name END
        + N'|padre=' + sp.name + N'.' + tp.name
        + N'|columnas=' + ISNULL(STUFF((SELECT N',' COLLATE DATABASE_DEFAULT + c.name FROM sys.foreign_key_columns fkc JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id WHERE fkc.constraint_object_id = fk.object_id ORDER BY fkc.constraint_column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|referencia=' + sr.name + N'.' + tr.name
        + N'|columnas_ref=' + ISNULL(STUFF((SELECT N',' COLLATE DATABASE_DEFAULT + c.name FROM sys.foreign_key_columns fkc JOIN sys.columns c ON c.object_id = fkc.referenced_object_id AND c.column_id = fkc.referenced_column_id WHERE fkc.constraint_object_id = fk.object_id ORDER BY fkc.constraint_column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|delete=' + fk.delete_referential_action_desc + N'|update=' + fk.update_referential_action_desc
        + N'|disabled=' + CONVERT(nvarchar(1), fk.is_disabled) + N'|not_trusted=' + CONVERT(nvarchar(1), fk.is_not_trusted)
        AS nvarchar(max)) AS Linea
    FROM sys.foreign_keys fk
    JOIN sys.tables tp ON tp.object_id = fk.parent_object_id
    JOIN sys.schemas sp ON sp.schema_id = tp.schema_id
    JOIN sys.tables tr ON tr.object_id = fk.referenced_object_id
    JOIN sys.schemas sr ON sr.schema_id = tr.schema_id
    UNION ALL
    SELECT CAST(
        N'CHECK|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName + N'.' + cc.name
        + N'|definicion=' + REPLACE(REPLACE(REPLACE(cc.definition, CHAR(13), N' '), CHAR(10), N' '), CHAR(9), N' ')
        + N'|disabled=' + CONVERT(nvarchar(1), cc.is_disabled) + N'|not_trusted=' + CONVERT(nvarchar(1), cc.is_not_trusted)
        AS nvarchar(max)) AS Linea
    FROM Obj o JOIN sys.check_constraints cc ON cc.parent_object_id = o.object_id
    UNION ALL
    SELECT CAST(
        N'PERIODO|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName + N'|inicio=' + p2.name + N'|fin=' + p1.name
        AS nvarchar(max)) AS Linea
    FROM Obj o JOIN sys.periods p ON p.object_id = o.object_id
    JOIN sys.columns p2 ON p2.object_id = p.object_id AND p2.column_id = p.start_column_id
    JOIN sys.columns p1 ON p1.object_id = p.object_id AND p1.column_id = p.end_column_id
    UNION ALL
    SELECT CAST(
        N'MODULO|' COLLATE DATABASE_DEFAULT + s.name + N'.' + o.name + N'|tipo=' + o.type_desc
        + N'|definicion=' + ISNULL(REPLACE(REPLACE(REPLACE(REPLACE(m.definition, CHAR(13), N' '), CHAR(10), N' '), CHAR(9), N' '), N'  ', N' '), N'')
        AS nvarchar(max)) AS Linea
    FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id LEFT JOIN sys.sql_modules m ON m.object_id = o.object_id
    WHERE o.is_ms_shipped = 0 AND o.type IN ('V','P','FN','IF','TF','TR')
) X
), Norm AS (
SELECT LTRIM(RTRIM(CONVERT(nvarchar(4000), Linea))) AS Linea FROM Base
UNION ALL
SELECT CONVERT(nvarchar(4000), STUFF(Linea, CHARINDEX(N'  ', Linea), 1, N'')) FROM Norm WHERE CHARINDEX(N'  ', Linea) > 0
)
SELECT @Canonical = STRING_AGG(CONVERT(nvarchar(max), Linea), NCHAR(10)) WITHIN GROUP (ORDER BY Linea) FROM Norm WHERE CHARINDEX(N'  ', Linea) = 0 OPTION (MAXRECURSION 0);
SET @FpActual = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', ISNULL(@Canonical, N'')), 2));

SELECT
    @TablasTotal AS TablasUsuario,
    @TablasNegocio AS TablasNegocio,
    @TieneVista AS VistaSolicitudesExiste,
    @TieneLoteOrigen AS LoteOrigenPresente,
    @CandidatasPresentes AS CandidatasPresentes,
    @CandidatasFaltantes AS CandidatasFaltantes,
    @ConteosMismatch AS ConteosCandidatasNoCoinciden,
    @TieneRegistro AS SchemaMigrationsExiste,
    @Version101Coherente AS Version101Coherente,
    @InicializacionReferenciaCompleta AS InicializacionReferenciaCompleta,
    @FpActual AS HuellaEstructuralActual,
    @EsperadoFingerprint AS HuellaBaseline101Certificada,
    CASE WHEN @FpActual = @EsperadoFingerprint THEN 1 ELSE 0 END AS CoincideEstructuraCertificada;
DROP TABLE #Reg;
GO
