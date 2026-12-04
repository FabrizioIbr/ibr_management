/* ============================================================================
   Ledger vacacional v2 · Fase 3
   Verificación de SOLO LECTURA del esquema físico antes de cualquier migración.

   No modifica datos ni esquema. No crea objetos. Ejecutar en una base de
   desarrollo/QA con la misma versión que producción y revisar cada bloque.
   ========================================================================== */
SET NOCOUNT ON;

/* 1. ¿Existe Vacaciones_Periodos? (la migración 19 la elimina y no hay CREATE vivo) */
SELECT
    'Vacaciones_Periodos' AS Objeto,
    CASE WHEN OBJECT_ID('dbo.Vacaciones_Periodos', 'U') IS NULL
         THEN 'NO EXISTE' ELSE 'EXISTE' END AS Estado,
    (SELECT SUM(p.rows)
       FROM sys.partitions p
      WHERE p.object_id = OBJECT_ID('dbo.Vacaciones_Periodos')
        AND p.index_id IN (0, 1)) AS Filas;
GO

/* 2. Columnas reales de las tablas involucradas */
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.column_id,
    c.name AS Columna,
    TYPE_NAME(c.user_type_id) AS Tipo,
    c.max_length,
    c.is_nullable,
    c.is_identity
FROM sys.columns c
WHERE c.object_id IN (
    OBJECT_ID('dbo.Vacaciones_Periodos'),
    OBJECT_ID('dbo.EmpleadoPeriodos'),
    OBJECT_ID('dbo.Vacaciones_Movimientos'),
    OBJECT_ID('dbo.Solicitud_Asignaciones'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID('dbo.Solicitudes_Vacaciones'),
    OBJECT_ID('dbo.Convenios_Acumulacion'),
    OBJECT_ID('dbo.Vacaciones_Cierres'),
    OBJECT_ID('dbo.Vacaciones_ApiBuk')
)
ORDER BY Tabla, c.column_id;
GO

/* 3. ¿Se aplicó el script 70? Columnas clave que agrega a EmpleadoPeriodos */
SELECT
    col.name AS Columna,
    CASE WHEN col.name IS NULL THEN 'FALTA' ELSE 'OK' END AS Estado
FROM (VALUES
    ('CompanyID'),
    ('CesadoProcesoID'),
    ('VinculoLaboralId'),
    ('MotivoCese'),
    ('CreadoEl')
) AS esperada(name)
LEFT JOIN sys.columns col
       ON col.object_id = OBJECT_ID('dbo.EmpleadoPeriodos')
      AND col.name = esperada.name;
GO

/* 4. Estado de VinculoLaboralId en EmpleadoPeriodos */
SELECT
    COUNT(*) AS TotalPeriodos,
    SUM(CASE WHEN VinculoLaboralId IS NULL OR LTRIM(RTRIM(VinculoLaboralId)) = '' THEN 1 ELSE 0 END) AS SinVinculo,
    COUNT(DISTINCT VinculoLaboralId) AS VinculosDistintos
FROM dbo.EmpleadoPeriodos;
GO

/* 4b. Distribución por empleado: un mismo EmployeeID con varios vínculos */
SELECT
    EmployeeID,
    COUNT(*) AS Periodos,
    COUNT(DISTINCT VinculoLaboralId) AS Vinculos,
    MIN(VinculoLaboralId) AS EjemploVinculo
FROM dbo.EmpleadoPeriodos
GROUP BY EmployeeID
HAVING COUNT(*) > 1
ORDER BY EmployeeID;
GO

/* 5. Índices, constraints y checks de las tablas del Ledger */
SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name AS Indice,
    i.type_desc,
    i.is_unique,
    i.has_filter,
    i.filter_definition,
    STUFF((
        SELECT ', ' + c.name
        FROM sys.index_columns ic
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
        ORDER BY ic.key_ordinal
        FOR XML PATH('')), 1, 2, '') AS Columnas
FROM sys.indexes i
WHERE i.object_id IN (
    OBJECT_ID('dbo.Vacaciones_Movimientos'),
    OBJECT_ID('dbo.Solicitud_Asignaciones'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID('dbo.EmpleadoPeriodos'),
    OBJECT_ID('dbo.Vacaciones_Cierres'),
    OBJECT_ID('dbo.Convenios_Acumulacion')
)
  AND i.name IS NOT NULL
ORDER BY Tabla, i.name;
GO

SELECT
    OBJECT_NAME(parent_object_id) AS Tabla,
    name AS ConstraintNombre,
    type_desc,
    definition
FROM sys.check_constraints
WHERE parent_object_id IN (
    OBJECT_ID('dbo.Vacaciones_Movimientos'),
    OBJECT_ID('dbo.Solicitud_Asignaciones'),
    OBJECT_ID('dbo.Vacaciones_LedgerFinal')
)
ORDER BY Tabla, ConstraintNombre;
GO

/* 6. Faltantes de vínculo en movimientos: hoy la columna no existe; confirma el hallazgo */
SELECT
    CASE WHEN COL_LENGTH('dbo.Vacaciones_Movimientos', 'VinculoLaboralId') IS NULL
         THEN 'Vacaciones_Movimientos SIN columna de vínculo (esperado en esta fase)'
         ELSE 'Vacaciones_Movimientos YA tiene columna de vínculo' END AS Estado,
    CASE WHEN COL_LENGTH('dbo.Vacaciones_Movimientos', 'PostingKey') IS NULL
         THEN 'Sin PostingKey' ELSE 'Con PostingKey' END AS Idempotencia,
    CASE WHEN COL_LENGTH('dbo.Vacaciones_Movimientos', 'ReversalOfMovementId') IS NULL
         THEN 'Sin ReversalOfMovementId' ELSE 'Con ReversalOfMovementId' END AS Reverso;
GO

/* 7. Duplicados y huérfanos que condicionan la apertura */
SELECT 'Movimientos por referencia duplicada' AS Chequeo, COUNT(*) AS Filas
FROM (
    SELECT ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo
    FROM dbo.Vacaciones_Movimientos
    WHERE ReferenciaID IS NOT NULL AND Estado = 'Vigente'
    GROUP BY ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo
    HAVING COUNT(*) > 1
) AS d
UNION ALL
SELECT 'Solicitud_Asignaciones que no suman el Goce', COUNT(*)
FROM (
    SELECT a.MovimientoID
    FROM dbo.Solicitud_Asignaciones a
    JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
    GROUP BY a.MovimientoID, m.Dias
    HAVING ABS(SUM(a.Dias) - ABS(m.Dias)) > 0.01
) AS x
UNION ALL
SELECT 'LedgerFinal vigente duplicado por empleado/periodo/tipo', COUNT(*)
FROM (
    SELECT EmployeeID, Periodo, Tipo
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1
    GROUP BY EmployeeID, Periodo, Tipo
    HAVING COUNT(*) > 1
) AS y
UNION ALL
SELECT 'Convenios sin periodo de origen válido', COUNT(*)
FROM dbo.Convenios_Acumulacion
WHERE PeriodoAcumulado IS NULL OR LTRIM(RTRIM(PeriodoAcumulado)) = '';
GO

/* 8. Períodos con base en Movimientos vs LedgerFinal (solo diagnóstico) */
SELECT
    m.Periodo,
    COUNT(DISTINCT m.EmployeeID) AS EmpleadosConMovimientos,
    SUM(CASE WHEN m.TipoMovimiento = 'Truncas' THEN m.Dias ELSE 0 END) AS DiasTruncas,
    SUM(CASE WHEN m.TipoMovimiento = 'Ajuste' AND m.Dias < 0 THEN m.Dias ELSE 0 END) AS AjustesNegativos
FROM dbo.Vacaciones_Movimientos m
WHERE m.Estado = 'Vigente'
GROUP BY m.Periodo
ORDER BY m.Periodo;
GO
