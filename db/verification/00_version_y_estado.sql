/* ============================================================================
   00 - Diagnostico de version, estado y ruta recomendada (SOLO LECTURA)
   Uso: sqlcmd -S <servidor> -d <base> -E -C -b -i db/verification/00_version_y_estado.sql
   Sin READ UNCOMMITTED. Fecha UTC con SYSUTCDATETIME(). No modifica la base.
   ========================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

DECLARE @TablasNegocio int = (
    SELECT COUNT(*) FROM sys.tables
    WHERE is_ms_shipped = 0 AND name <> N'SchemaMigrations');
DECLARE @TablasTotal int = (
    SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0);
DECLARE @TieneVista bit = CASE WHEN OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio', N'V') IS NULL THEN 0 ELSE 1 END;
DECLARE @TieneLoteOrigen bit = CASE WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NULL THEN 0 ELSE 1 END;
DECLARE @Residuales int = (
    SELECT COUNT(*) FROM sys.tables
    WHERE is_ms_shipped = 0
      AND (name LIKE N'Backup_Corte20261214[_]%'
           OR name IN (N'Remapeo_Lotes', N'Vacaciones_Movimientos_Temp', N'Vacaciones_LedgerFinal_Temp',
                       N'Solicitud_Asignaciones_Temp', N'Convenios_Acumulacion_Temp', N'Acuerdos_Compra_Temp',
                       N'Vacaciones_Apertura_Reemplazos', N'Vacaciones_Apertura_Reemplazos_Historico',
                       N'Vacaciones_LedgerFinal_Historico')));
DECLARE @TieneRegistro bit = CASE WHEN OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL THEN 0 ELSE 1 END;
DECLARE @ExpectedFingerprint char(64) = 'c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7';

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

    DECLARE @sqlLectura nvarchar(max);
    IF @ColumnasCompletas = 1
        SET @sqlLectura = N'INSERT #Reg (Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,ReferenceDataVersion,ReferenceDataInitializedAtUtc,ReferenceDataInitializedBy,ColumnasCompletas)
            SELECT Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,ReferenceDataVersion,ReferenceDataInitializedAtUtc,ReferenceDataInitializedBy,1 FROM dbo.SchemaMigrations;';
    ELSE
        SET @sqlLectura = N'INSERT #Reg (Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,ReferenceDataVersion,ReferenceDataInitializedAtUtc,ReferenceDataInitializedBy,ColumnasCompletas)
            SELECT Version,ScriptName,Kind,ChecksumSha256,AppliedAtUtc,AppliedBy,Notes,NULL,NULL,NULL,0 FROM dbo.SchemaMigrations;';
    EXEC sp_executesql @sqlLectura;
END;

DECLARE @MaxVersion int = NULL, @MinVersion int = NULL, @CountVersiones int = 0;
DECLARE @Kind101 varchar(20) = NULL, @Checksum101 char(64) = NULL;
DECLARE @Version101 int = 0, @RefVersion101 int = NULL, @RefAt101 datetime2(7) = NULL, @RefBy101 nvarchar(128) = NULL;
DECLARE @VersionesInvalidas int = 0, @ChecksumsInvalidos int = 0, @SaltosSecuencia int = 0;
DECLARE @Version101Coherente bit = 0, @InicializacionReferenciaCompleta bit = 0, @RegistroIncoherente bit = 0;
DECLARE @EstructuraBloque101Compatible int = NULL;

IF @TieneRegistro = 1
BEGIN
    SELECT @MaxVersion = MAX(Version), @MinVersion = MIN(Version), @CountVersiones = COUNT(*) FROM #Reg;
    SELECT @Version101 = COUNT(*),
           @Kind101 = MAX(CASE WHEN Version = 101 THEN Kind END),
           @Checksum101 = MAX(CASE WHEN Version = 101 THEN ChecksumSha256 END),
           @RefVersion101 = MAX(CASE WHEN Version = 101 THEN ReferenceDataVersion END),
           @RefAt101 = MAX(CASE WHEN Version = 101 THEN ReferenceDataInitializedAtUtc END),
           @RefBy101 = MAX(CASE WHEN Version = 101 THEN ReferenceDataInitializedBy END)
    FROM #Reg WHERE Version = 101;

    IF @ColumnasCompletas = 1
    BEGIN
        SELECT @VersionesInvalidas = COUNT(*) FROM #Reg
        WHERE Version <= 0 OR AppliedAtUtc IS NULL OR AppliedBy IS NULL OR LTRIM(RTRIM(AppliedBy)) = N''
           OR ScriptName IS NULL OR LTRIM(RTRIM(ScriptName)) = N'';
        SELECT @ChecksumsInvalidos = COUNT(*) FROM #Reg
        WHERE ChecksumSha256 IS NULL OR LEN(ChecksumSha256) <> 64 OR ChecksumSha256 LIKE '%[^0-9a-fA-F]%';

        SET @Version101Coherente = CASE WHEN EXISTS
        (
            SELECT 1 FROM #Reg
            WHERE Version = 101 AND Kind IN ('BASELINE','ADOPTION')
              AND ChecksumSha256 IS NOT NULL AND LEN(ChecksumSha256) = 64
              AND ChecksumSha256 NOT LIKE '%[^0-9a-fA-F]%'
        ) THEN 1 ELSE 0 END;

        SET @InicializacionReferenciaCompleta = CASE WHEN EXISTS
        (
            SELECT 1 FROM #Reg
            WHERE Version = 101 AND ReferenceDataVersion = 101
              AND ReferenceDataInitializedAtUtc IS NOT NULL AND ReferenceDataInitializedBy IS NOT NULL
        ) THEN 1 ELSE 0 END;

        IF @MaxVersion >= 101
            SET @SaltosSecuencia = (@MaxVersion - 100) - (SELECT COUNT(*) FROM #Reg WHERE Version BETWEEN 101 AND @MaxVersion);

        IF @MinVersion < 101 OR @Version101Coherente = 0 OR @VersionesInvalidas > 0 OR @ChecksumsInvalidos > 0
           OR @SaltosSecuencia > 0 OR @ColumnasCompletas = 0
           OR EXISTS
           (
               SELECT 1 FROM #Reg
               WHERE Version = 101 AND
               (
                   (ReferenceDataVersion IS NULL AND (ReferenceDataInitializedAtUtc IS NOT NULL OR ReferenceDataInitializedBy IS NOT NULL))
                   OR (ReferenceDataVersion IS NOT NULL AND
                       (ReferenceDataInitializedAtUtc IS NULL OR ReferenceDataInitializedBy IS NULL OR ReferenceDataVersion <> 101))
               )
           )
            SET @RegistroIncoherente = 1;
    END
    ELSE
        SET @RegistroIncoherente = 1;
END;

IF @TieneRegistro = 1 AND @ColumnasCompletas = 1 AND @RegistroIncoherente = 0 AND @MaxVersion = 101
BEGIN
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
    JOIN sys.identity_columns ic ON ic.object_id = OBJECT_ID(c.SchemaName + N'.' + c.ObjectName)
        AND ic.name = c.ColumnName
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
        + N'|claves=' + ISNULL(STUFF((
            SELECT N',' COLLATE DATABASE_DEFAULT + c2.name + CASE WHEN ic.is_descending_key = 1 THEN N':DESC' ELSE N':ASC' END
            FROM sys.index_columns ic
            JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id
            WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
            ORDER BY ic.key_ordinal
            FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|incluidas=' + ISNULL(STUFF((
            SELECT N',' COLLATE DATABASE_DEFAULT + c2.name
            FROM sys.index_columns ic
            JOIN sys.columns c2 ON c2.object_id = ic.object_id AND c2.column_id = ic.column_id
            WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1
            ORDER BY ic.key_ordinal
            FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.indexes i ON i.object_id = o.object_id
    WHERE i.name IS NOT NULL

    UNION ALL

    SELECT CAST(
        N'FK|' COLLATE DATABASE_DEFAULT + CASE WHEN fk.name LIKE N'FK__%' THEN N'<SYSTEM_FK>' ELSE fk.name END
        + N'|padre=' + sp.name + N'.' + tp.name
        + N'|columnas=' + ISNULL(STUFF((
            SELECT N',' COLLATE DATABASE_DEFAULT + c.name
            FROM sys.foreign_key_columns fkc
            JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
            WHERE fkc.constraint_object_id = fk.object_id
            ORDER BY fkc.constraint_column_id
            FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|referencia=' + sr.name + N'.' + tr.name
        + N'|columnas_ref=' + ISNULL(STUFF((
            SELECT N',' COLLATE DATABASE_DEFAULT + c.name
            FROM sys.foreign_key_columns fkc
            JOIN sys.columns c ON c.object_id = fkc.referenced_object_id AND c.column_id = fkc.referenced_column_id
            WHERE fkc.constraint_object_id = fk.object_id
            ORDER BY fkc.constraint_column_id
            FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N''), N'')
        + N'|delete=' + fk.delete_referential_action_desc
        + N'|update=' + fk.update_referential_action_desc
        + N'|disabled=' + CONVERT(nvarchar(1), fk.is_disabled)
        + N'|not_trusted=' + CONVERT(nvarchar(1), fk.is_not_trusted)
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
        + N'|disabled=' + CONVERT(nvarchar(1), cc.is_disabled)
        + N'|not_trusted=' + CONVERT(nvarchar(1), cc.is_not_trusted)
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.check_constraints cc ON cc.parent_object_id = o.object_id

    UNION ALL

    SELECT CAST(
        N'PERIODO|' COLLATE DATABASE_DEFAULT + o.SchemaName + N'.' + o.ObjectName
        + N'|inicio=' + p2.name
        + N'|fin=' + p1.name
        AS nvarchar(max)) AS Linea
    FROM Obj o
    JOIN sys.periods p ON p.object_id = o.object_id
    JOIN sys.columns p2 ON p2.object_id = p.object_id AND p2.column_id = p.start_column_id
    JOIN sys.columns p1 ON p1.object_id = p.object_id AND p1.column_id = p.end_column_id

    UNION ALL

    SELECT CAST(
        N'MODULO|' COLLATE DATABASE_DEFAULT + s.name + N'.' + o.name + N'|tipo=' + o.type_desc
        + N'|definicion=' + ISNULL(REPLACE(REPLACE(REPLACE(REPLACE(m.definition, CHAR(13), N' '), CHAR(10), N' '), CHAR(9), N' '), N'  ', N' '), N'')
        AS nvarchar(max)) AS Linea
    FROM sys.objects o
    JOIN sys.schemas s ON s.schema_id = o.schema_id
    LEFT JOIN sys.sql_modules m ON m.object_id = o.object_id
    WHERE o.is_ms_shipped = 0
      AND o.type IN ('V', 'P', 'FN', 'IF', 'TF', 'TR')
) X
), Norm AS (
SELECT LTRIM(RTRIM(CONVERT(nvarchar(4000), Linea))) AS Linea FROM Base
UNION ALL
SELECT CONVERT(nvarchar(4000), STUFF(Linea, CHARINDEX(N'  ', Linea), 1, N'')) FROM Norm WHERE CHARINDEX(N'  ', Linea) > 0
)
SELECT @Canonical = STRING_AGG(CONVERT(nvarchar(max), Linea), NCHAR(10)) WITHIN GROUP (ORDER BY Linea) FROM Norm WHERE CHARINDEX(N'  ', Linea) = 0 OPTION (MAXRECURSION 0);
SET @FpActual = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', ISNULL(@Canonical, N'')), 2));
    SET @EstructuraBloque101Compatible = CASE WHEN @FpActual = @ExpectedFingerprint THEN 1 ELSE 0 END;
END;

DECLARE @Estado varchar(60) =
    CASE
        WHEN @TablasTotal = 0 THEN 'BASE_VACIA'
        WHEN @TieneRegistro = 1 THEN
            CASE
                WHEN @RegistroIncoherente = 1 THEN 'ESTADO_INCONSISTENTE_REVISION_MANUAL'
                WHEN @MaxVersion = 101 AND ISNULL(@EstructuraBloque101Compatible, 0) = 0 THEN 'ESTADO_INCONSISTENTE_REVISION_MANUAL'
                WHEN @MaxVersion = 101 AND ISNULL(@EstructuraBloque101Compatible, 0) = 1 AND @InicializacionReferenciaCompleta = 0 THEN 'INICIALIZACION_REFERENCIA_PENDIENTE'
                WHEN @TablasNegocio <> 70 OR @TieneVista = 0 OR @TieneLoteOrigen = 1 OR @Residuales <> 0 THEN 'ESTADO_INCONSISTENTE_REVISION_MANUAL'
                WHEN @MaxVersion = 101 AND ISNULL(@EstructuraBloque101Compatible, 0) = 1 AND @InicializacionReferenciaCompleta = 1 THEN 'OK_101_LISTO_PARA_INCREMENTALES'
                WHEN @MaxVersion > 101 AND @InicializacionReferenciaCompleta = 1 THEN 'OK_INCREMENTAL_VIGENTE'
                ELSE 'ESTADO_INCONSISTENTE_REVISION_MANUAL'
            END
        WHEN @TablasNegocio = 70 AND @TieneVista = 1 AND @TieneLoteOrigen = 0 AND @Residuales = 0 THEN 'EXISTENTE_ADOPCION_101'
        ELSE 'EXISTENTE_NO_NORMALIZADA_REVISAR'
    END;

DECLARE @Ruta varchar(60) =
    CASE @Estado
        WHEN 'BASE_VACIA' THEN 'A_NUEVA_BASELINE_101'
        WHEN 'OK_101_LISTO_PARA_INCREMENTALES' THEN 'INCREMENTALES_102+'
        WHEN 'OK_INCREMENTAL_VIGENTE' THEN 'INCREMENTALES_SIGUIENTE'
        WHEN 'INICIALIZACION_REFERENCIA_PENDIENTE' THEN 'INICIALIZACION_REFERENCIA_PENDIENTE'
        WHEN 'EXISTENTE_ADOPCION_101' THEN 'EXISTENTE_ADOPCION_101'
        WHEN 'ESTADO_INCONSISTENTE_REVISION_MANUAL' THEN 'ESTADO_INCONSISTENTE_REVISION_MANUAL'
        ELSE 'EXISTENTE_NO_NORMALIZADA_REVISAR'
    END;

SELECT
    DB_NAME() AS BaseDatos,
    SUSER_SNAME() AS Usuario,
    SYSUTCDATETIME() AS FechaServidorUtc,
    @TablasTotal AS TablasUsuario,
    @TablasNegocio AS TablasNegocio,
    @TieneRegistro AS SchemaMigrationsExiste,
    @ColumnasCompletas AS SchemaMigrationsColumnasOk,
    @MaxVersion AS VersionMaximaRegistrada,
    @MinVersion AS VersionMinimaRegistrada,
    @CountVersiones AS TotalVersiones,
    @Kind101 AS KindVersion101,
    @Checksum101 AS ChecksumVersion101,
    @Version101 AS FilasVersion101,
    @Version101Coherente AS Version101Coherente,
    @InicializacionReferenciaCompleta AS InicializacionReferenciaCompleta,
    @EstructuraBloque101Compatible AS EstructuraBloque101Compatible,
    @VersionesInvalidas AS VersionesInvalidas,
    @ChecksumsInvalidos AS ChecksumsInvalidos,
    @SaltosSecuencia AS SaltosSecuencia,
    @RegistroIncoherente AS RegistroIncoherente,
    @TieneVista AS VistaSolicitudesExiste,
    @TieneLoteOrigen AS LoteOrigenPresente,
    @Residuales AS TablasResidualesCorte100,
    @Estado AS Estado,
    @Ruta AS RutaRecomendada;

IF @TieneRegistro = 1
    SELECT Version, ScriptName, Kind, ChecksumSha256, AppliedAtUtc, AppliedBy, Notes,
           ReferenceDataVersion, ReferenceDataInitializedAtUtc, ReferenceDataInitializedBy
    FROM #Reg ORDER BY Version;

DROP TABLE #Reg;
GO