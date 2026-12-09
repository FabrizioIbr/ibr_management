-- Mapeo automático de Adelantadas usando solo:
--   Solicitudes_Vacaciones -> Vacaciones_Movimientos -> Solicitud_Asignaciones
--
-- Regla segura:
--   * Toma el periodo actual de Vacaciones_LedgerFinal (Tipo='Legales', EsVigente=1).
--   * Solo mapea empleados donde la suma de solicitudes aprobadas pendientes,
--     dentro de ese periodo, es EXACTAMENTE igual a Adelantadas.
--   * Crea un Goce por solicitud y su asignación en Bolsa='Adelantada'.
--   * Los empleados donde la suma no coincide se listan para revisión; NO se tocan.
--
-- @Aplicar = 0 -> simulación (hace ROLLBACK y muestra lo que haría)
-- @Aplicar = 1 -> aplica y hace COMMIT
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Hoy DATE = CAST(GETDATE() AS date);

IF OBJECT_ID('tempdb..#Ledger') IS NOT NULL DROP TABLE #Ledger;
IF OBJECT_ID('tempdb..#Pendientes') IS NOT NULL DROP TABLE #Pendientes;
IF OBJECT_ID('tempdb..#Resumen') IS NOT NULL DROP TABLE #Resumen;
IF OBJECT_ID('tempdb..#Mapeables') IS NOT NULL DROP TABLE #Mapeables;
IF OBJECT_ID('tempdb..#Revisar') IS NOT NULL DROP TABLE #Revisar;

-- Periodo actual por empleado: el más reciente que ya inició.
;WITH LedgerActual AS (
    SELECT EmployeeID, Periodo, InicioPeriodo, FinPeriodo, Adelantadas, Tomadas, Truncas, SaldoPendiente,
           ROW_NUMBER() OVER (
               PARTITION BY EmployeeID
               ORDER BY CASE WHEN InicioPeriodo IS NOT NULL AND InicioPeriodo <= @Hoy THEN 0 ELSE 1 END,
                        InicioPeriodo DESC, Periodo DESC) rn
    FROM Vacaciones_LedgerFinal
    WHERE EsVigente = 1 AND Tipo = 'Legales' AND Adelantadas > 0
)
SELECT EmployeeID, Periodo, InicioPeriodo, FinPeriodo, Adelantadas, Tomadas, Truncas, SaldoPendiente
INTO #Ledger
FROM LedgerActual
WHERE rn = 1;

-- Solicitudes aprobadas pendientes, dentro del periodo del empleado.
SELECT l.EmployeeID, l.Periodo, l.Adelantadas, s.VacationID, s.StartDate, s.CalendarDays
INTO #Pendientes
FROM #Ledger l
JOIN Solicitudes_Vacaciones s ON s.EmployeeID = l.EmployeeID
WHERE s.Status = 'approved'
  AND s.RequiereAuditoria = 0
  AND (l.InicioPeriodo IS NULL OR s.StartDate >= l.InicioPeriodo)
  AND (l.FinPeriodo IS NULL OR s.StartDate <= l.FinPeriodo)
  AND NOT EXISTS (
      SELECT 1 FROM Vacaciones_Movimientos m
      WHERE m.EmployeeID = s.EmployeeID
        AND m.TipoMovimiento IN ('Goce', 'Tomadas')
        AND m.ReferenciaTipo = 'Solicitud'
        AND m.ReferenciaID = s.VacationID
        AND m.Estado = 'Vigente');

SELECT EmployeeID, Periodo, Adelantadas,
       COUNT(*) AS Solicitudes,
       SUM(CalendarDays) AS DiasPendientes
INTO #Resumen
FROM #Pendientes
GROUP BY EmployeeID, Periodo, Adelantadas;

-- Solo los que cuadran exactamente.
SELECT r.EmployeeID, r.Periodo, r.Adelantadas, r.Solicitudes, r.DiasPendientes
INTO #Mapeables
FROM #Resumen r
WHERE ABS(r.Adelantadas - r.DiasPendientes) <= 0.01;

-- Los que no cuadran o no tienen solicitudes pendientes.
SELECT l.EmployeeID, l.Periodo, l.Adelantadas,
       ISNULL(r.Solicitudes, 0) AS Solicitudes,
       ISNULL(r.DiasPendientes, 0) AS DiasPendientes,
       CAST(l.Adelantadas - ISNULL(r.DiasPendientes, 0) AS decimal(10, 2)) AS Diferencia,
       CASE WHEN r.EmployeeID IS NULL THEN 'SIN SOLICITUDES PENDIENTES' ELSE 'DIFERENCIA' END AS Motivo
INTO #Revisar
FROM #Ledger l
LEFT JOIN #Resumen r ON r.EmployeeID = l.EmployeeID AND r.Periodo = l.Periodo
WHERE (r.EmployeeID IS NOT NULL AND ABS(l.Adelantadas - r.DiasPendientes) > 0.01)
   OR (r.EmployeeID IS NULL AND NOT EXISTS (
           SELECT 1 FROM Vacaciones_Movimientos g
           WHERE g.EmployeeID = l.EmployeeID
             AND g.TipoMovimiento IN ('Goce', 'Tomadas')
             AND g.Estado = 'Vigente'));

BEGIN TRANSACTION;

-- 2. Un movimiento Tomadas por solicitud.
DECLARE @Goces TABLE
(
    MovimientoID INT,
    VacationID INT,
    Periodo NVARCHAR(20)
);

INSERT INTO Vacaciones_Movimientos
(
    EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
    ReferenciaTipo, ReferenciaID, Motivo, Estado,
    CreadoPor, CreadoEl
)
OUTPUT INSERTED.MovimientoID, INSERTED.ReferenciaID, INSERTED.Periodo
       INTO @Goces (MovimientoID, VacationID, Periodo)
SELECT p.EmployeeID, 'Tomadas', 'Adelantadas', p.Periodo, p.StartDate, p.CalendarDays,
       'Solicitud', p.VacationID, 'Mapeo automático de Adelantadas', 'Vigente',
       'SQL Mapeo', @Ahora
FROM #Pendientes p
JOIN #Mapeables m ON m.EmployeeID = p.EmployeeID AND m.Periodo = p.Periodo
WHERE NOT EXISTS (
    SELECT 1 FROM Vacaciones_Movimientos x
    WHERE x.EmployeeID = p.EmployeeID
      AND x.TipoMovimiento IN ('Goce', 'Tomadas')
      AND x.ReferenciaTipo = 'Solicitud'
      AND x.ReferenciaID = p.VacationID
      AND x.Estado = 'Vigente');

-- 3. Detalle del movimiento Tomadas.
INSERT INTO Solicitud_Asignaciones
(
    VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl
)
SELECT g.VacationID, g.MovimientoID, 'Adelantadas', g.Periodo, s.CalendarDays, @Ahora
FROM @Goces g
JOIN Solicitudes_Vacaciones s ON s.VacationID = g.VacationID;

-- 4. Marcar las solicitudes como mapeadas.
UPDATE s
SET EstadoMapeo = 'Mapeada'
FROM Solicitudes_Vacaciones s
WHERE s.EstadoMapeo <> 'Mapeada'
  AND EXISTS (
      SELECT 1 FROM Vacaciones_Movimientos m
      WHERE m.EmployeeID = s.EmployeeID
        AND m.TipoMovimiento IN ('Goce', 'Tomadas')
        AND m.ReferenciaTipo = 'Solicitud'
        AND m.ReferenciaID = s.VacationID
        AND m.Estado = 'Vigente');

IF @Aplicar = 1
    COMMIT TRANSACTION;
ELSE
    ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACIÓN (ROLLBACK)' END AS Modo,
       (SELECT COUNT(*) FROM #Mapeables) AS EmpleadosMapeables,
       (SELECT COUNT(*) FROM #Pendientes p
        JOIN #Mapeables m ON m.EmployeeID = p.EmployeeID AND m.Periodo = p.Periodo) AS SolicitudesMapeables,
       (SELECT ISNULL(SUM(p.CalendarDays), 0) FROM #Pendientes p
        JOIN #Mapeables m ON m.EmployeeID = p.EmployeeID AND m.Periodo = p.Periodo) AS DiasMapeables,
       (SELECT COUNT(*) FROM @Goces) AS GocesCreados,
       (SELECT COUNT(*) FROM #Revisar) AS EmpleadosParaRevisar;

SELECT EmployeeID, Periodo, Adelantadas, Solicitudes, DiasPendientes, Diferencia, Motivo
FROM #Revisar
ORDER BY EmployeeID;







