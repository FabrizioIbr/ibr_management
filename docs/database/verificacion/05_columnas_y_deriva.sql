/* ============================================================================
   05_columnas_y_deriva.sql
   ----------------------------------------------------------------------------
   Objetivo : Comparar el esquema físico con el modelo EF documentado y detectar
              deriva: columnas que la BD tiene y el modelo no, columnas que el
              modelo espera y la BD no tiene, CHECK/defaults reales.
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   1. Columnas reales de las tablas núcleo.
      Contrastar con docs/database/02-diccionario-datos.md.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.column_id,
    c.name                   AS Columna,
    t.name                   AS Tipo,
    c.max_length,
    c.precision, c.scale,
    c.is_nullable,
    c.is_identity,
    c.is_computed,
    dc.definition            AS Default_,
    cc.definition            AS ComputedDefinition
FROM sys.columns AS c
JOIN sys.types   AS t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
LEFT JOIN sys.computed_columns    AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
WHERE c.object_id IN (
    OBJECT_ID(N'dbo.Empleados'),
    OBJECT_ID(N'dbo.Usuarios'),
    OBJECT_ID(N'dbo.Portals'),
    OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'),
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'),
    OBJECT_ID(N'dbo.Planificacion_Vacaciones'),
    OBJECT_ID(N'dbo.Planificacion_Envios_Detalle'),
    OBJECT_ID(N'dbo.Solicitudes_Vacaciones'),
    OBJECT_ID(N'dbo.Vacaciones_ReporteExcel'),
    OBJECT_ID(N'dbo.Vacaciones_ApiBuk')
)
ORDER BY Tabla, c.column_id;

/* ---------------------------------------------------------------------------
   2. DERIVA CONOCIDA — comprobaciones puntuales de esta auditoría
   --------------------------------------------------------------------------- */

-- 2.1 Planificacion_Envios_Detalle.PlanUpdatedAt: existe en la BD, NO está
--     configurada en EF (PlanificacionEnvioConfiguration.cs). Si falta aquí,
--     el script 67 no se aplicó.
SELECT
    'Planificacion_Envios_Detalle.PlanUpdatedAt' AS Caso,
    CASE WHEN COL_LENGTH(N'dbo.Planificacion_Envios_Detalle', N'PlanUpdatedAt') IS NOT NULL
         THEN 'PRESENTE (columna no mapeada en EF: deriva benigna)'
         ELSE 'AUSENTE (script 67 no aplicado)' END AS Resultado;

-- 2.2 Empleados: columnas retiradas que NO deben existir
SELECT
    v.Columna,
    CASE WHEN COL_LENGTH(N'dbo.Empleados', v.Columna) IS NOT NULL
         THEN '*** PRESENTE: el script que la borra no se aplicó ***'
         ELSE 'AUSENTE (correcto)' END AS Resultado
FROM (VALUES ('BukEmployeeID'), ('SourceHash'), ('LastChangedAt')) AS v(Columna);

-- 2.3 Empleados: columnas vigentes que SÍ deben existir
SELECT
    v.Columna,
    CASE WHEN COL_LENGTH(N'dbo.Empleados', v.Columna) IS NOT NULL THEN 'PRESENTE (correcto)'
         ELSE '*** AUSENTE: falta el script ***' END AS Resultado
FROM (VALUES
    ('TipoDocumento'), ('NumeroDocumento'), ('Departamento'),
    ('MissingSyncs'), ('BossIDMap'), ('SaldoLegalesBuk'), ('SaldoLegalesVencidasBuk')
) AS v(Columna);

-- 2.4 Usuarios: columnas retiradas por el script 24
SELECT
    v.Columna,
    CASE WHEN COL_LENGTH(N'dbo.Usuarios', v.Columna) IS NOT NULL
         THEN '*** PRESENTE: script 24 no aplicado ***' ELSE 'AUSENTE (correcto)' END AS Resultado
FROM (VALUES ('Email'), ('AppRole'), ('PasswordHash')) AS v(Columna);

-- 2.5 Solicitudes_Vacaciones: columnas retiradas
SELECT
    v.Columna,
    CASE WHEN COL_LENGTH(N'dbo.Solicitudes_Vacaciones', v.Columna) IS NOT NULL
         THEN '*** PRESENTE: script no aplicado ***' ELSE 'AUSENTE (correcto)' END AS Resultado
FROM (VALUES ('VacationTypeCode'), ('TIPO')) AS v(Columna);

/* ---------------------------------------------------------------------------
   3. Forma REAL de Vacaciones_LedgerFinal — resuelve la ambigüedad D1
      (variante A de la migración 18 vs variante B de la 19)
   --------------------------------------------------------------------------- */
SELECT
    CASE WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Periodo') IS NOT NULL
              AND COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Tipo') IS NOT NULL
         THEN 'VARIANTE A (18): Periodo + Tipo'
         WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Categoria') IS NOT NULL
         THEN 'VARIANTE B (19): Categoria + Saldo'
         ELSE 'DESCONOCIDA' END AS VarianteLedgerFinal,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Periodo')        AS TienePeriodo,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Tipo')           AS TieneTipo,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Categoria')      AS TieneCategoria,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'SaldoPendiente') AS TieneSaldoPendiente,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'Saldo')          AS TieneSaldo,
    COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'EsVigente')      AS TieneEsVigente;

/* ---------------------------------------------------------------------------
   4. CHECK constraints reales.
      EF declara solo 4; el servidor debería tener ~25. Este listado es la
      fuente para el test de contrato propuesto en R7.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(cc.parent_object_id) AS Tabla,
    cc.name                          AS Check_,
    cc.is_disabled,
    cc.is_not_trusted,
    cc.definition
FROM sys.check_constraints AS cc
WHERE cc.is_ms_shipped = 0
ORDER BY Tabla, cc.name;

/* ---------------------------------------------------------------------------
   5. Resumen: CHECK por tabla (detecta tablas sin ninguna restricción)
   --------------------------------------------------------------------------- */
SELECT
    t.name AS Tabla,
    (SELECT COUNT(*) FROM sys.check_constraints AS cc WHERE cc.parent_object_id = t.object_id) AS Checks,
    (SELECT COUNT(*) FROM sys.foreign_keys     AS fk WHERE fk.parent_object_id  = t.object_id) AS FKsSalientes,
    (SELECT COUNT(*) FROM sys.key_constraints  AS kc WHERE kc.parent_object_id  = t.object_id) AS PKyUnique
FROM sys.tables AS t
WHERE t.is_ms_shipped = 0
ORDER BY Checks DESC, Tabla;

/* ---------------------------------------------------------------------------
   6. Columnas con default y su definición (auditoría de fechas UTC vs locales)
      El repo usa getdate(), sysutcdatetime() y getutcdate(): mezcla deliberada
      para auditoría (UTC) vs negocio. Verificar cuál usa cada tabla.
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(dc.parent_object_id)             AS Tabla,
    COL_NAME(dc.parent_object_id, dc.parent_column_id) AS Columna,
    dc.name                                      AS Constraint_,
    dc.definition                                AS Default_,
    CASE
        WHEN dc.definition LIKE '%sysutcdatetime%' THEN 'UTC'
        WHEN dc.definition LIKE '%getutcdate%'     THEN 'UTC'
        WHEN dc.definition LIKE '%getdate%'        THEN 'HORA DEL SERVIDOR (no UTC)'
        ELSE 'otro'
    END                                           AS ZonaHoraria
FROM sys.default_constraints AS dc
WHERE dc.is_ms_shipped = 0
  AND dc.definition LIKE '%date%'
ORDER BY ZonaHoraria, Tabla, Columna;

/* ---------------------------------------------------------------------------
   7. Columnas IDENTITY y su valor actual (para no reutilizar ids en scripts)
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.name                   AS Columna,
    IDENT_CURRENT(OBJECT_SCHEMA_NAME(c.object_id) + '.' + OBJECT_NAME(c.object_id)) AS IdentActual
FROM sys.columns AS c
WHERE c.is_identity = 1
  AND OBJECTPROPERTY(c.object_id, 'IsUserTable') = 1
ORDER BY Tabla;
