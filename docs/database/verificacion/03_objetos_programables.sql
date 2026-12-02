/* ============================================================================
   03_objetos_programables.sql
   ----------------------------------------------------------------------------
   Objetivo : Descubrir vistas, procedimientos, funciones y triggers que existan
              en la base y NO estén en el repositorio, y saber qué tablas
              dependen de ellos. Es el bloqueo de seguridad de cualquier baja.
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   --------------------------------------------------------------------------- */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   1. ¿Hay objetos programables fuera del repositorio?
      La auditoría estática dice que en db/ NO hay ninguno (0 coincidencias).
      Si aquí aparecen, son creación externa (DBA) y deben versionarse.
   --------------------------------------------------------------------------- */
SELECT
    o.type_desc                              AS Tipo,
    SCHEMA_NAME(o.schema_id)                 AS Esquema,
    o.name                                   AS Objeto,
    o.create_date,
    o.modify_date,
    o.is_ms_shipped
FROM sys.objects AS o
WHERE o.is_ms_shipped = 0
  AND o.type IN ('V', 'P', 'FN', 'IF', 'TF', 'TR')
ORDER BY o.type_desc, o.name;

/* ---------------------------------------------------------------------------
   2. Vistas distintas de la crítica (por si hay más capas ocultas)
   --------------------------------------------------------------------------- */
SELECT
    SCHEMA_NAME(v.schema_id) AS Esquema,
    v.name                   AS Vista,
    v.create_date,
    v.modify_date
FROM sys.views AS v
WHERE v.is_ms_shipped = 0
ORDER BY v.name;

/* ---------------------------------------------------------------------------
   3. Triggers (DML y DDL). La app no tiene ninguno; si existen, cambian el
      comportamiento de escritura y deben documentarse antes de tocar tablas.
   --------------------------------------------------------------------------- */
SELECT
    SCHEMA_NAME(t.schema_id)  AS Esquema,
    t.name                    AS Trigger_,
    OBJECT_NAME(t.parent_id)  AS Tabla,
    t.is_disabled,
    t.is_instead_of_trigger,
    t.create_date,
    t.modify_date
FROM sys.triggers AS t
WHERE t.is_ms_shipped = 0
ORDER BY t.name;

/* ---------------------------------------------------------------------------
   4. Dependencias: qué objetos externos referencian las tablas candidatas.
      Si una tabla tiene dependencias aquí, NO puede eliminarse sin tratarlas.
      (sys.sql_expression_dependencies cubre SP, vistas, funciones y triggers.)
   --------------------------------------------------------------------------- */
SELECT DISTINCT
    OBJECT_SCHEMA_NAME(d.referencing_id) AS ObjetoDependiente_Esquema,
    OBJECT_NAME(d.referencing_id)        AS ObjetoDependiente,
    o2.type_desc                         AS TipoDependiente,
    d.referenced_schema_name             AS EsquemaReferenciado,
    d.referenced_entity_name             AS ObjetoReferenciado,
    d.referenced_class_desc              AS Clase,
    d.is_schema_bound_reference
FROM sys.sql_expression_dependencies AS d
JOIN sys.objects AS o2 ON o2.object_id = d.referencing_id
WHERE d.referenced_entity_name IN (
    -- candidatos a baja (Fase 4)
    'Vacaciones_EstadoEmpleado',
    'Vacaciones_Movimientos_Auditoria',
    'Vacaciones_Cierres',
    'Vacaciones_StgLote',
    'Vacaciones_StgReporteExcel',
    'Vacaciones_StgMapeoSolicitudes',
    -- protegidas (solo para confirmar que nadie las depende de forma oculta)
    'Remapeo_Lotes',
    'Vacaciones_Movimientos_Temp',
    'Solicitud_Asignaciones_Temp',
    'Convenios_Acumulacion_Temp',
    'Acuerdos_Compra_Temp',
    'Vacaciones_LedgerFinal_Temp',
    -- críticas del negocio
    'Vacaciones_ReporteExcel',
    'Vacaciones_LedgerFinal',
    'Vacaciones_ApiBuk',
    'Empleados',
    'Solicitudes_Vacaciones'
)
ORDER BY ObjetoDependiente, ObjetoReferenciado;

/* ---------------------------------------------------------------------------
   5. Definición de la vista crítica (contrato no versionado)
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_DEFINITION(OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio')) AS DefinicionVistaCritica;

/* ---------------------------------------------------------------------------
   6. Columnas de la vista crítica — el código espera:
      EmployeeID, WorkingDays, TipoSolicitud, Status, RequiereAuditoria
   --------------------------------------------------------------------------- */
SELECT
    c.name AS Columna, t.name AS Tipo, c.max_length, c.is_nullable
FROM sys.columns AS c
JOIN sys.types   AS t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio')
ORDER BY c.column_id;

/* ---------------------------------------------------------------------------
   7. Dependencias de la vista crítica (¿de qué tablas se alimenta?)
   --------------------------------------------------------------------------- */
SELECT
    d.referenced_schema_name AS Esquema,
    d.referenced_entity_name AS TablaFuente
FROM sys.sql_expression_dependencies AS d
WHERE d.referencing_id = OBJECT_ID(N'dbo.vw_Solicitudes_Vacaciones_Limpio')
ORDER BY d.referenced_entity_name;

/* ---------------------------------------------------------------------------
   8. Sinónimos (pueden ocultar tablas retiradas detrás de un nombre nuevo)
   --------------------------------------------------------------------------- */
SELECT SCHEMA_NAME(schema_id) AS Esquema, name AS Sinonimo, base_object_name
FROM sys.synonyms
WHERE is_ms_shipped = 0;
