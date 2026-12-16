/* ============================================================================
   01 - Huella estructural canonica de una base (SOLO LECTURA)
   ----------------------------------------------------------------------------
   Salida: una linea por objeto/propiedad, ordenada y normalizada, apta para
   comparar dos bases con db/verification/compare-structure.ps1.
   Incluye: tablas, columnas, identidades, defaults, indices, PK/UQ, FK,
   CHECK, vistas/modulos SQL y configuracion temporal (SYSTEM_VERSIONING).
   No incluye datos, permisos, usuarios ni valores de secretos.
   ========================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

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
SELECT Linea FROM Norm WHERE CHARINDEX(N'  ', Linea) = 0 ORDER BY Linea OPTION (MAXRECURSION 0);
GO
