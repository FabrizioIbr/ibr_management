/* ============================================================================
   Fase 6 · Verificación de SOLO LECTURA de las tablas Temp de reconstrucción.
   No modifica datos ni esquema. Ejecutar antes de aplicar 84 y después para
   comprobar que el staging existente puede alojar el esquema Ledger V2.
   ========================================================================== */
SET NOCOUNT ON;

/* 1. Existencia y tamaño de las tablas Temp. */
SELECT
    t.name AS Tabla,
    CASE WHEN OBJECT_ID('dbo.' + t.name, 'U') IS NULL THEN 'NO EXISTE' ELSE 'EXISTE' END AS Estado,
    (SELECT SUM(p.rows)
       FROM sys.partitions p
      WHERE p.object_id = OBJECT_ID('dbo.' + t.name)
        AND p.index_id IN (0, 1)) AS Filas
FROM (VALUES
    ('Remapeo_Lotes'),
    ('Vacaciones_Movimientos_Temp'),
    ('Vacaciones_LedgerFinal_Temp'),
    ('Solicitud_Asignaciones_Temp'),
    ('Convenios_Acumulacion_Temp'),
    ('Acuerdos_Compra_Temp')
) AS t(name)
ORDER BY t.name;
GO

/* 2. Columnas reales, incluyendo las que agrega la migración 84. */
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.column_id,
    c.name AS Columna,
    TYPE_NAME(c.user_type_id) AS Tipo,
    c.max_length,
    c.is_nullable
FROM sys.columns c
WHERE c.object_id IN (
    OBJECT_ID('dbo.Vacaciones_Movimientos_Temp'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal_Temp'),
    OBJECT_ID('dbo.Solicitud_Asignaciones_Temp'),
    OBJECT_ID('dbo.Convenios_Acumulacion_Temp')
)
ORDER BY Tabla, c.column_id;
GO

/* 3. Índices y filtros. */
SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name AS Indice,
    i.type_desc,
    i.is_unique,
    i.has_filter,
    i.filter_definition
FROM sys.indexes i
WHERE i.object_id IN (
    OBJECT_ID('dbo.Vacaciones_Movimientos_Temp'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal_Temp'),
    OBJECT_ID('dbo.Solicitud_Asignaciones_Temp'),
    OBJECT_ID('dbo.Convenios_Acumulacion_Temp')
)
  AND i.name IS NOT NULL
ORDER BY Tabla, Indice;
GO

/* 4. FKs de las Temp: verificar que apunten a Temp/oficial según diseño. */
SELECT
    fk.name AS ForeignKey,
    OBJECT_NAME(fk.parent_object_id) AS TablaHija,
    COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS ColumnaHija,
    OBJECT_NAME(fk.referenced_object_id) AS TablaPadre,
    COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS ColumnaPadre
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
WHERE fk.parent_object_id IN (
    OBJECT_ID('dbo.Vacaciones_Movimientos_Temp'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal_Temp'),
    OBJECT_ID('dbo.Solicitud_Asignaciones_Temp'),
    OBJECT_ID('dbo.Convenios_Acumulacion_Temp')
)
ORDER BY TablaHija, ForeignKey;
GO

/* 5. Chequeo explícito: asignaciones y convenios Temp no deben apuntar a
      Vacaciones_Movimientos oficiales. */
SELECT
    fk.name AS ForeignKey,
    CASE WHEN fk.referenced_object_id = OBJECT_ID('dbo.Vacaciones_Movimientos')
         THEN 'ALERTA: apunta a movimientos oficiales'
         ELSE 'OK: no apunta a movimientos oficiales' END AS Resultado
FROM sys.foreign_keys fk
WHERE fk.parent_object_id IN (
    OBJECT_ID('dbo.Solicitud_Asignaciones_Temp'),
    OBJECT_ID('dbo.Convenios_Acumulacion_Temp'),
    OBJECT_ID('dbo.Acuerdos_Compra_Temp')
)
AND COL_NAME(fk.parent_object_id,
             (SELECT TOP 1 parent_column_id FROM sys.foreign_key_columns WHERE constraint_object_id = fk.object_id)) = 'TempMovimientoID';
GO

/* 6. Muestras de conteo por lote/estado, sin datos personales. */
SELECT
    'Vacaciones_Movimientos_Temp' AS Tabla,
    COUNT(*) AS Filas,
    COUNT(DISTINCT LoteID) AS Lotes,
    COUNT(DISTINCT EmployeeID) AS Empleados
FROM dbo.Vacaciones_Movimientos_Temp;
GO
SELECT
    'Vacaciones_LedgerFinal_Temp' AS Tabla,
    COUNT(*) AS Filas,
    COUNT(DISTINCT LoteID) AS Lotes,
    COUNT(DISTINCT EmployeeID) AS Empleados
FROM dbo.Vacaciones_LedgerFinal_Temp;
GO
SELECT
    'Solicitud_Asignaciones_Temp' AS Tabla,
    COUNT(*) AS Filas,
    COUNT(DISTINCT LoteID) AS Lotes
FROM dbo.Solicitud_Asignaciones_Temp;
GO
SELECT
    'Convenios_Acumulacion_Temp' AS Tabla,
    COUNT(*) AS Filas,
    COUNT(DISTINCT LoteID) AS Lotes,
    COUNT(DISTINCT EmployeeID) AS Empleados
FROM dbo.Convenios_Acumulacion_Temp;
GO
