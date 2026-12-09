-- Reconstruye 6903 y 6881 con el modelo de movimientos uno por uno.
-- Reglas:
--   * Ganadas: +30 en Legales, Fecha = FinPeriodo.
--   * Vencidas: al MaximoGoce + 1 dia, salen de Legales y entran como Ganadas
--     en Legales_Vencidas o Legales_Vencidas_Acumuladas.
--   * Tomadas: un movimiento por asignacion, dias positivos.
--   * Compensadas: un movimiento por acuerdo, dias positivos.
--   * Convenio: solo 6903 2020-2021 (9 dias acumulados).
--   * Truncas: no se tocan.
--   * Adelantadas: normaliza Goce/Adelantada -> Tomadas/Adelantadas y dias positivos.
--   * 12484: quita Adelantadas y deja solo Truncas del periodo actual.
--
-- @Aplicar = 0 -> simulacion con ROLLBACK
-- @Aplicar = 1 -> aplica y COMMIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Hoy DATE = CAST(GETDATE() AS date);
DECLARE @Actor NVARCHAR(100) = N'rebuild-movimientos-v2';

IF OBJECT_ID('tempdb..#Targets') IS NOT NULL DROP TABLE #Targets;
IF OBJECT_ID('tempdb..#Assign') IS NOT NULL DROP TABLE #Assign;
IF OBJECT_ID('tempdb..#Accum') IS NOT NULL DROP TABLE #Accum;
IF OBJECT_ID('tempdb..#Ganadas') IS NOT NULL DROP TABLE #Ganadas;
IF OBJECT_ID('tempdb..#Transfer') IS NOT NULL DROP TABLE #Transfer;
IF OBJECT_ID('tempdb..#Tomadas') IS NOT NULL DROP TABLE #Tomadas;
IF OBJECT_ID('tempdb..#Comp') IS NOT NULL DROP TABLE #Comp;

CREATE TABLE #Targets (EmployeeID INT NOT NULL PRIMARY KEY);
INSERT INTO #Targets (EmployeeID) VALUES (6903), (6881);

CREATE TABLE #Accum (EmployeeID INT NOT NULL, Periodo NVARCHAR(20) NOT NULL, PRIMARY KEY (EmployeeID, Periodo));
INSERT INTO #Accum (EmployeeID, Periodo) VALUES (6903, '2020-2021');

CREATE TABLE #Assign (
    EmployeeID INT NOT NULL,
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL,
    Fecha DATE NOT NULL
);

INSERT INTO #Assign (EmployeeID, VacationID, Bolsa, Periodo, Dias, Fecha)
SELECT m.EmployeeID,
       a.VacationID,
       a.Bolsa,
       a.Periodo,
       a.Dias,
       COALESCE(CAST(s.ApprovedAt AS date), s.StartDate)
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
WHERE m.TipoMovimiento IN ('Goce', 'Tomadas');

-- 6903: los 9 dias de 2020-2021 pasan a la bolsa acumulada.
UPDATE #Assign
SET Bolsa = 'Legales_Vencidas_Acumuladas'
WHERE EmployeeID = 6903
  AND Periodo = '2020-2021'
  AND Bolsa = 'Legales_Vencidas'
  AND Dias = 9.00;

-- Validacion: cada solicitud debe seguir cuadrando con su CalendarDays.
SELECT a.VacationID, s.CalendarDays, SUM(a.Dias) AS Asignado,
       CASE WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'DESCUADRE' ELSE 'OK' END AS Estado
FROM #Assign a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
GROUP BY a.VacationID, s.CalendarDays
HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01;

BEGIN TRANSACTION;

-- Limpieza de lo reconstruible. Las Truncas se conservan.
DELETE c FROM Convenios_Acumulacion c JOIN #Targets t ON t.EmployeeID = c.EmployeeID;
DELETE c FROM Acuerdos_Compra c JOIN #Targets t ON t.EmployeeID = c.EmployeeID;

UPDATE m SET MovimientoAnteriorID = NULL
FROM Vacaciones_Movimientos m JOIN #Targets t ON t.EmployeeID = m.EmployeeID;

DELETE a
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
WHERE m.TipoMovimiento IN ('Goce', 'Tomadas', 'Devengo', 'Ganadas',
                           'Compensacion', 'Compensadas', 'Vencimiento', 'Vencidas');

DELETE m
FROM Vacaciones_Movimientos m
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
WHERE m.TipoMovimiento IN ('Goce', 'Tomadas', 'Devengo', 'Ganadas',
                           'Compensacion', 'Compensadas', 'Vencimiento', 'Vencidas');

-- Ganadas anuales.
CREATE TABLE #Ganadas (
    EmployeeID INT NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    MovimientoID INT NOT NULL,
    PRIMARY KEY (EmployeeID, Periodo)
);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.EmployeeID, INSERTED.Periodo, INSERTED.MovimientoID
       INTO #Ganadas (EmployeeID, Periodo, MovimientoID)
SELECT l.EmployeeID, 'Ganadas', 'Legales', l.Periodo, l.FinPeriodo, l.Ganadas,
       'Cierre', NULL, N'Ganadas del periodo', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #Targets t ON t.EmployeeID = l.EmployeeID
WHERE l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Ganadas > 0
  AND l.FinPeriodo IS NOT NULL;

-- Vencidas: salida de Legales y entrada como Ganadas en la bolsa vencida.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
SELECT l.EmployeeID, 'Vencidas', 'Legales', l.Periodo, DATEADD(day, 1, l.MaximoGoce), l.Vencidas,
       'Vencimiento', g.MovimientoID, N'Vencimiento de Legales', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #Targets t ON t.EmployeeID = l.EmployeeID
JOIN #Ganadas g ON g.EmployeeID = l.EmployeeID AND g.Periodo = l.Periodo
WHERE l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Vencidas > 0
  AND l.MaximoGoce IS NOT NULL
  AND DATEADD(day, 1, l.MaximoGoce) <= @Hoy;

CREATE TABLE #Transfer (
    EmployeeID INT NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    MovimientoID INT NOT NULL,
    PRIMARY KEY (EmployeeID, Periodo, Bolsa)
);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.EmployeeID, INSERTED.Periodo, INSERTED.Bolsa, INSERTED.MovimientoID
       INTO #Transfer (EmployeeID, Periodo, Bolsa, MovimientoID)
SELECT l.EmployeeID,
       'Ganadas',
       CASE WHEN acc.EmployeeID IS NULL THEN 'Legales_Vencidas' ELSE 'Legales_Vencidas_Acumuladas' END,
       l.Periodo,
       DATEADD(day, 1, l.MaximoGoce),
       l.Vencidas,
       'Vencimiento', g.MovimientoID, N'Ganadas de dias vencidos', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #Targets t ON t.EmployeeID = l.EmployeeID
JOIN #Ganadas g ON g.EmployeeID = l.EmployeeID AND g.Periodo = l.Periodo
LEFT JOIN #Accum acc ON acc.EmployeeID = l.EmployeeID AND acc.Periodo = l.Periodo
WHERE l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Vencidas > 0
  AND l.MaximoGoce IS NOT NULL
  AND DATEADD(day, 1, l.MaximoGoce) <= @Hoy;

-- Tomadas: un movimiento por asignacion.
CREATE TABLE #Tomadas (
    EmployeeID INT NOT NULL,
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    MovimientoID INT NOT NULL,
    PRIMARY KEY (EmployeeID, VacationID, Bolsa, Periodo)
);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.EmployeeID, INSERTED.ReferenciaID, INSERTED.Bolsa, INSERTED.Periodo, INSERTED.MovimientoID
       INTO #Tomadas (EmployeeID, VacationID, Bolsa, Periodo, MovimientoID)
SELECT a.EmployeeID, 'Tomadas', a.Bolsa, a.Periodo, a.Fecha, a.Dias,
       'Solicitud', a.VacationID, N'Tomadas por solicitud', 'Vigente', @Actor, @Ahora
FROM #Assign a;

INSERT INTO Solicitud_Asignaciones
    (VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl)
SELECT a.VacationID, t.MovimientoID, a.Bolsa, a.Periodo, a.Dias, CAST(a.Fecha AS datetime2)
FROM #Assign a
JOIN #Tomadas t ON t.EmployeeID = a.EmployeeID
               AND t.VacationID = a.VacationID
               AND t.Bolsa = a.Bolsa
               AND t.Periodo = a.Periodo;

UPDATE s
SET EstadoMapeo = 'Mapeada',
    RequiereAuditoria = 0
FROM Solicitudes_Vacaciones s
WHERE EXISTS (SELECT 1 FROM #Assign a WHERE a.VacationID = s.VacationID);

-- Compensadas de 6903: 15 en 2023-2024; 13 + 2 en 2024-2025.
CREATE TABLE #Comp (
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL,
    Fecha DATE NOT NULL,
    PRIMARY KEY (Periodo, Dias)
);

INSERT INTO #Comp (Periodo, Dias, Fecha) VALUES
    ('2023-2024', 15.00, '2024-02-01'),
    ('2024-2025', 13.00, '2025-02-01'),
    ('2024-2025',  2.00, '2025-02-16');

DECLARE @CompMov TABLE (Periodo NVARCHAR(20), Dias DECIMAL(10,2), MovimientoID INT);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.Periodo, INSERTED.Dias, INSERTED.MovimientoID
       INTO @CompMov (Periodo, Dias, MovimientoID)
SELECT 6903, 'Compensadas', 'Legales', c.Periodo, c.Fecha, c.Dias,
       'Compra', NULL, N'Compra de vacaciones', 'Vigente', @Actor, @Ahora
FROM #Comp c;

INSERT INTO Acuerdos_Compra
    (EmployeeID, PeriodoComprado, DiasComprados, MontoPagado, FechaDocumento,
     NumeroDocumentoLegal, Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
SELECT 6903, cm.Periodo, cm.Dias, NULL, c.Fecha,
       NULL, 'Aprobado', @Ahora, 0, 0, cm.MovimientoID
FROM @CompMov cm
JOIN #Comp c ON c.Periodo = cm.Periodo AND c.Dias = cm.Dias;

-- Convenio de 6903 2020-2021 por 9 dias.
INSERT INTO Convenios_Acumulacion
    (EmployeeID, PeriodoAcumulado, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal,
     Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
SELECT 6903, '2020-2021', 9.00, '2022-04-04', NULL,
       'Activo', @Ahora, 0, 0, tr.MovimientoID
FROM #Transfer tr
WHERE tr.EmployeeID = 6903
  AND tr.Periodo = '2020-2021'
  AND tr.Bolsa = 'Legales_Vencidas_Acumuladas';

-- Ledger: la fila de Vencidas de 6903 2020-2021 ahora tiene convenio.
UPDATE l
SET Ganadas = 9, Tomadas = 9, Compensadas = 0, Adelantadas = 0,
    Vencidas = 0, Truncas = 0, Acumuladas = 0, SaldoPendiente = 0,
    MaximoGoce = '2023-04-03', CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
WHERE l.EmployeeID = 6903
  AND l.Periodo = '2020-2021'
  AND l.Tipo = 'Legales_Vencidas'
  AND l.EsVigente = 1;

-- Adelantadas: normaliza los movimientos ya creados.
UPDATE m
SET TipoMovimiento = 'Tomadas',
    Bolsa = 'Adelantadas',
    Dias = ABS(m.Dias)
FROM Vacaciones_Movimientos m
WHERE m.Bolsa IN ('Adelantada', 'Adelantadas')
  AND m.TipoMovimiento IN ('Goce', 'Tomadas')
  AND m.Estado = 'Vigente';

UPDATE a
SET Bolsa = 'Adelantadas'
FROM Solicitud_Asignaciones a
WHERE a.Bolsa = 'Adelantada';

-- 12484: sin solicitud pendiente; solo deja las Truncas del periodo actual.
UPDATE Vacaciones_LedgerFinal
SET Tomadas = 0,
    Adelantadas = 0,
    Compensadas = 0,
    Vencidas = 0,
    Acumuladas = 0,
    SaldoPendiente = Truncas,
    CalculadoEl = @Ahora
WHERE EmployeeID = 12484
  AND Periodo = '2026-2027'
  AND Tipo = 'Legales'
  AND EsVigente = 1;

-- Solicitudes rechazadas/eliminadas: se marcan y se limpian sus derivados.
UPDATE s
SET RequiereAuditoria = 1
FROM Solicitudes_Vacaciones s
JOIN #Targets t ON t.EmployeeID = s.EmployeeID
WHERE s.Status <> 'approved';

DELETE a
FROM Solicitud_Asignaciones a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
JOIN #Targets t ON t.EmployeeID = s.EmployeeID
WHERE s.Status <> 'approved';

DELETE m
FROM Vacaciones_Movimientos m
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
WHERE m.ReferenciaTipo = 'Solicitud'
  AND NOT EXISTS (SELECT 1 FROM Solicitud_Asignaciones a WHERE a.MovimientoID = m.MovimientoID);

-- Resumen para validar.
SELECT m.EmployeeID, m.TipoMovimiento, m.Bolsa, COUNT(*) AS Movimientos,
       CAST(SUM(m.Dias) AS decimal(10,2)) AS Dias
FROM Vacaciones_Movimientos m
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
WHERE m.Estado = 'Vigente'
GROUP BY m.EmployeeID, m.TipoMovimiento, m.Bolsa
ORDER BY m.EmployeeID, m.TipoMovimiento, m.Bolsa;

SELECT a.VacationID, s.CalendarDays, SUM(a.Dias) AS Asignado,
       CASE WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'DESCUADRE' ELSE 'OK' END AS Estado
FROM Solicitud_Asignaciones a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
JOIN #Targets t ON t.EmployeeID = m.EmployeeID
GROUP BY a.VacationID, s.CalendarDays
HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01;

IF @Aplicar = 1
    COMMIT TRANSACTION;
ELSE
    ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;




