/* ============================================================================
   04_integridad_referencial.sql
   ----------------------------------------------------------------------------
   Objetivo : Verificar FKs reales vs esperadas, FKs deshabilitadas o no
              confiables, y huérfanos en las relaciones sin FK (R8).
   *** 100 % SOLO LECTURA *** — sin DDL ni DML.
   --------------------------------------------------------------------------- */

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

/* ---------------------------------------------------------------------------
   1. FUERZA DE LAS FK: deshabilitadas o "no confiables".
      is_not_trusted = 1 significa que la FK existe pero el optimizador no puede
      confiar en ella (se creó WITH NOCHECK o se deshabilitó).
      FK_Empleados_BossMap se creó WITH NOCHECK en el script 61 → probable 1.
   --------------------------------------------------------------------------- */
SELECT
    fk.name                       AS ForeignKey,
    OBJECT_NAME(fk.parent_object_id)   AS TablaHija,
    OBJECT_NAME(fk.referenced_object_id) AS TablaPadre,
    fk.is_disabled,
    fk.is_not_trusted,
    fk.is_not_for_replication,
    fk.delete_referential_action_desc AS OnDelete,
    fk.update_referential_action_desc AS OnUpdate
FROM sys.foreign_keys AS fk
WHERE fk.is_ms_shipped = 0
  AND (fk.is_disabled = 1 OR fk.is_not_trusted = 1)
ORDER BY fk.name;

/* ---------------------------------------------------------------------------
   2. RESUMEN de FK por tabla hija (¿cuántas relaciones reales tiene cada una?)
   --------------------------------------------------------------------------- */
SELECT
    OBJECT_NAME(fk.parent_object_id) AS TablaHija,
    COUNT(*)                         AS FKsSalientes,
    SUM(CASE WHEN fk.delete_referential_action_desc = 'CASCADE' THEN 1 ELSE 0 END) AS ConCascade
FROM sys.foreign_keys AS fk
WHERE fk.is_ms_shipped = 0
GROUP BY OBJECT_NAME(fk.parent_object_id)
ORDER BY FKsSalientes DESC, TablaHija;

/* ---------------------------------------------------------------------------
   3. TABLAS QUE DEBERÍAN TENER FK Y NO LA TIENEN (diseño, no necesariamente error)
   --------------------------------------------------------------------------- */
SELECT
    v.Tabla, v.Columna, v.Deberia, v.Observacion,
    (SELECT COUNT(*) FROM sys.foreign_key_columns AS fkc
      JOIN sys.foreign_keys AS fk ON fk.object_id = fkc.constraint_object_id
     WHERE fkc.parent_object_id = OBJECT_ID(N'dbo.' + v.Tabla)
       AND COL_NAME(fkc.parent_object_id, fkc.parent_column_id) = v.Columna) AS TieneFK
FROM (VALUES
    ('EmpleadoPeriodos',            'EmployeeID',          'SI', 'Unica tabla de empleado sin FK (R8)'),
    ('Log_Impersonation',           'AdminUserID',         'NO', 'Sin FK a proposito (auditoria)'),
    ('Log_Impersonation',           'ImpersonatedEmployeeID','NO','Sin FK a proposito (auditoria)'),
    ('SyncBukLog',                  'ConnectionID',        'NO', 'Sin FK por diseno'),
    ('Vacaciones_Movimientos',      'ReferenciaID',        'NO', 'Referencia logica (Solicitud/Traspaso)'),
    ('Vacaciones_Movimientos',      'MovimientoAnteriorID','SI', 'Debe tener FK (37)'),
    ('Vacaciones_Conciliacion',     'LoteID',              'NO', 'Referencia logica a lote C1'),
    ('Vacaciones_LedgerFinal',      'LoteOrigen',          'NO', 'Referencia logica a lote C1'),
    ('Vacaciones_ReporteExcel',     'LoteID',              'NO', 'Lote sin tabla cabecera'),
    ('Indicadores_Snapshot_Mensual','AreaID',              'NO', 'Foto historica intencional'),
    ('Indicadores_Snapshot_Mensual','CargoID',             'NO', 'Foto historica intencional'),
    ('Indicadores_Snapshot_Mensual','BossEmployeeID',      'NO', 'Foto historica intencional'),
    ('MPAV_Auditoria',              'PeriodId',            'NO', 'Auditoria sobrevive al periodo'),
    ('Vacaciones_Periodos',         'VacationDefinitionID','NO', 'Tabla retirada (no existe)')
) AS v(Tabla, Columna, Deberia, Observacion)
ORDER BY v.Tabla, v.Columna;

/* ---------------------------------------------------------------------------
   4. HUÉRFANOS en la relación EmpleadoPeriodos -> Empleados (R8)
      Si esta consulta devuelve filas, añadir la FK requiere limpieza previa.
   --------------------------------------------------------------------------- */
SELECT COUNT_BIG(*) AS PeriodosHuerfanos
FROM dbo.EmpleadoPeriodos AS ep
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = ep.EmployeeID);

/* Detalle (limitado) de los huérfanos */
SELECT TOP (200) ep.PeriodoID, ep.EmployeeID, ep.HireDateAnterior, ep.FechaCese
FROM dbo.EmpleadoPeriodos AS ep
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = ep.EmployeeID)
ORDER BY ep.PeriodoID;

/* ---------------------------------------------------------------------------
   5. HUÉRFANOS en las demás relaciones críticas del motor de vacaciones
   --------------------------------------------------------------------------- */
-- 5.1 Solicitudes sin empleado
SELECT COUNT_BIG(*) AS SolicitudesSinEmpleado
FROM dbo.Solicitudes_Vacaciones AS s
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = s.EmployeeID);

-- 5.2 Movimientos sin empleado (la FK lo impide; esto detecta FK no confiable)
SELECT COUNT_BIG(*) AS MovimientosSinEmpleado
FROM dbo.Vacaciones_Movimientos AS m
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = m.EmployeeID);

-- 5.3 Movimiento anterior inexistente
SELECT COUNT_BIG(*) AS MovimientosConAnteriorInexistente
FROM dbo.Vacaciones_Movimientos AS m
WHERE m.MovimientoAnteriorID IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos AS p WHERE p.MovimientoID = m.MovimientoAnteriorID);

-- 5.4 Asignaciones apuntando a movimientos o solicitudes inexistentes
SELECT COUNT_BIG(*) AS AsignacionesHuerfanas
FROM dbo.Solicitud_Asignaciones AS a
WHERE NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos AS m WHERE m.MovimientoID = a.MovimientoID)
   OR NOT EXISTS (SELECT 1 FROM dbo.Solicitudes_Vacaciones AS s WHERE s.VacationID = a.VacationID);

-- 5.5 Ledger C4 sin empleado
SELECT COUNT_BIG(*) AS LedgerSinEmpleado
FROM dbo.Vacaciones_LedgerFinal AS l
WHERE NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = l.EmployeeID);

-- 5.6 Usuarios sin empleado (la columna es nullable: se informa, no es error)
SELECT COUNT_BIG(*) AS UsuariosSinEmpleado
FROM dbo.Usuarios AS u
WHERE u.EmployeeID IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Empleados AS e WHERE e.EmployeeID = u.EmployeeID);

/* ---------------------------------------------------------------------------
   6. Duplicados que los índices únicos filtrados deberían impedir.
      Si devuelven filas, el índice único no existe o no está aplicado.
   --------------------------------------------------------------------------- */
-- 6.1 Un solo Goce vigente por solicitud (UX_Mov_Idempotencia)
SELECT COUNT(*) AS SolicitudesConGoceDuplicado
FROM (
    SELECT ReferenciaID
    FROM dbo.Vacaciones_Movimientos
    WHERE ReferenciaTipo = 'Solicitud' AND Estado = 'Vigente' AND TipoMovimiento = 'Goce'
    GROUP BY ReferenciaID
    HAVING COUNT(*) > 1
) AS d;

-- 6.2 Un solo Ledger vigente por empleado+periodo+tipo (UX_Ledger_...)
SELECT COUNT(*) AS LedgerDuplicadoVigente
FROM (
    SELECT EmployeeID, Periodo, Tipo
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1
    GROUP BY EmployeeID, Periodo, Tipo
    HAVING COUNT(*) > 1
) AS d;

-- 6.3 Un solo lote de remapeo abierto por empleado (UX_Remapeo_Lotes_Empleado_Abierto)
IF OBJECT_ID(N'dbo.Remapeo_Lotes', N'U') IS NOT NULL
    SELECT COUNT(*) AS RemapeosAbiertosDuplicados
    FROM (
        SELECT EmployeeID
        FROM dbo.Remapeo_Lotes
        WHERE Estado = 'Abierto'
        GROUP BY EmployeeID
        HAVING COUNT(*) > 1
    ) AS d;

/* ---------------------------------------------------------------------------
   7. Integridad de los "enlaces lógicos" entre el libro y las C2
      (Convenios_Acumulacion.MovimientoID y Acuerdos_Compra.MovimientoID)
   --------------------------------------------------------------------------- */
SELECT COUNT_BIG(*) AS ConveniosConMovimientoInexistente
FROM dbo.Convenios_Acumulacion AS c
WHERE c.MovimientoID IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos AS m WHERE m.MovimientoID = c.MovimientoID);

SELECT COUNT_BIG(*) AS AcuerdosConMovimientoInexistente
FROM dbo.Acuerdos_Compra AS a
WHERE a.MovimientoID IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos AS m WHERE m.MovimientoID = a.MovimientoID);
