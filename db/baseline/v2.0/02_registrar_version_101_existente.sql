-- =============================================================================
-- 02 - ADOPCION SEGURA DE VERSION 101 PARA UNA BASE EXISTENTE NORMALIZADA
-- =============================================================================
-- Uso: SOLO en una base existente que ya tenga aplicado el corte 101
--      (preferentemente con el ejecutor protegido de Fase 5).
-- Requiere: sqlcmd -b -v AdoptionChecksumSha256=<SHA-256 hexadecimal de 64 caracteres de este archivo>
-- Evidencia: exactamente las 70 tablas normalizadas, vista, sin LoteOrigen,
--            sin residuales, huella estructural canonica igual al Baseline 101
--            y datos de referencia con identidades/natural keys completas.
-- Concurrencia: lock exclusivo IBR.SchemaMigrations dentro de la transaccion,
--            con revalidacion del registro y del esquema bajo el lock.
-- No crea ni modifica tablas de negocio. Si 101 ya existe debe ser ADOPTION
-- compatible (mismo script y checksum) y el esquema debe seguir siendo equivalente;
-- en ese caso es no-op. Cualquier otra version existente se rechaza.
-- =============================================================================
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @ChecksumRaw nvarchar(128) = LOWER(LTRIM(RTRIM(N'$(AdoptionChecksumSha256)')));
IF LEN(@ChecksumRaw) <> 64 OR @ChecksumRaw LIKE N'%[^0-9a-f]%'
    THROW 51331, 'Debes pasar -v AdoptionChecksumSha256=<SHA-256 hexadecimal de 64 caracteres del archivo definitivo>.', 1;
DECLARE @Checksum char(64) = CONVERT(char(64), @ChecksumRaw);
DECLARE @ExpectedFingerprint char(64) = 'c2d60ffdb9ff0ae0df8b6dba57fac971695639ad7256edb5ca473c2c8ef591c7';
DECLARE @FpActual char(64) = NULL;
DECLARE @Canonical nvarchar(max) = NULL;

DECLARE @Esperadas TABLE (Tabla sysname NOT NULL PRIMARY KEY);
INSERT @Esperadas (Tabla) VALUES
    (N'Acuerdos_Compra'),
    (N'Areas'),
    (N'Cargos'),
    (N'Cargos_Areas'),
    (N'CesadoProceso'),
    (N'CesadoProcesoActivos'),
    (N'CesadoProcesoHistorial'),
    (N'Companies'),
    (N'Convenios_Acumulacion'),
    (N'EmpleadoPeriodos'),
    (N'Empleados'),
    (N'Indicadores_Ciclo_Captura'),
    (N'Indicadores_Ciclo_Excepcion'),
    (N'Indicadores_Ciclo_Necesidad_Detalle'),
    (N'Indicadores_Objetivos'),
    (N'Indicadores_PoliticaVencidos'),
    (N'Indicadores_Snapshot_Mensual'),
    (N'IntegrationConnections'),
    (N'IntegrationEndpoints'),
    (N'IntegrationFlowRuns'),
    (N'IntegrationFlowRunSteps'),
    (N'IntegrationFlows'),
    (N'IntegrationFlowSteps'),
    (N'IntegrationRuns'),
    (N'IntegrationSchedulerHeartbeat'),
    (N'Log_Impersonation'),
    (N'MPAV_Auditoria'),
    (N'MPAV_Bloques'),
    (N'MPAV_Config'),
    (N'MPAV_Periodos'),
    (N'Notificaciones_Log'),
    (N'Permissions'),
    (N'Planificacion_Conciliacion_Log'),
    (N'Planificacion_Envios'),
    (N'Planificacion_Envios_Detalle'),
    (N'Planificacion_Vacaciones'),
    (N'Portal_Notificaciones'),
    (N'PortalExternoAcceso'),
    (N'PortalExternoConsultaLog'),
    (N'Portals'),
    (N'PortalSections'),
    (N'Remuneraciones_Historico_Auditoria'),
    (N'Roles'),
    (N'Solicitud_Asignaciones'),
    (N'Solicitudes_Vacaciones'),
    (N'SyncBukLog'),
    (N'TrasladoActivos'),
    (N'TrasladoActivosHistorial'),
    (N'UserPortals'),
    (N'Usuarios'),
    (N'Usuarios_Roles'),
    (N'Vacaciones_Alertas'),
    (N'Vacaciones_Alertas_Detalle'),
    (N'Vacaciones_ApiBuk'),
    (N'Vacaciones_Cierres'),
    (N'Vacaciones_Consolidacion_Evidencia'),
    (N'Vacaciones_Consolidacion_Seguimiento'),
    (N'Vacaciones_Definitions'),
    (N'Vacaciones_Fraccionamiento_Atribucion'),
    (N'Vacaciones_Fraccionamiento_Atribucion_Historial'),
    (N'Vacaciones_Fraccionamiento_Politica'),
    (N'Vacaciones_Fraccionamiento_Politica_Historial'),
    (N'Vacaciones_LedgerFinal'),
    (N'Vacaciones_Movimientos'),
    (N'Vacaciones_Notificaciones'),
    (N'ZohoKardex'),
    (N'ZohoKardexDetalle'),
    (N'ZohoKardexHistorial'),
    (N'ZohoSyncEstado'),
    (N'ZohoSyncLog');

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock
        @Resource = N'IBR.SchemaMigrations',
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 60000;
    IF @LockResult < 0
        THROW 51332, 'No se pudo adquirir el lock exclusivo IBR.SchemaMigrations para la adopcion.', 1;

    -- 1) Revalidacion del registro bajo lock (idempotencia / incompatibilidad).
    IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NOT NULL
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM dbo.SchemaMigrations)
            THROW 51320, 'SchemaMigrations existe vacia: estado parcial/incompatible; revision manual.', 1;
        IF EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE Version <> 101)
            THROW 51320, 'SchemaMigrations contiene versiones distintas de 101; la adopcion no aplica y se rechaza.', 1;
        IF EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE Version = 101)
        BEGIN
            IF NOT EXISTS
            (
                SELECT 1 FROM dbo.SchemaMigrations
                WHERE Version = 101 AND Kind = 'ADOPTION'
                  AND ScriptName = N'02_registrar_version_101_existente.sql'
                  AND ChecksumSha256 = @Checksum
            )
                THROW 51320, 'La version 101 existente es incompatible (Kind, ScriptName o Checksum distintos); no se modifica.', 1;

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
SET @FpActual = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @Canonical), 2));
            IF @FpActual <> @ExpectedFingerprint
                THROW 51330, 'La base con version 101 registrada no es estructuralmente equivalente al Baseline 101; revision manual.', 1;

            ROLLBACK TRANSACTION;
            PRINT N'La version 101 ya esta registrada de forma compatible y el esquema es equivalente; no se modifica.';
            RETURN;
        END;
    END;

    -- 2) Validaciones definitivas de esquema (bajo lock).
    IF (SELECT COUNT(*) FROM @Esperadas) <> 70
        THROW 51321, 'Inventario interno de adopcion invalido: se esperaban 70 tablas.', 1;

    IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0 AND name <> N'SchemaMigrations') <> 70
        THROW 51322, 'La base no tiene exactamente 70 tablas de negocio normalizadas; no se registra version 101 sin evidencia.', 1;

    IF EXISTS
    (
        SELECT t.name FROM sys.tables t
        WHERE t.is_ms_shipped = 0 AND t.name <> N'SchemaMigrations'
          AND NOT EXISTS (SELECT 1 FROM @Esperadas e WHERE e.Tabla = t.name)
    )
        THROW 51323, 'Existen tablas no esperadas en el esquema normalizado; adopcion abortada.', 1;

    IF EXISTS
    (
        SELECT e.Tabla FROM @Esperadas e
        WHERE OBJECT_ID(N'dbo.' + e.Tabla, N'U') IS NULL
    )
        THROW 51324, 'Falta una tabla esperada del esquema normalizado; adopcion abortada.', 1;

    IF COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NOT NULL
        THROW 51325, 'LoteOrigen sigue presente: el script 101 no esta aplicado; adopcion abortada.', 1;

    IF OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio', N'V') IS NULL
        THROW 51326, 'Falta la vista vw_Solicitudes_Vacaciones_Limpio; adopcion abortada.', 1;

    IF EXISTS
    (
        SELECT 1 FROM sys.tables
        WHERE is_ms_shipped = 0
          AND (name LIKE N'Backup_Corte20261214[_]%'
               OR name IN (N'Remapeo_Lotes', N'Vacaciones_Movimientos_Temp', N'Vacaciones_LedgerFinal_Temp',
                           N'Solicitud_Asignaciones_Temp', N'Convenios_Acumulacion_Temp', N'Acuerdos_Compra_Temp',
                           N'Vacaciones_Apertura_Reemplazos', N'Vacaciones_Apertura_Reemplazos_Historico',
                           N'Vacaciones_LedgerFinal_Historico'))
    )
        THROW 51327, 'Existen tablas residuales/backup del corte 100; adopcion abortada.', 1;

    IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.SchemaMigrations
        (
            Version                       INT           NOT NULL,
            ScriptName                    NVARCHAR(260) NOT NULL,
            Kind                          VARCHAR(20)   NOT NULL,
            ChecksumSha256                CHAR(64)      NOT NULL,
            AppliedAtUtc                  DATETIME2(7)  NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedAt DEFAULT (SYSUTCDATETIME()),
            AppliedBy                     NVARCHAR(128) NOT NULL CONSTRAINT DF_SchemaMigrations_AppliedBy DEFAULT (SUSER_SNAME()),
            Notes                         NVARCHAR(500) NULL,
            ReferenceDataVersion          INT           NULL,
            ReferenceDataInitializedAtUtc DATETIME2(7)  NULL,
            ReferenceDataInitializedBy    NVARCHAR(128) NULL,
            CONSTRAINT PK_SchemaMigrations PRIMARY KEY CLUSTERED (Version),
            CONSTRAINT CK_SchemaMigrations_Version CHECK (Version > 0),
            CONSTRAINT CK_SchemaMigrations_Kind CHECK (Kind IN ('BASELINE','ADOPTION','INCREMENTAL')),
            CONSTRAINT CK_SchemaMigrations_Checksum CHECK (LEN(ChecksumSha256) = 64 AND ChecksumSha256 NOT LIKE '%[^0-9a-f]%'),
            CONSTRAINT CK_SchemaMigrations_RefData CHECK
            (
                (ReferenceDataVersion IS NULL AND ReferenceDataInitializedAtUtc IS NULL AND ReferenceDataInitializedBy IS NULL)
                OR (ReferenceDataVersion > 0 AND ReferenceDataInitializedAtUtc IS NOT NULL AND ReferenceDataInitializedBy IS NOT NULL)
            )
        );
    END;

    -- 3) Equivalencia estructural real frente al Baseline 101 (reutiliza 01_estructura_canonica.sql).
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
SET @FpActual = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @Canonical), 2));
    IF @FpActual <> @ExpectedFingerprint
        THROW 51330, 'La estructura de la base no es equivalente al Baseline 101 (columnas, tipos, nulabilidad, restricciones, indices, FK, vista, temporalidad o modulos); adopcion abortada.', 1;

    -- 4) Identidades/claves naturales de referencia completas (no solo conteos).
    IF (SELECT COUNT(*) FROM dbo.[Roles] WHERE (RoleID = 1 AND RoleName = N'System_Admin') OR (RoleID = 2 AND RoleName = N'Area_Manager') OR (RoleID = 3 AND RoleName = N'Collaborator')) <> 3 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Roles.', 1;
IF (SELECT COUNT(*) FROM dbo.[Companies] WHERE (CompanyID = 2 AND RUC = N'20552836481') OR (CompanyID = 3 AND RUC = N'20606155531') OR (CompanyID = 4 AND RUC = N'20552836482')) <> 3 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Companies.', 1;
IF (SELECT COUNT(*) FROM dbo.[Portals] WHERE (PortalId = 2 AND Code = N'gestion-maestros') OR (PortalId = 4 AND Code = N'control-vacaciones') OR (PortalId = 5 AND Code = N'remuneraciones') OR (PortalId = 6 AND Code IS NULL)) <> 4 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Portals.', 1;
IF (SELECT COUNT(*) FROM dbo.[PortalSections] WHERE (SectionId = 2 AND PortalId = 2 AND Route = N'/admin/permisos') OR (SectionId = 3 AND PortalId = 2 AND Route = N'/admin/roles') OR (SectionId = 5 AND PortalId = 2 AND Route = N'/admin/portales') OR (SectionId = 6 AND PortalId = 2 AND Route = N'/admin/secciones') OR (SectionId = 7 AND PortalId = 2 AND Route = N'/admin/areas') OR (SectionId = 8 AND PortalId = 2 AND Route = N'/admin/cargos') OR (SectionId = 10 AND PortalId = 2 AND Route = N'/admin/empresas') OR (SectionId = 11 AND PortalId = 2 AND Route = N'/admin/empleados') OR (SectionId = 12 AND PortalId = 2 AND Route = N'/admin/usuarios-app') OR (SectionId = 15 AND PortalId = 4 AND Route = N'/control-vacaciones/dashboard') OR (SectionId = 16 AND PortalId = 4 AND Route = N'/control-vacaciones/planificacion') OR (SectionId = 19 AND PortalId = 4 AND Route = N'/control-vacaciones/configuracion') OR (SectionId = 21 AND PortalId = 4 AND Route = N'/control-vacaciones/excepciones') OR (SectionId = 22 AND PortalId = 2 AND Route = N'/admin/conexiones') OR (SectionId = 23 AND PortalId = 2 AND Route = N'/admin/endpoints') OR (SectionId = 25 AND PortalId = 4 AND Route = N'/control-vacaciones/indicadores') OR (SectionId = 26 AND PortalId = 5 AND Route = N'/remuneraciones/vacaciones') OR (SectionId = 27 AND PortalId = 2 AND Route = N'/admin/base-maestra') OR (SectionId = 28 AND PortalId = 5 AND Route = N'/remuneraciones/saldos') OR (SectionId = 29 AND PortalId = 5 AND Route = N'/remuneraciones/indicadores') OR (SectionId = 31 AND PortalId = 5 AND Route = N'/remuneraciones/conciliaciones') OR (SectionId = 32 AND PortalId = 4 AND Route = N'/control-vacaciones/alertas') OR (SectionId = 33 AND PortalId = 6 AND Route = N'/ceses/dashboard') OR (SectionId = 34 AND PortalId = 6 AND Route = N'/ceses/expedientes') OR (SectionId = 35 AND PortalId = 6 AND Route = N'/ceses/registrar') OR (SectionId = 36 AND PortalId = 6 AND Route = N'/ceses/conciliacion') OR (SectionId = 37 AND PortalId = 6 AND Route = N'/ceses/activos') OR (SectionId = 38 AND PortalId = 6 AND Route = N'/ceses/liquidaciones') OR (SectionId = 39 AND PortalId = 6 AND Route = N'/ceses/auditoria') OR (SectionId = 40 AND PortalId = 6 AND Route = N'/ceses/configuracion') OR (SectionId = 41 AND PortalId = 5 AND Route = N'/remuneraciones/gestion-alertas')) <> 31 THROW 51334, 'Datos de referencia incompletos o identidad invalida en PortalSections.', 1;
IF (SELECT COUNT(*) FROM dbo.[Vacaciones_Definitions] WHERE (DefinitionID = 8 AND Code = N'general') OR (DefinitionID = 9 AND Code = N'mype_practica') OR (DefinitionID = 10 AND Code = N'tiempo_parcial') OR (DefinitionID = 11 AND Code = N'dias_administrativos') OR (DefinitionID = 12 AND Code = N'tiempo_parcial_ibr_peru_s_a') OR (DefinitionID = 13 AND Code = N'tiempo_parcial_way_peru_s_a_c') OR (DefinitionID = 16 AND Code = N'politica_legales_vencidas')) <> 7 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Vacaciones_Definitions.', 1;
IF (SELECT COUNT(*) FROM dbo.[MPAV_Config] WHERE (Id = 1 AND BloqueA = 7 AND BloqueB = 8)) <> 1 THROW 51334, 'Datos de referencia incompletos o identidad invalida en MPAV_Config.', 1;
IF (SELECT COUNT(*) FROM dbo.[Indicadores_PoliticaVencidos] WHERE (PoliticaID = 1 AND VigenteDesde = CONVERT(date, '2026-12-01', 23) AND Politica = N'C')) <> 1 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Indicadores_PoliticaVencidos.', 1;
IF (SELECT COUNT(*) FROM dbo.[Indicadores_Objetivos] WHERE (VigenteDesde = CONVERT(date, '2026-12-01', 23) AND ObjetivoPlanificacion = 100.00 AND ObjetivoRegistroBuk = 95.00 AND ObjetivoGoce = 50.00)) <> 1 THROW 51334, 'Datos de referencia incompletos o identidad invalida en Indicadores_Objetivos.', 1;
IF (SELECT COUNT(*) FROM dbo.[IntegrationConnections] WHERE (ConnectionID = 1 AND ConnectionName = N'BukPeru' AND Provider = N'Buk') OR (ConnectionID = 2 AND ConnectionName = N'Sistema (interno)' AND Provider = N'Internal')) <> 2 THROW 51334, 'Datos de referencia incompletos o identidad invalida en IntegrationConnections.', 1;
IF (SELECT COUNT(*) FROM dbo.[IntegrationEndpoints] WHERE (EndpointID = 1 AND ConnectionID = 1 AND Code = N'companies') OR (EndpointID = 2 AND ConnectionID = 1 AND Code = N'vacation-employee') OR (EndpointID = 3 AND ConnectionID = 1 AND Code = N'vacations') OR (EndpointID = 4 AND ConnectionID = 1 AND Code = N'vacation-definitions') OR (EndpointID = 5 AND ConnectionID = 2 AND Code = N'indicators-snapshot') OR (EndpointID = 6 AND ConnectionID = 1 AND Code = N'employees') OR (EndpointID = 7 AND ConnectionID = 1 AND Code = N'employees-history') OR (EndpointID = 8 AND ConnectionID = 2 AND Code = N'vacation-alerts-generate') OR (EndpointID = 9 AND ConnectionID = 2 AND Code = N'vacation-alerts-send') OR (EndpointID = 10 AND ConnectionID = 2 AND Code = N'ceses-autosync') OR (EndpointID = 11 AND ConnectionID = 1 AND Code = N'vacation-consolidation') OR (EndpointID = 12 AND ConnectionID = 2 AND Code = N'indicators-opening') OR (EndpointID = 13 AND ConnectionID = 2 AND Code = N'cache-refresh')) <> 13 THROW 51334, 'Datos de referencia incompletos o identidad invalida en IntegrationEndpoints.', 1;
IF (SELECT COUNT(*) FROM dbo.[IntegrationFlows] WHERE (FlowID = 1 AND CronExpression = N'0 3 * * *')) <> 1 THROW 51334, 'Datos de referencia incompletos o identidad invalida en IntegrationFlows.', 1;
IF (SELECT COUNT(*) FROM dbo.[IntegrationFlowSteps] WHERE (FlowStepID = 1 AND FlowID = 1 AND EndpointID = 6 AND StepOrder = 1) OR (FlowStepID = 2 AND FlowID = 1 AND EndpointID = 3 AND StepOrder = 2)) <> 2 THROW 51334, 'Datos de referencia incompletos o identidad invalida en IntegrationFlowSteps.', 1;

    -- 5) Registro de adopcion + marcador de inicializacion de referencia.
    INSERT dbo.SchemaMigrations
        (Version, ScriptName, Kind, ChecksumSha256, Notes,
         ReferenceDataVersion, ReferenceDataInitializedAtUtc, ReferenceDataInitializedBy)
    VALUES
        (101, N'02_registrar_version_101_existente.sql', 'ADOPTION', @Checksum,
         N'Registro de version 101 en base existente normalizada, previa verificacion de equivalencia estructural y referencia.',
         101, SYSUTCDATETIME(), SUSER_SNAME());

    IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0) <> 71
        THROW 51328, 'Postvalidacion de adopcion: se esperaban 70 tablas de negocio + SchemaMigrations.', 1;

    IF (SELECT COUNT(*) FROM dbo.SchemaMigrations
        WHERE Version = 101 AND Kind = 'ADOPTION' AND ChecksumSha256 = @Checksum
          AND ReferenceDataVersion = 101 AND ReferenceDataInitializedAtUtc IS NOT NULL
          AND ReferenceDataInitializedBy IS NOT NULL) <> 1
        THROW 51329, 'Postvalidacion de adopcion: version 101 o inicializacion de referencia no registrada correctamente.', 1;

    COMMIT TRANSACTION;
    PRINT N'ADOPCION 101 OK: 70 tablas de negocio, equivalencia estructural y referencia verificadas + SchemaMigrations(101, ADOPTION).';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO