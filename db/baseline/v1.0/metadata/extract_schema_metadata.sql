/* ============================================================================
   Extracción de metadatos de SOLO LECTURA para el baseline v1.0.

   Objetivo:
     Obtener el esquema real de PRODUCCIÓN (o del entorno autorizado que
     represente el corte productivo) sin leer datos de negocio.

   Seguridad:
     - Solo consulta catálogos del sistema (sys.*) y definiciones de módulos.
     - No ejecuta DDL ni DML.
     - No lee tablas de usuarios/empleados/vacaciones.
     - Puede ejecutarse con un login de solo lectura.

   Uso sugerido:
     sqlcmd -S <servidor> -d <base> -E -C -b -i extract_schema_metadata.sql -o metadata_produccion.txt

   Entregar únicamente el archivo de salida al responsable técnico.
   No adjuntar cadenas de conexión ni credenciales.
   ========================================================================== */
SET NOCOUNT ON;

PRINT '=== SECTION|DATABASE ===';
SELECT
    DB_NAME() AS DatabaseName,
    d.compatibility_level,
    d.collation_name,
    d.recovery_model_desc,
    d.state_desc,
    d.is_read_committed_snapshot_on,
    d.snapshot_isolation_state_desc,
    d.containment_desc
FROM sys.databases AS d
WHERE d.name = DB_NAME();

PRINT '=== SECTION|SCHEMAS ===';
SELECT s.schema_id, s.name AS schema_name, p.name AS principal_name
FROM sys.schemas AS s
LEFT JOIN sys.database_principals AS p ON p.principal_id = s.principal_id
ORDER BY s.name;

PRINT '=== SECTION|TABLES ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    t.create_date,
    t.modify_date,
    t.is_memory_optimized,
    t.temporal_type_desc,
    t.lock_escalation_desc
FROM sys.tables AS t
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
ORDER BY s.name, t.name;

PRINT '=== SECTION|COLUMNS ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    c.column_id,
    c.name AS column_name,
    ty.name AS type_name,
    c.max_length,
    c.precision,
    c.scale,
    c.collation_name,
    c.is_nullable,
    c.is_identity,
    ic.seed_value,
    ic.increment_value,
    c.is_computed,
    cc.definition AS computed_definition,
    c.is_rowguidcol,
    c.is_filestream,
    c.generated_always_type_desc,
    dc.name AS default_constraint,
    dc.definition AS default_definition
FROM sys.columns AS c
JOIN sys.tables AS t ON t.object_id = c.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.identity_columns AS ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
LEFT JOIN sys.computed_columns AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
ORDER BY s.name, t.name, c.column_id;

PRINT '=== SECTION|PRIMARY_KEYS_UNIQUE_CONSTRAINTS ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    i.name AS index_name,
    CASE WHEN i.is_primary_key = 1 THEN 'PK' ELSE 'UQ' END AS kind,
    c.name AS column_name,
    ic.key_ordinal,
    ic.is_descending_key
FROM sys.indexes AS i
JOIN sys.tables AS t ON t.object_id = i.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.is_primary_key = 1 OR i.is_unique_constraint = 1
ORDER BY s.name, t.name, i.name, ic.key_ordinal;

PRINT '=== SECTION|FOREIGN_KEYS ===';
SELECT
    fk.name AS foreign_key_name,
    ps.name AS parent_schema,
    pt.name AS parent_table,
    pc.name AS parent_column,
    rs.name AS referenced_schema,
    rt.name AS referenced_table,
    rc.name AS referenced_column,
    fkc.constraint_column_id,
    fk.delete_referential_action_desc,
    fk.update_referential_action_desc,
    fk.is_disabled,
    fk.is_not_trusted
FROM sys.foreign_keys AS fk
JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
JOIN sys.tables AS pt ON pt.object_id = fk.parent_object_id
JOIN sys.schemas AS ps ON ps.schema_id = pt.schema_id
JOIN sys.columns AS pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
JOIN sys.tables AS rt ON rt.object_id = fk.referenced_object_id
JOIN sys.schemas AS rs ON rs.schema_id = rt.schema_id
JOIN sys.columns AS rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
ORDER BY ps.name, pt.name, fk.name, fkc.constraint_column_id;

PRINT '=== SECTION|INDEXES ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    i.name AS index_name,
    i.type_desc,
    i.is_unique,
    i.is_primary_key,
    i.is_unique_constraint,
    i.has_filter,
    i.filter_definition,
    i.fill_factor,
    i.is_padded,
    i.allow_row_locks,
    i.allow_page_locks,
    c.name AS column_name,
    ic.key_ordinal,
    ic.is_descending_key,
    ic.is_included_column
FROM sys.indexes AS i
JOIN sys.tables AS t ON t.object_id = i.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
LEFT JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
LEFT JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.type > 0 AND i.name IS NOT NULL
ORDER BY s.name, t.name, i.name, ic.is_included_column, ic.key_ordinal;

PRINT '=== SECTION|CHECK_CONSTRAINTS ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    ck.name AS check_name,
    ck.definition,
    ck.is_disabled,
    ck.is_not_trusted,
    ck.create_date,
    ck.modify_date
FROM sys.check_constraints AS ck
JOIN sys.tables AS t ON t.object_id = ck.parent_object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
ORDER BY s.name, t.name, ck.name;

PRINT '=== SECTION|DEFAULT_CONSTRAINTS ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    c.name AS column_name,
    dc.name AS default_name,
    dc.definition,
    dc.is_system_named
FROM sys.default_constraints AS dc
JOIN sys.tables AS t ON t.object_id = dc.parent_object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
JOIN sys.columns AS c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
ORDER BY s.name, t.name, c.column_id;

PRINT '=== SECTION|VIEWS ===';
SELECT
    s.name AS schema_name,
    v.name AS view_name,
    v.create_date,
    v.modify_date,
    OBJECT_DEFINITION(v.object_id) AS definition
FROM sys.views AS v
JOIN sys.schemas AS s ON s.schema_id = v.schema_id
ORDER BY s.name, v.name;

PRINT '=== SECTION|PROCEDURES ===';
SELECT
    s.name AS schema_name,
    p.name AS procedure_name,
    p.create_date,
    p.modify_date,
    OBJECT_DEFINITION(p.object_id) AS definition
FROM sys.procedures AS p
JOIN sys.schemas AS s ON s.schema_id = p.schema_id
ORDER BY s.name, p.name;

PRINT '=== SECTION|FUNCTIONS ===';
SELECT
    s.name AS schema_name,
    o.name AS function_name,
    o.type_desc,
    o.create_date,
    o.modify_date,
    OBJECT_DEFINITION(o.object_id) AS definition
FROM sys.objects AS o
JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.type IN ('FN','IF','TF','FS','FT')
ORDER BY s.name, o.name;

PRINT '=== SECTION|TRIGGERS ===';
SELECT
    s.name AS schema_name,
    t.name AS table_name,
    tr.name AS trigger_name,
    tr.is_disabled,
    tr.is_instead_of_trigger,
    OBJECT_DEFINITION(tr.object_id) AS definition
FROM sys.triggers AS tr
JOIN sys.objects AS o ON o.object_id = tr.parent_id
JOIN sys.tables AS t ON t.object_id = o.object_id
JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE tr.parent_class = 1
ORDER BY s.name, t.name, tr.name;

PRINT '=== SECTION|SEQUENCES ===';
SELECT
    s.name AS schema_name,
    sq.name AS sequence_name,
    ty.name AS type_name,
    sq.start_value,
    sq.increment,
    sq.minimum_value,
    sq.maximum_value,
    sq.is_cycling,
    sq.is_cached,
    sq.cache_size
FROM sys.sequences AS sq
JOIN sys.schemas AS s ON s.schema_id = sq.schema_id
JOIN sys.types AS ty ON ty.user_type_id = sq.user_type_id
ORDER BY s.name, sq.name;

PRINT '=== SECTION|TABLE_TYPES ===';
SELECT
    s.name AS schema_name,
    tt.name AS table_type_name,
    c.name AS column_name,
    ty.name AS type_name,
    c.max_length,
    c.precision,
    c.scale,
    c.is_nullable
FROM sys.table_types AS tt
JOIN sys.schemas AS s ON s.schema_id = tt.schema_id
JOIN sys.columns AS c ON c.object_id = tt.type_table_object_id
JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
ORDER BY s.name, tt.name, c.column_id;

PRINT '=== SECTION|SYNONYMS ===';
SELECT s.name AS schema_name, sy.name AS synonym_name, sy.base_object_name
FROM sys.synonyms AS sy
JOIN sys.schemas AS s ON s.schema_id = sy.schema_id
ORDER BY s.name, sy.name;

PRINT '=== SECTION|EXTENDED_PROPERTIES ===';
SELECT
    ep.class_desc,
    OBJECT_SCHEMA_NAME(ep.major_id) AS schema_name,
    OBJECT_NAME(ep.major_id) AS object_name,
    ep.name AS property_name,
    CONVERT(nvarchar(max), ep.value) AS property_value
FROM sys.extended_properties AS ep
ORDER BY ep.class_desc, schema_name, object_name, ep.name;

PRINT '=== SECTION|SQL_DEPENDENCIES ===';
SELECT
    OBJECT_SCHEMA_NAME(d.referencing_id) AS referencing_schema,
    OBJECT_NAME(d.referencing_id) AS referencing_object,
    d.referenced_schema_name,
    d.referenced_entity_name,
    d.referenced_id,
    d.is_schema_bound_reference
FROM sys.sql_expression_dependencies AS d
ORDER BY referencing_schema, referencing_object, d.referenced_entity_name;

PRINT '=== SECTION|END ===';
