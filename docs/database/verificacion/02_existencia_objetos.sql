/* ============================================================================
   02_existencia_objetos.sql
   ----------------------------------------------------------------------------
   Objetivo : Resolver uno por uno los objetos marcados "Sin verificar" y las
              dudas de existencia (Positions, tablas del portal externo,
              respaldos, tabla de conciliación de planificación).
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   ============================================================================ */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   1. POSITIONS — ¿existe? (R6)
      Si NO existe: GET /api/users falla, porque hace JOIN con Positions
      (UserService.cs:22) y Users.PositionID tiene FK hacia ella.
      Si EXISTE: el catálogo "posiciones" es usable y la tabla es Activa-legacy.
   --------------------------------------------------------------------------- */
SELECT
    'Positions' AS Objeto,
    CASE WHEN OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL THEN 'EXISTE' ELSE 'NO EXISTE' END AS Estado,
    (SELECT COUNT(*) FROM sys.foreign_keys
      WHERE name = N'FK_Users_Positions')                          AS FkUsersPositions,
    (SELECT COUNT(*) FROM sys.indexes
      WHERE name = N'PK__Position__60BB9A5974C9B127')               AS PkPositions;

IF OBJECT_ID(N'dbo.Positions', N'U') IS NOT NULL
    SELECT COUNT_BIG(*) AS FilasEnPositions FROM dbo.Positions;
ELSE
    PRINT 'Positions no existe: /api/users quedaria roto. Revisar R6.';

/* ---------------------------------------------------------------------------
   2. Las 4 tablas retiradas por el script 19 — deben estar AUSENTES.
      Si alguna existe, el script 19 no se aplicó o se recreó fuera de la cadena.
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla,
    CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'PRESENTE' ELSE 'AUSENTE (correcto)' END AS Estado
FROM (VALUES
    ('Vacaciones_Periodos'),
    ('Vacaciones_MasterSnapshot'),
    ('Vacaciones_MasterState'),
    ('Auditoria_Discrepancias')
) AS v(Tabla);

/* ---------------------------------------------------------------------------
   3. Las 8 tablas que el script 40 declaraba eliminar.
      Se espera que TODAS existan (el 40 no se aplicó).
      Si alguna falta, el 40 se ejecutó parcialmente → R2 crítico.
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla,
    CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'PRESENTE (correcto)' ELSE '*** AUSENTE: el script 40 se aplicó ***' END AS Estado
FROM (VALUES
    ('Vacaciones_ReporteExcel'),
    ('Vacaciones_AsignacionBorrador'),
    ('Vacaciones_Cierres'),
    ('Vacaciones_Movimientos_Auditoria'),
    ('Vacaciones_EstadoEmpleado'),
    ('Vacaciones_StgLote'),
    ('Vacaciones_StgReporteExcel'),
    ('Vacaciones_StgMapeoSolicitudes')
) AS v(Tabla);

/* ---------------------------------------------------------------------------
   4. Tabla de conciliación de planificación (R3).
      El script 66 dice "NO ejecutar hasta confirmación" pero el código la usa.
   --------------------------------------------------------------------------- */
SELECT
    'Planificacion_Conciliacion_Log' AS Objeto,
    CASE WHEN OBJECT_ID(N'dbo.Planificacion_Conciliacion_Log', N'U') IS NOT NULL
         THEN 'EXISTE (R3 no aplica)' ELSE '*** AUSENTE: conciliar plan fallará (R3) ***' END AS Estado,
    COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'AntesJson')  AS TieneAntesJson,
    COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'DespuesJson') AS TieneDespuesJson;

/* ---------------------------------------------------------------------------
   5. Staging de remapeo — las 6 protegidas. Deben existir y NO se tocan.
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla,
    CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE (protegida)' ELSE 'AUSENTE' END AS Estado
FROM (VALUES
    ('Remapeo_Lotes'),
    ('Vacaciones_Movimientos_Temp'),
    ('Solicitud_Asignaciones_Temp'),
    ('Convenios_Acumulacion_Temp'),
    ('Acuerdos_Compra_Temp'),
    ('Vacaciones_LedgerFinal_Temp')
) AS v(Tabla);

-- Estado de los lotes de remapeo (sin modificar nada)
IF OBJECT_ID(N'dbo.Remapeo_Lotes', N'U') IS NOT NULL
    SELECT Estado, COUNT(*) AS Lotes
    FROM dbo.Remapeo_Lotes
    GROUP BY Estado
    ORDER BY Estado;

/* ---------------------------------------------------------------------------
   6. Dominio portal externo / ceses / Zoho.
      Se espera que existan las de los scripts 56/57/58/59 y FALTE las de 70–74
      (marcadas "NO ejecutar todavía").
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla,
    v.Script,
    CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'AUSENTE' END AS Estado,
    v.Esperado
FROM (VALUES
    ('CesadoProceso',                 '56', 'EXISTE'),
    ('TrasladoActivos',               '56', 'EXISTE'),
    ('TrasladoActivosHistorial',      '56', 'EXISTE'),
    ('ZohoSyncEstado',                '56', 'EXISTE'),
    ('ZohoSyncLog',                   '56', 'EXISTE'),
    ('PortalExternoAcceso',           '56', 'EXISTE'),
    ('PortalExternoConsultaLog',      '56', 'EXISTE'),
    ('ZohoKardex',                    '71', 'AUSENTE (no ejecutado)'),
    ('ZohoKardexDetalle',             '71', 'AUSENTE (no ejecutado)'),
    ('ZohoKardexHistorial',           '71', 'AUSENTE (no ejecutado)'),
    ('CesadoProcesoActivos',          '73', 'AUSENTE (no ejecutado)'),
    ('CesadoProcesoHistorial',        '73', 'AUSENTE (no ejecutado)')
) AS v(Tabla, Script, Esperado)
ORDER BY v.Script, v.Tabla;

/* ---------------------------------------------------------------------------
   7. Respaldos
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla,
    CASE WHEN OBJECT_ID(N'dbo.' + v.Tabla, N'U') IS NOT NULL THEN 'EXISTE' ELSE 'AUSENTE' END AS Estado,
    v.Nota
FROM (VALUES
    ('Vacaciones_Periodos_Bak_20261114',    'Escudo del script 19'),
    ('Empleados_Historico_Backup_20261127', 'Respaldo previo al borrado del script 55')
) AS v(Tabla, Nota);

/* ---------------------------------------------------------------------------
   8. Columnas clave que solo existen si ciertos scripts se aplicaron.
      (sirve para reconstruir qué se aplicó realmente)
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla, v.Columna, v.ScriptQueLaCrea,
    CASE WHEN COL_LENGTH(N'dbo.' + v.Tabla, v.Columna) IS NOT NULL THEN 'PRESENTE' ELSE 'AUSENTE' END AS Estado
FROM (VALUES
    ('Empleados',                     'Departamento',          '53'),
    ('Empleados',                     'BossIDMap',             '61'),
    ('Empleados',                     'MotivoCese',            'sin script (R10)'),
    ('Usuarios',                      'ExternalSubject',       '06'),
    ('Portals',                       'Code',                  '27'),
    ('Planificacion_Vacaciones',      'Connect_Id',            '65'),
    ('Planificacion_Vacaciones',      'SolicitudID',           '66'),
    ('Planificacion_Vacaciones',      'Origen',                '69'),
    ('Planificacion_Conciliacion_Log','AntesJson',             '67'),
    ('Vacaciones_Movimientos',        'EsAcumulada',           '37'),
    ('Vacaciones_Movimientos',        'MovimientoAnteriorID',  '37'),
    ('Vacaciones_LedgerFinal',        'EsVigente',             '34'),
    ('Vacaciones_Conciliacion',       'EvidenciaJSON',         '33'),
    ('MPAV_Periodos',                 'RowVersion',            '64'),
    ('EmpleadoPeriodos',              'CesadoProcesoID',       '70')
) AS v(Tabla, Columna, ScriptQueLaCrea)
ORDER BY v.Tabla, v.Columna;
