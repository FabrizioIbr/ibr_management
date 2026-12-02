-- Reconstruye el empleado 6935 con el modelo uno por uno:
--   Ganadas, Tomadas, Vencidas, Compensadas.
-- Las capacidades salen del propio Ledger vigente (columna Tomadas).
-- Truncas solo se leen de LedgerFinal; no se crean movimientos.
--
-- @Aplicar = 0 -> simulacion con ROLLBACK
-- @Aplicar = 1 -> aplica y COMMIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @EmployeeID INT = 6935;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Hoy DATE = CAST(GETDATE() AS date);
DECLARE @Actor NVARCHAR(100) = N'rebuild-movimientos-6935';

IF OBJECT_ID('tempdb..#Groups') IS NOT NULL DROP TABLE #Groups;
IF OBJECT_ID('tempdb..#Assign') IS NOT NULL DROP TABLE #Assign;
IF OBJECT_ID('tempdb..#Requests') IS NOT NULL DROP TABLE #Requests;
IF OBJECT_ID('tempdb..#Ganadas') IS NOT NULL DROP TABLE #Ganadas;
IF OBJECT_ID('tempdb..#Transfer') IS NOT NULL DROP TABLE #Transfer;
IF OBJECT_ID('tempdb..#Tomadas') IS NOT NULL DROP TABLE #Tomadas;
IF OBJECT_ID('tempdb..#Comp') IS NOT NULL DROP TABLE #Comp;

CREATE TABLE #Groups (
    GroupOrder INT NOT NULL PRIMARY KEY,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Capacity DECIMAL(10,2) NOT NULL,
    Remaining DECIMAL(10,2) NOT NULL
);

INSERT INTO #Groups (GroupOrder, Bolsa, Periodo, Capacity, Remaining)
SELECT ROW_NUMBER() OVER (
           ORDER BY l.Periodo,
                    CASE WHEN l.Tipo = 'Legales' THEN 0 ELSE 1 END,
                    l.Tipo),
       l.Tipo,
       l.Periodo,
       l.Tomadas,
       l.Tomadas
FROM Vacaciones_LedgerFinal l
WHERE l.EmployeeID = @EmployeeID
  AND l.EsVigente = 1
  AND l.Tipo IN ('Legales', 'Legales_Vencidas')
  AND l.Tomadas > 0;

CREATE TABLE #Assign (
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL,
    Fecha DATE NOT NULL,
    PRIMARY KEY (VacationID, Bolsa, Periodo)
);

CREATE TABLE #Requests (
    VacationID INT NOT NULL PRIMARY KEY,
    StartDate DATE NOT NULL,
    Days DECIMAL(10,2) NOT NULL,
    Remaining DECIMAL(10,2) NOT NULL
);

INSERT INTO #Requests (VacationID, StartDate, Days, Remaining)
SELECT VacationID, StartDate, CalendarDays, CalendarDays
FROM Solicitudes_Vacaciones
WHERE EmployeeID = @EmployeeID AND Status = 'approved';

DECLARE @GroupOrder INT, @GBolsa VARCHAR(30), @GPeriodo NVARCHAR(20), @GRemaining DECIMAL(10,2);
DECLARE @GVacationID INT, @GStart DATE, @GDays DECIMAL(10,2), @GRemainingReq DECIMAL(10,2);
DECLARE @Take DECIMAL(10,2);

DECLARE group_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT GroupOrder, Bolsa, Periodo, Remaining FROM #Groups ORDER BY GroupOrder;
DECLARE req_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT VacationID, StartDate, Days, Remaining FROM #Requests ORDER BY StartDate, VacationID;

OPEN group_cur;
FETCH NEXT FROM group_cur INTO @GroupOrder, @GBolsa, @GPeriodo, @GRemaining;
OPEN req_cur;
FETCH NEXT FROM req_cur INTO @GVacationID, @GStart, @GDays, @GRemainingReq;

WHILE @@FETCH_STATUS = 0
BEGIN
    WHILE @GRemainingReq > 0
    BEGIN
        WHILE @GRemaining IS NULL OR @GRemaining <= 0
        BEGIN
            FETCH NEXT FROM group_cur INTO @GroupOrder, @GBolsa, @GPeriodo, @GRemaining;
            IF @@FETCH_STATUS <> 0
                THROW 51001, 'No alcanzan las capacidades del Ledger para 6935.', 1;
        END

        SET @Take = CASE WHEN @GRemainingReq < @GRemaining THEN @GRemainingReq ELSE @GRemaining END;

        INSERT INTO #Assign (VacationID, Bolsa, Periodo, Dias, Fecha)
        SELECT @GVacationID, @GBolsa, @GPeriodo, @Take, @GStart;

        SET @GRemainingReq = @GRemainingReq - @Take;
        SET @GRemaining = @GRemaining - @Take;
    END

    FETCH NEXT FROM req_cur INTO @GVacationID, @GStart, @GDays, @GRemainingReq;
END

CLOSE req_cur;
DEALLOCATE req_cur;
CLOSE group_cur;
DEALLOCATE group_cur;

SELECT g.GroupOrder, g.Bolsa, g.Periodo, g.Capacity, ISNULL(SUM(a.Dias), 0) AS Asignado
FROM #Groups g
LEFT JOIN #Assign a ON a.Bolsa = g.Bolsa AND a.Periodo = g.Periodo
GROUP BY g.GroupOrder, g.Bolsa, g.Periodo, g.Capacity
ORDER BY g.GroupOrder;

SELECT a.VacationID, s.CalendarDays, SUM(a.Dias) AS Asignado,
       CASE WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'DESCUADRE' ELSE 'OK' END AS Estado
FROM #Assign a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
GROUP BY a.VacationID, s.CalendarDays
HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01;

BEGIN TRANSACTION;

DELETE c FROM Convenios_Acumulacion c WHERE c.EmployeeID = @EmployeeID;
DELETE c FROM Acuerdos_Compra c WHERE c.EmployeeID = @EmployeeID;

UPDATE m SET MovimientoAnteriorID = NULL
FROM Vacaciones_Movimientos m WHERE m.EmployeeID = @EmployeeID;

DELETE a
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
WHERE m.EmployeeID = @EmployeeID
  AND m.TipoMovimiento IN ('Goce', 'Tomadas', 'Devengo', 'Ganadas',
                           'Compensacion', 'Compensadas', 'Vencimiento', 'Vencidas',
                           'Truncas');

DELETE m
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID = @EmployeeID
  AND m.TipoMovimiento IN ('Goce', 'Tomadas', 'Devengo', 'Ganadas',
                           'Compensacion', 'Compensadas', 'Vencimiento', 'Vencidas',
                           'Truncas');

CREATE TABLE #Ganadas (
    Periodo NVARCHAR(20) NOT NULL PRIMARY KEY,
    MovimientoID INT NOT NULL
);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.Periodo, INSERTED.MovimientoID
       INTO #Ganadas (Periodo, MovimientoID)
SELECT @EmployeeID, 'Ganadas', 'Legales', l.Periodo, l.FinPeriodo, l.Ganadas,
       'Cierre', NULL, N'Ganadas del periodo', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
WHERE l.EmployeeID = @EmployeeID
  AND l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Ganadas > 0
  AND l.FinPeriodo IS NOT NULL;

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
SELECT @EmployeeID, 'Vencidas', 'Legales', l.Periodo, DATEADD(day, 1, l.MaximoGoce), l.Vencidas,
       'Vencimiento', g.MovimientoID, N'Vencimiento de Legales', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #Ganadas g ON g.Periodo = l.Periodo
WHERE l.EmployeeID = @EmployeeID
  AND l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Vencidas > 0
  AND l.MaximoGoce IS NOT NULL
  AND DATEADD(day, 1, l.MaximoGoce) <= @Hoy;

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
SELECT @EmployeeID, 'Ganadas', 'Legales_Vencidas', l.Periodo, DATEADD(day, 1, l.MaximoGoce), l.Vencidas,
       'Vencimiento', g.MovimientoID, N'Ganadas de dias vencidos', 'Vigente', @Actor, @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #Ganadas g ON g.Periodo = l.Periodo
WHERE l.EmployeeID = @EmployeeID
  AND l.EsVigente = 1
  AND l.Tipo = 'Legales'
  AND l.Vencidas > 0
  AND l.MaximoGoce IS NOT NULL
  AND DATEADD(day, 1, l.MaximoGoce) <= @Hoy;

CREATE TABLE #Tomadas (
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    MovimientoID INT NOT NULL,
    PRIMARY KEY (VacationID, Bolsa, Periodo)
);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.ReferenciaID, INSERTED.Bolsa, INSERTED.Periodo, INSERTED.MovimientoID
       INTO #Tomadas (VacationID, Bolsa, Periodo, MovimientoID)
SELECT @EmployeeID, 'Tomadas', a.Bolsa, a.Periodo, a.Fecha, a.Dias,
       'Solicitud', a.VacationID, N'Tomadas por solicitud', 'Vigente', @Actor, @Ahora
FROM #Assign a;

INSERT INTO Solicitud_Asignaciones
    (VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl)
SELECT a.VacationID, t.MovimientoID, a.Bolsa, a.Periodo, a.Dias,
       CAST(COALESCE(s.ApprovedAt, CAST(a.Fecha AS datetime2)) AS datetime2)
FROM #Assign a
JOIN #Tomadas t ON t.VacationID = a.VacationID AND t.Bolsa = a.Bolsa AND t.Periodo = a.Periodo
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID;

UPDATE s
SET EstadoMapeo = 'Mapeada',
    RequiereAuditoria = 0
FROM Solicitudes_Vacaciones s
WHERE s.EmployeeID = @EmployeeID
  AND s.Status = 'approved';

CREATE TABLE #Comp (
    Periodo NVARCHAR(20) NOT NULL PRIMARY KEY,
    Dias DECIMAL(10,2) NOT NULL,
    Fecha DATE NOT NULL
);

INSERT INTO #Comp (Periodo, Dias, Fecha) VALUES
    ('2023-2024', 15.00, '2024-02-01'),
    ('2024-2025', 15.00, '2025-02-01');

DECLARE @CompMov TABLE (Periodo NVARCHAR(20), Dias DECIMAL(10,2), MovimientoID INT);

INSERT INTO Vacaciones_Movimientos
    (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
     ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
OUTPUT INSERTED.Periodo, INSERTED.Dias, INSERTED.MovimientoID
       INTO @CompMov (Periodo, Dias, MovimientoID)
SELECT @EmployeeID, 'Compensadas', 'Legales', c.Periodo, c.Fecha, c.Dias,
       'Compra', NULL, N'Compra de vacaciones', 'Vigente', @Actor, @Ahora
FROM #Comp c;

INSERT INTO Acuerdos_Compra
    (EmployeeID, PeriodoComprado, DiasComprados, MontoPagado, FechaDocumento,
     NumeroDocumentoLegal, Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
SELECT @EmployeeID, cm.Periodo, cm.Dias, NULL, c.Fecha,
       NULL, 'Aprobado', @Ahora, 0, 0, cm.MovimientoID
FROM @CompMov cm
JOIN #Comp c ON c.Periodo = cm.Periodo AND c.Dias = cm.Dias;

-- Rechazadas/eliminadas: marcar y limpiar derivados.
UPDATE s
SET RequiereAuditoria = 1
FROM Solicitudes_Vacaciones s
WHERE s.EmployeeID = @EmployeeID
  AND s.Status <> 'approved';

DELETE a
FROM Solicitud_Asignaciones a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
WHERE s.EmployeeID = @EmployeeID
  AND s.Status <> 'approved';

DELETE m
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID = @EmployeeID
  AND m.ReferenciaTipo = 'Solicitud'
  AND NOT EXISTS (SELECT 1 FROM Solicitud_Asignaciones a WHERE a.MovimientoID = m.MovimientoID);

SELECT m.TipoMovimiento, m.Bolsa, COUNT(*) AS Movimientos, SUM(m.Dias) AS Dias
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID = @EmployeeID AND m.Estado = 'Vigente'
GROUP BY m.TipoMovimiento, m.Bolsa
ORDER BY m.TipoMovimiento, m.Bolsa;

SELECT a.VacationID, s.CalendarDays, SUM(a.Dias) AS Asignado,
       CASE WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'DESCUADRE' ELSE 'OK' END AS Estado
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
WHERE m.EmployeeID = @EmployeeID
GROUP BY a.VacationID, s.CalendarDays
HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01;

IF @Aplicar = 1
    COMMIT TRANSACTION;
ELSE
    ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;



