/* ============================================================================
   08_centro_notificaciones.sql
   ----------------------------------------------------------------------------
   Origen : cierre de auditoría — docs/database/14-cierre-auditoria.md §2
   Objetivo: completar el conocimiento del futuro Centro de Notificaciones
             Empresariales. Ya está verificado que ambas tablas existen, tienen
             0 filas, comparten una FK interna y que NO hay FK hacia Portals.
             Falta: columnas exactas, índices, y confirmar ausencia de
             dependencias.
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   1. Columnas exactas y tipos (lo único que falta para documentarlas)
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.column_id,
    c.name                   AS Columna,
    t.name                   AS Tipo,
    c.max_length,
    c.precision,
    c.scale,
    c.is_nullable,
    c.is_identity,
    dc.definition            AS Default_
FROM sys.columns AS c
JOIN sys.types   AS t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
WHERE c.object_id IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
ORDER BY Tabla, c.column_id;

/* ---------------------------------------------------------------------------
   2. PK, índices y uniques
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name                   AS Indice,
    i.type_desc,
    i.is_primary_key,
    i.is_unique,
    i.has_filter,
    i.filter_definition,
    STUFF((
        SELECT ', ' + COL_NAME(ic.object_id, ic.column_id)
        FROM sys.index_columns AS ic
        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
        ORDER BY ic.key_ordinal
        FOR XML PATH('')), 1, 2, '') AS Columnas
FROM sys.indexes AS i
WHERE i.object_id IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
ORDER BY Tabla, Indice;

/* ---------------------------------------------------------------------------
   3. FKs en ambas direcciones (la interna ya está confirmada; se re-verifica
      junto con cualquier otra que exista)
   --------------------------------------------------------------------------- */
SELECT
    fk.name                              AS ForeignKey,
    OBJECT_NAME(fk.parent_object_id)     AS TablaHija,
    OBJECT_NAME(fk.referenced_object_id) AS TablaPadre,
    fk.delete_referential_action_desc    AS OnDelete,
    fk.is_disabled,
    fk.is_not_trusted
FROM sys.foreign_keys AS fk
WHERE fk.parent_object_id     IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
   OR fk.referenced_object_id IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
ORDER BY ForeignKey;

/* ---------------------------------------------------------------------------
   4. Dependencias SQL declaradas (SP, vistas, funciones, triggers)
      Se espera 0 filas: confirmado en el cierre.
   --------------------------------------------------------------------------- */
SELECT DISTINCT
    OBJECT_SCHEMA_NAME(d.referencing_id) AS EsquemaDependiente,
    OBJECT_NAME(d.referencing_id)        AS Dependiente,
    o.type_desc                          AS TipoDependiente,
    d.referenced_entity_name             AS Referenciada
FROM sys.sql_expression_dependencies AS d
JOIN sys.objects AS o ON o.object_id = d.referencing_id
WHERE d.referenced_entity_name IN ('Portal_Notificaciones', 'Notificaciones_Log')
   OR d.referencing_id IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
ORDER BY Dependiente;

-- Triggers sobre las tablas
SELECT OBJECT_NAME(parent_id) AS Tabla, name AS Trigger_, is_disabled
FROM sys.triggers
WHERE is_ms_shipped = 0
  AND OBJECT_NAME(parent_id) IN ('Portal_Notificaciones', 'Notificaciones_Log');

/* ---------------------------------------------------------------------------
   5. Filas y actividad (confirmación de que siguen vacías)
   --------------------------------------------------------------------------- */
SELECT
    o.name AS Tabla,
    (SELECT SUM(p.rows) FROM sys.partitions p
      WHERE p.object_id = o.object_id AND p.index_id IN (0,1)) AS Filas,
    o.create_date,
    o.modify_date
FROM sys.objects AS o
WHERE o.name IN ('Portal_Notificaciones', 'Notificaciones_Log')
  AND o.is_ms_shipped = 0;

/* ---------------------------------------------------------------------------
   6. El destino de PortalId: ¿a qué se parece lo que ya guarda?
      No hay FK hacia Portals. Estas consultas ayudan a decidir si debería
      existir o si PortalId es un código lógico.
   --------------------------------------------------------------------------- */
-- 6.1 Todos los valores distintos de PortalId (0 filas hoy: no hay pistas)
IF OBJECT_ID(N'dbo.Portal_Notificaciones', N'U') IS NOT NULL
    SELECT PortalId, COUNT(*) AS Filas
    FROM dbo.Portal_Notificaciones
    GROUP BY PortalId
    ORDER BY PortalId;

-- 6.2 Comparar el rango con los identificadores reales de portales
IF OBJECT_ID(N'dbo.Portals', N'U') IS NOT NULL
    SELECT PortalId, Code, Name, IsActive
    FROM dbo.Portals
    ORDER BY PortalId;

-- 6.3 ¿Existe algún otro catálogo con columna PortalId que pudiera ser el destino?
SELECT
    OBJECT_NAME(c.object_id) AS Tabla,
    c.name                   AS Columna,
    t.name                   AS Tipo
FROM sys.columns AS c
JOIN sys.types AS t ON t.user_type_id = c.user_type_id
WHERE c.name LIKE '%Portal%'
  AND OBJECTPROPERTY(c.object_id, 'IsUserTable') = 1
ORDER BY Tabla, Columna;

/* ---------------------------------------------------------------------------
   7. Metadatos del objeto (autor/fecha si el DBA los dejó)
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(ep.major_id) AS Objeto,
    ep.name                  AS Propiedad,
    CONVERT(nvarchar(4000), ep.value) AS Valor
FROM sys.extended_properties AS ep
WHERE ep.major_id IN (OBJECT_ID('dbo.Portal_Notificaciones'), OBJECT_ID('dbo.Notificaciones_Log'))
ORDER BY Objeto, Propiedad;

/* ---------------------------------------------------------------------------
   8. Jobs de SQL Agent que las mencionen (se espera 0)
   --------------------------------------------------------------------------- */
IF OBJECT_ID(N'msdb.dbo.sysjobs') IS NOT NULL
    SELECT j.name AS Job, s.step_name
    FROM msdb.dbo.sysjobs AS j
    JOIN msdb.dbo.sysjobsteps AS s ON s.job_id = j.job_id
    WHERE s.command LIKE '%Portal_Notificaciones%'
       OR s.command LIKE '%Notificaciones_Log%';
