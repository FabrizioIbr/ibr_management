/* ============================================================================
   00_verificacion_readonly.sql
   ----------------------------------------------------------------------------
   Objetivo : Cerrar TODO lo que la auditoría estática dejó como "Sin verificar".
   Autor    : Auditoría de base de datos ibr_management (solo diagnóstico)
   Aplica a : SQL Server / Azure SQL Database · base ibr_management
   ----------------------------------------------------------------------------
   *** 100 % SOLO LECTURA ***
   Este script NO ejecuta DDL ni DML. No crea, no borra, no modifica.
   Solo consulta catálogos del sistema (sys.*), DMV y OBJECT_DEFINITION.
   Puede ejecutarse en producción sin ventana de mantenimiento.
   ----------------------------------------------------------------------------
   Orden recomendado de ejecución:
     00 (este) → 01 → 02 → 03 → 04 → 05 → 06
   Cada sección devuelve un result set independiente.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;   -- no bloquea a la app

PRINT '============================================================';
PRINT ' 00 · VERIFICACIÓN READONLY — resumen ejecutivo';
PRINT '============================================================';

/* ---------------------------------------------------------------------------
   1. ¿Existe la base y con qué nombre? (los scripts destructivos 55 y 19
      condicionan su ejecución al nombre de la base)
   --------------------------------------------------------------------------- */
SELECT
    DB_NAME()                            AS BaseActual,
    SUSER_SNAME()                        AS UsuarioConexion,
    @@VERSION                           AS VersionSqlServer,
    (SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()) AS NivelCompatibilidad,
    (SELECT collation_name      FROM sys.databases WHERE name = DB_NAME()) AS Collation;

/* ---------------------------------------------------------------------------
   2. Inventario real de tablas y vistas del esquema dbo.
      Comparar con docs/database/01-inventario-tablas.md (74 tablas + 1 vista).
   --------------------------------------------------------------------------- */
SELECT
    o.type_desc                          AS TipoObjeto,
    COUNT(*)                             AS Cantidad
FROM sys.objects AS o
WHERE o.is_ms_shipped = 0
  AND o.type IN ('U', 'V')
GROUP BY o.type_desc
ORDER BY o.type_desc;

/* ---------------------------------------------------------------------------
   3. Matriz de existencia de los objetos catalogados en la auditoría.
      "Esperado" = lo que la evidencia estática afirma.
      Si EstadoReal difiere de Esperado, hay deriva que el baseline debe capturar.
   --------------------------------------------------------------------------- */
WITH Esperado (Objeto, TipoEsperado, Esperado) AS (
    -- Activas / mapeadas por EF
    SELECT 'Areas',                        'U', 'Existe' UNION ALL
    SELECT 'Cargos',                       'U', 'Existe' UNION ALL
    SELECT 'Cargos_Areas',                 'U', 'Existe' UNION ALL
    SELECT 'Companies',                    'U', 'Existe' UNION ALL
    SELECT 'Empleados',                    'U', 'Existe' UNION ALL
    SELECT 'Usuarios',                     'U', 'Existe' UNION ALL
    SELECT 'Usuarios_Roles',               'U', 'Existe' UNION ALL
    SELECT 'Roles',                        'U', 'Existe' UNION ALL
    SELECT 'Permissions',                  'U', 'Existe' UNION ALL
    SELECT 'Portals',                      'U', 'Existe' UNION ALL
    SELECT 'PortalSections',               'U', 'Existe' UNION ALL
    SELECT 'UserPortals',                  'U', 'Existe' UNION ALL
    SELECT 'Log_Impersonation',            'U', 'Existe' UNION ALL
    SELECT 'Users',                        'U', 'Existe' UNION ALL
    SELECT 'UserRoles',                    'U', 'Existe' UNION ALL
    SELECT 'Positions',                    'U', 'DUDOSO'  UNION ALL
    SELECT 'IntegrationConnections',       'U', 'Existe' UNION ALL
    SELECT 'IntegrationEndpoints',         'U', 'Existe' UNION ALL
    SELECT 'IntegrationRuns',              'U', 'Existe' UNION ALL
    SELECT 'SyncBukLog',                   'U', 'Existe' UNION ALL
    SELECT 'EmpleadoPeriodos',             'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Definitions',       'U', 'Existe' UNION ALL
    SELECT 'Solicitudes_Vacaciones',       'U', 'Existe' UNION ALL
    SELECT 'Planificacion_Vacaciones',     'U', 'Existe' UNION ALL
    SELECT 'Planificacion_Envios',         'U', 'Existe' UNION ALL
    SELECT 'Planificacion_Envios_Detalle', 'U', 'Existe' UNION ALL
    SELECT 'Planificacion_Conciliacion_Log', 'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Movimientos',       'U', 'Existe' UNION ALL
    SELECT 'Solicitud_Asignaciones',       'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_AsignacionBorrador','U', 'DUDOSO'  UNION ALL
    SELECT 'Vacaciones_Movimientos_Auditoria','U','DUDOSO' UNION ALL
    SELECT 'Vacaciones_Cierres',           'U', 'DUDOSO'  UNION ALL
    SELECT 'Vacaciones_ReporteExcel',      'U', 'DUDOSO'  UNION ALL
    SELECT 'Vacaciones_ApiBuk',            'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_LedgerFinal',       'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Conciliacion',      'U', 'Existe' UNION ALL
    SELECT 'Convenios_Acumulacion',        'U', 'Existe' UNION ALL
    SELECT 'Acuerdos_Compra',              'U', 'Existe' UNION ALL
    -- Retiradas por el script 19: se espera que NO existan
    SELECT 'Vacaciones_Periodos',          'U', 'NO existe' UNION ALL
    SELECT 'Vacaciones_MasterSnapshot',    'U', 'NO existe' UNION ALL
    SELECT 'Vacaciones_MasterState',       'U', 'NO existe' UNION ALL
    SELECT 'Auditoria_Discrepancias',      'U', 'NO existe' UNION ALL
    -- Alertas e indicadores
    SELECT 'Vacaciones_Alertas',           'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Alertas_Detalle',   'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Notificaciones',    'U', 'Existe' UNION ALL
    SELECT 'Indicadores_Snapshot_Mensual', 'U', 'Existe' UNION ALL
    -- MPAV
    SELECT 'MPAV_Periodos',                'U', 'Existe' UNION ALL
    SELECT 'MPAV_Bloques',                 'U', 'Existe' UNION ALL
    SELECT 'MPAV_Config',                  'U', 'Existe' UNION ALL
    SELECT 'MPAV_Auditoria',               'U', 'Existe' UNION ALL
    -- Staging / remapeo (protegidas)
    SELECT 'Remapeo_Lotes',                'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_Movimientos_Temp',  'U', 'Existe' UNION ALL
    SELECT 'Solicitud_Asignaciones_Temp',  'U', 'Existe' UNION ALL
    SELECT 'Convenios_Acumulacion_Temp',   'U', 'Existe' UNION ALL
    SELECT 'Acuerdos_Compra_Temp',         'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_LedgerFinal_Temp',  'U', 'Existe' UNION ALL
    SELECT 'Vacaciones_StgLote',           'U', 'DUDOSO' UNION ALL
    SELECT 'Vacaciones_StgReporteExcel',   'U', 'DUDOSO' UNION ALL
    SELECT 'Vacaciones_StgMapeoSolicitudes','U','DUDOSO' UNION ALL
    SELECT 'Vacaciones_EstadoEmpleado',    'U', 'DUDOSO' UNION ALL
    -- Portal externo / ceses / Zoho
    SELECT 'CesadoProceso',                'U', 'Existe' UNION ALL
    SELECT 'CesadoProcesoActivos',         'U', 'DUDOSO' UNION ALL
    SELECT 'CesadoProcesoHistorial',       'U', 'DUDOSO' UNION ALL
    SELECT 'TrasladoActivos',              'U', 'Existe' UNION ALL
    SELECT 'TrasladoActivosHistorial',     'U', 'Existe' UNION ALL
    SELECT 'ZohoSyncEstado',               'U', 'Existe' UNION ALL
    SELECT 'ZohoSyncLog',                  'U', 'Existe' UNION ALL
    SELECT 'ZohoKardex',                   'U', 'DUDOSO' UNION ALL
    SELECT 'ZohoKardexDetalle',            'U', 'DUDOSO' UNION ALL
    SELECT 'ZohoKardexHistorial',          'U', 'DUDOSO' UNION ALL
    SELECT 'PortalExternoAcceso',          'U', 'Existe' UNION ALL
    SELECT 'PortalExternoConsultaLog',     'U', 'Existe' UNION ALL
    -- Respaldos
    SELECT 'Vacaciones_Periodos_Bak_20261114',      'U', 'DUDOSO' UNION ALL
    SELECT 'Empleados_Historico_Backup_20261127',   'U', 'DUDOSO' UNION ALL
    -- Vista
    SELECT 'vw_Solicitudes_Vacaciones_Limpio', 'V', 'Existe'
)
SELECT
    e.Objeto,
    e.TipoEsperado                       AS Tipo,
    e.Esperado                            AS SegunAuditoria,
    CASE WHEN act.ObjectId IS NULL THEN 'AUSENTE' ELSE 'PRESENTE' END AS EstadoReal,
    CASE
        WHEN e.Esperado = 'Existe'    AND act.ObjectId IS NULL THEN '*** FALTA (bloqueante) ***'
        WHEN e.Esperado = 'NO existe' AND act.ObjectId IS NOT NULL THEN '*** DEBERIA NO EXISTIR ***'
        WHEN e.Esperado = 'DUDOSO'   THEN 'CONFIRMAR (era dudoso)'
        ELSE 'OK'
    END                                  AS Veredicto
FROM Esperado AS e
LEFT JOIN (
    SELECT o.object_id AS ObjectId, o.name
    FROM sys.objects AS o
    WHERE o.is_ms_shipped = 0
      AND o.type IN ('U', 'V')
) AS act ON act.name = e.Objeto
ORDER BY
    CASE
        WHEN e.Esperado = 'Existe'    AND act.ObjectId IS NULL THEN 0
        WHEN e.Esperado = 'NO existe' AND act.ObjectId IS NOT NULL THEN 1
        WHEN e.Esperado = 'DUDOSO'   THEN 2
        ELSE 3
    END,
    e.Objeto;

/* ---------------------------------------------------------------------------
   4. Objetos presentes en la BD que NO están en el inventario.
      Candidatos a "creados fuera de la cadena" que el baseline debe recoger.
   --------------------------------------------------------------------------- */
SELECT o.name AS ObjetoNoInventariado, o.type_desc, o.create_date, o.modify_date
FROM sys.objects AS o
WHERE o.is_ms_shipped = 0
  AND o.type IN ('U', 'V')
  AND o.name NOT IN (
      'Areas','Cargos','Cargos_Areas','Companies','Empleados','Usuarios','Usuarios_Roles',
      'Roles','Permissions','Portals','PortalSections','UserPortals','Log_Impersonation',
      'Users','UserRoles','Positions','IntegrationConnections','IntegrationEndpoints',
      'IntegrationRuns','SyncBukLog','EmpleadoPeriodos','Vacaciones_Definitions',
      'Solicitudes_Vacaciones','Planificacion_Vacaciones','Planificacion_Envios',
      'Planificacion_Envios_Detalle','Planificacion_Conciliacion_Log','Vacaciones_Movimientos',
      'Solicitud_Asignaciones','Vacaciones_AsignacionBorrador','Vacaciones_Movimientos_Auditoria',
      'Vacaciones_Cierres','Vacaciones_ReporteExcel','Vacaciones_ApiBuk','Vacaciones_LedgerFinal',
      'Vacaciones_Conciliacion','Convenios_Acumulacion','Acuerdos_Compra','Vacaciones_Periodos',
      'Vacaciones_MasterSnapshot','Vacaciones_MasterState','Auditoria_Discrepancias',
      'Vacaciones_Alertas','Vacaciones_Alertas_Detalle','Vacaciones_Notificaciones',
      'Indicadores_Snapshot_Mensual','MPAV_Periodos','MPAV_Bloques','MPAV_Config','MPAV_Auditoria',
      'Remapeo_Lotes','Vacaciones_Movimientos_Temp','Solicitud_Asignaciones_Temp',
      'Convenios_Acumulacion_Temp','Acuerdos_Compra_Temp','Vacaciones_LedgerFinal_Temp',
      'Vacaciones_StgLote','Vacaciones_StgReporteExcel','Vacaciones_StgMapeoSolicitudes',
      'Vacaciones_EstadoEmpleado','CesadoProceso','CesadoProcesoActivos','CesadoProcesoHistorial',
      'TrasladoActivos','TrasladoActivosHistorial','ZohoSyncEstado','ZohoSyncLog','ZohoKardex',
      'ZohoKardexDetalle','ZohoKardexHistorial','PortalExternoAcceso','PortalExternoConsultaLog',
      'Vacaciones_Periodos_Bak_20261114','Empleados_Historico_Backup_20261127',
      'vw_Solicitudes_Vacaciones_Limpio'
  )
ORDER BY o.name;

/* ---------------------------------------------------------------------------
   5. Definición real de la vista crítica (no versionada en el repositorio).
      Guardar el resultado en db/baseline/ y versionarlo.
   --------------------------------------------------------------------------- */
SELECT
    o.name          AS Vista,
    o.create_date,
    o.modify_date,
    OBJECT_DEFINITION(o.object_id) AS Definicion
FROM sys.objects AS o
WHERE o.type = 'V'
  AND o.name = 'vw_Solicitudes_Vacaciones_Limpio';

/* ---------------------------------------------------------------------------
   6. Columnas expuestas por la vista (contrato que consume el código:
      EmployeeID, WorkingDays, TipoSolicitud, Status, RequiereAuditoria)
   --------------------------------------------------------------------------- */
SELECT
    c.column_id, c.name AS Columna, t.name AS Tipo,
    c.max_length, c.is_nullable
FROM sys.columns AS c
JOIN sys.types  AS t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.vw_Solicitudes_Vacaciones_Limpio')
ORDER BY c.column_id;

/* ---------------------------------------------------------------------------
   7. Checks de coherencia de esta auditoría (todo debe dar 0 o el valor indicado)
   --------------------------------------------------------------------------- */
SELECT
    (SELECT COUNT(*) FROM sys.tables
      WHERE name IN ('Vacaciones_Periodos','Vacaciones_MasterSnapshot',
                     'Vacaciones_MasterState','Auditoria_Discrepancias')) AS RetiradasQueSiguenExistiendo_Esperado0,
    (SELECT COUNT(*) FROM sys.tables WHERE name = 'Positions')              AS Positions_Esperado0o1,
    (SELECT COUNT(*) FROM sys.tables WHERE name = 'Vacaciones_ReporteExcel') AS ReporteExcel_Esperado1_si40NoSeAplico,
    (SELECT COUNT(*) FROM sys.views  WHERE name = 'vw_Solicitudes_Vacaciones_Limpio') AS VistaCritica_Esperado1,
    (SELECT COUNT(*) FROM sys.objects WHERE type IN ('P','FN','IF','TF','TR')
       AND is_ms_shipped = 0)                                               AS Programables_Esperado0;

PRINT '00 · Verificación readonly completada. Continuar con 01..06.';
