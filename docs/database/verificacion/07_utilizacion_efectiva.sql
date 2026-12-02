/* ============================================================================
   07_utilizacion_efectiva.sql
   ----------------------------------------------------------------------------
   Origen : Fase 2 — docs/database/12-auditoria-utilizacion-efectiva.md §8
   Objetivo: confirmar en la base qué estructuras se usan de verdad y resolver
             las dudas específicas de la Fase 2 (MPAV, alertas, Positions,
             tablas ausentes del inventario compartido).
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   8.0 Reconciliación inventario ↔ base real (ambas direcciones).
       Cambiar el VALUES si el inventario compartido tiene otra lista.
   --------------------------------------------------------------------------- */
WITH Inventario (Tabla) AS (
    SELECT name FROM (VALUES
        ('Areas'),('Cargos'),('Cargos_Areas'),('Companies'),('Empleados'),('Usuarios'),
        ('Usuarios_Roles'),('Roles'),('Permissions'),('Portals'),('PortalSections'),('UserPortals'),
        ('Log_Impersonation'),('Users'),('UserRoles'),('Positions'),
        ('IntegrationConnections'),('IntegrationEndpoints'),('IntegrationRuns'),('SyncBukLog'),
        ('EmpleadoPeriodos'),('Vacaciones_Definitions'),('Solicitudes_Vacaciones'),
        ('Planificacion_Vacaciones'),('Planificacion_Envios'),('Planificacion_Envios_Detalle'),
        ('Planificacion_Conciliacion_Log'),('Vacaciones_Movimientos'),('Solicitud_Asignaciones'),
        ('Vacaciones_AsignacionBorrador'),('Vacaciones_Movimientos_Auditoria'),('Vacaciones_Cierres'),
        ('Vacaciones_ReporteExcel'),('Vacaciones_ApiBuk'),('Vacaciones_LedgerFinal'),
        ('Vacaciones_Conciliacion'),('Convenios_Acumulacion'),('Acuerdos_Compra'),
        ('Vacaciones_Periodos'),('Vacaciones_MasterSnapshot'),('Vacaciones_MasterState'),
        ('Auditoria_Discrepancias'),('Vacaciones_Alertas'),('Vacaciones_Alertas_Detalle'),
        ('Vacaciones_Notificaciones'),('Indicadores_Snapshot_Mensual'),
        ('MPAV_Periodos'),('MPAV_Bloques'),('MPAV_Config'),('MPAV_Auditoria'),
        ('Remapeo_Lotes'),('Vacaciones_Movimientos_Temp'),('Solicitud_Asignaciones_Temp'),
        ('Convenios_Acumulacion_Temp'),('Acuerdos_Compra_Temp'),('Vacaciones_LedgerFinal_Temp'),
        ('Vacaciones_StgLote'),('Vacaciones_StgReporteExcel'),('Vacaciones_StgMapeoSolicitudes'),
        ('Vacaciones_EstadoEmpleado'),('CesadoProceso'),('CesadoProcesoActivos'),
        ('CesadoProcesoHistorial'),('TrasladoActivos'),('TrasladoActivosHistorial'),
        ('ZohoSyncEstado'),('ZohoSyncLog'),('ZohoKardex'),('ZohoKardexDetalle'),
        ('ZohoKardexHistorial'),('PortalExternoAcceso'),('PortalExternoConsultaLog'),
        ('Vacaciones_Periodos_Bak_20261114'),('Empleados_Historico_Backup_20261127')
    ) AS v(name)
)
SELECT
    COALESCE(i.Tabla, t.name) AS Tabla,
    CASE WHEN i.Tabla IS NOT NULL AND t.name IS NOT NULL THEN 'EN AMBOS (OK)'
         WHEN i.Tabla IS NOT NULL THEN 'EN INVENTARIO, NO EN BD'
         ELSE 'EN BD, NO EN INVENTARIO' END AS Situacion
FROM Inventario AS i
FULL OUTER JOIN (
    SELECT name FROM sys.tables WHERE is_ms_shipped = 0
) AS t ON t.name = i.Tabla
ORDER BY Situacion, Tabla;

/* ---------------------------------------------------------------------------
   8.1 ¿Existen Notificaciones_Log y Portal_Notificaciones?
   --------------------------------------------------------------------------- */
SELECT v.Nombre,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Nombre, N'U') IS NOT NULL THEN 'EXISTE (tabla)'
            WHEN OBJECT_ID(N'dbo.' + v.Nombre, N'V') IS NOT NULL THEN 'EXISTE (vista)'
            ELSE 'NO EXISTE' END AS Estado
FROM (VALUES ('Notificaciones_Log'), ('Portal_Notificaciones'),
             ('Vacaciones_Notificaciones')) AS v(Nombre);

SELECT o.name, o.type_desc, o.create_date, o.modify_date,
       (SELECT SUM(p.rows) FROM sys.partitions p
         WHERE p.object_id = o.object_id AND p.index_id IN (0,1)) AS FilasAprox
FROM sys.objects o
WHERE o.name IN ('Notificaciones_Log','Portal_Notificaciones') AND o.is_ms_shipped = 0;

/* ---------------------------------------------------------------------------
   8.2 MPAV: ¿el motor se ejecutó alguna vez en producción?
   --------------------------------------------------------------------------- */
SELECT v.Tabla, v.Objeto,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NULL THEN 'TABLA AUSENTE'
            ELSE 'TABLA PRESENTE' END AS Estado
FROM (VALUES
    ('MPAV_Config',   'Configuracion unica (seed Id=1)'),
    ('MPAV_Periodos', 'Periodos adaptativos'),
    ('MPAV_Bloques',  'Bloques del plan'),
    ('MPAV_Auditoria','Auditoria de acciones')
) AS v(Tabla, Objeto);

IF OBJECT_ID(N'dbo.MPAV_Config', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS Filas_MPAV_Config FROM dbo.MPAV_Config;
IF OBJECT_ID(N'dbo.MPAV_Periodos', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS Filas_MPAV_Periodos, MAX(UpdatedAt) AS UltimaActividad FROM dbo.MPAV_Periodos;
IF OBJECT_ID(N'dbo.MPAV_Bloques', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS Filas_MPAV_Bloques, MAX(UpdatedAt) AS UltimaActividad FROM dbo.MPAV_Bloques;
IF OBJECT_ID(N'dbo.MPAV_Auditoria', N'U') IS NOT NULL
BEGIN
    SELECT COUNT_BIG(*) AS Filas_MPAV_Auditoria FROM dbo.MPAV_Auditoria;
    SELECT TOP (20) Id, PeriodId, Action, Actor, CreatedAt
    FROM dbo.MPAV_Auditoria ORDER BY Id DESC;
END

/* ---------------------------------------------------------------------------
   8.3 Alertas: ¿hay alguna generada alguna vez?
   --------------------------------------------------------------------------- */
SELECT 'Vacaciones_Alertas'          AS Tabla, COUNT_BIG(*) AS Filas,
       MAX(CreatedAt) AS UltimaEscritura FROM dbo.Vacaciones_Alertas
UNION ALL
SELECT 'Vacaciones_Alertas_Detalle', COUNT_BIG(*), MAX(CreatedAt) FROM dbo.Vacaciones_Alertas_Detalle
UNION ALL
SELECT 'Vacaciones_Notificaciones',  COUNT_BIG(*), MAX(CreatedAt) FROM dbo.Vacaciones_Notificaciones;

/* Desglose por período (si hay filas, el proceso corrió en algún momento) */
SELECT Periodo, Tipo, COUNT(*) AS Alertas, MAX(CreatedAt) AS Ultima
FROM dbo.Vacaciones_Alertas
GROUP BY Periodo, Tipo
ORDER BY Ultima DESC;

/* Outbox: estado de los correos */
SELECT Estado, COUNT(*) AS Cantidad, MIN(ProgramadaEl) AS MasAntigua, MAX(ProgramadaEl) AS MasReciente
FROM dbo.Vacaciones_Notificaciones
GROUP BY Estado;

/* ---------------------------------------------------------------------------
   8.4 Positions: existencia y efecto en GET /api/users
   --------------------------------------------------------------------------- */
SELECT
    CASE WHEN OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL THEN 'EXISTE' ELSE 'NO EXISTE' END AS Positions,
    (SELECT COUNT(*) FROM sys.foreign_keys WHERE name = 'FK_Users_Positions') AS FkUsersPositions;

IF OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS Filas FROM dbo.Positions;
ELSE
    SELECT 'Positions ausente: GET /api/users fallara (JOIN en UserService.cs:22)' AS Consecuencia;

/* ---------------------------------------------------------------------------
   8.5 Huérfanos de EmpleadoPeriodos (habilitar FK)
   --------------------------------------------------------------------------- */
SELECT COUNT_BIG(*) AS Huerfanos
FROM dbo.EmpleadoPeriodos ep
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados e WHERE e.EmployeeID = ep.EmployeeID);

SELECT TOP (100) ep.PeriodoID, ep.EmployeeID, ep.HireDateAnterior, ep.FechaCese
FROM dbo.EmpleadoPeriodos ep
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados e WHERE e.EmployeeID = ep.EmployeeID)
ORDER BY ep.PeriodoID;

/* ---------------------------------------------------------------------------
   8.6 Las 8 tablas del script 40 + las 2 estructuras críticas + C1
   --------------------------------------------------------------------------- */
SELECT v.Tabla,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'AUSENTE' END AS Estado
FROM (VALUES
    ('Vacaciones_ReporteExcel'),('Vacaciones_AsignacionBorrador'),('Vacaciones_Cierres'),
    ('Vacaciones_Movimientos_Auditoria'),('Vacaciones_EstadoEmpleado'),
    ('Vacaciones_StgLote'),('Vacaciones_StgReporteExcel'),('Vacaciones_StgMapeoSolicitudes'),
    ('Vacaciones_Conciliacion'),('Planificacion_Conciliacion_Log')
) AS v(Tabla);

IF OBJECT_ID(N'dbo.Vacaciones_ReporteExcel', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS FilasC1 FROM dbo.Vacaciones_ReporteExcel;

/* ---------------------------------------------------------------------------
   8.7 Cobertura de rutas en el menú (N3: la pantalla de alertas sin sección)
   --------------------------------------------------------------------------- */
SELECT Route, Title, SectionGroup, IsActive
FROM dbo.PortalSections
WHERE Route LIKE '/control-vacaciones/%'
   OR Route LIKE '/admin/%'
ORDER BY Route;

/* La ruta de alertas existe como página pero puede no estar en el menú */
SELECT
    '/control-vacaciones/alertas' AS RutaBuscada,
    CASE WHEN EXISTS (SELECT 1 FROM dbo.PortalSections
                      WHERE Route = '/control-vacaciones/alertas')
         THEN 'EN MENU' ELSE 'SOLO POR URL' END AS Cobertura,
    '/admin/permisos' AS RutaCatalogo,
    CASE WHEN EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = '/admin/permisos')
         THEN 'EN MENU' ELSE 'SOLO POR URL' END AS CoberturaCatalogo;

/* ---------------------------------------------------------------------------
   8.8 Estado de la iniciativa Zoho / ceses (excluidas de evaluación)
   --------------------------------------------------------------------------- */
SELECT v.Tabla, v.Script,
       CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'PENDIENTE' END AS Estado
FROM (VALUES
    ('CesadoProceso','56'),('TrasladoActivos','56'),('TrasladoActivosHistorial','56'),
    ('ZohoSyncEstado','56'),('ZohoSyncLog','56'),('PortalExternoAcceso','56'),
    ('PortalExternoConsultaLog','56'),('ZohoKardex','71'),('ZohoKardexDetalle','71'),
    ('ZohoKardexHistorial','71'),('CesadoProcesoActivos','73'),('CesadoProcesoHistorial','73')
) AS v(Tabla, Script)
ORDER BY v.Script, v.Tabla;

/* ---------------------------------------------------------------------------
   8.9 ¿Algún agente externo (trigger o SQL Agent) escribe en las tablas
       que el código no escribe? Si aparece algo aquí, la conclusión de
       "sin productor" cambia.
   --------------------------------------------------------------------------- */
SELECT OBJECT_NAME(t.parent_id) AS Tabla, t.name AS Trigger_, t.is_disabled
FROM sys.triggers t
WHERE t.is_ms_shipped = 0;

IF OBJECT_ID(N'msdb.dbo.sysjobs') IS NOT NULL
    SELECT j.name AS Job, s.step_name, s.command
    FROM msdb.dbo.sysjobs j
    JOIN msdb.dbo.sysjobsteps s ON s.job_id = j.job_id
    WHERE s.command LIKE '%Vacaciones_Alertas%'
       OR s.command LIKE '%MPAV_%'
       OR s.command LIKE '%Vacaciones_Notificaciones%';

/* ---------------------------------------------------------------------------
   8.10 Cierre: conteo por estado de utilización (lectura rápida ejecutiva)
   --------------------------------------------------------------------------- */
SELECT 'Tablas en la base' AS Metrica, COUNT(*) AS Valor FROM sys.tables WHERE is_ms_shipped = 0
UNION ALL SELECT 'Vistas en la base', COUNT(*) FROM sys.views WHERE is_ms_shipped = 0
UNION ALL SELECT 'Tablas vacias (0 filas)',
       (SELECT COUNT(*) FROM (
            SELECT t.object_id
            FROM sys.tables t
            WHERE t.is_ms_shipped = 0
              AND (SELECT SUM(p.rows) FROM sys.partitions p
                    WHERE p.object_id = t.object_id AND p.index_id IN (0,1)) = 0
        ) AS v)
UNION ALL SELECT 'Triggers', COUNT(*) FROM sys.triggers WHERE is_ms_shipped = 0
UNION ALL SELECT 'Procedimientos', COUNT(*) FROM sys.procedures WHERE is_ms_shipped = 0;
