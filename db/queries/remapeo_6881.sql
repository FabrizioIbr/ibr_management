-- OBSOLETO: usar rebuild_movimientos_6903_6881.sql (modelo Ganadas/Tomadas/Vencidas/Compensadas).
-- Remapeo completo de 6881 (DNI 60944408) por FIFO de solicitudes.
-- Objetivo: usar las 205 solicitudes aprobadas y dejar el Ledger en 13.00
-- (Buk 13.50 por ajuste de fin de mes).
--
-- @Aplicar = 0 -> simulación
-- @Aplicar = 1 -> borra Goces previos del empleado, crea el mapa completo y corrige Ledger
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @EmployeeID INT = 6881;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Actor NVARCHAR(100) = N'mapeo-6881-fifo';

IF OBJECT_ID('tempdb..#Groups') IS NOT NULL DROP TABLE #Groups;
IF OBJECT_ID('tempdb..#Assignments') IS NOT NULL DROP TABLE #Assignments;
IF OBJECT_ID('tempdb..#Requests') IS NOT NULL DROP TABLE #Requests;

CREATE TABLE #Groups (
    GroupOrder INT NOT NULL PRIMARY KEY,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Capacity DECIMAL(10,2) NOT NULL,
    Remaining DECIMAL(10,2) NOT NULL
);

INSERT INTO #Groups (GroupOrder, Bolsa, Periodo, Capacity, Remaining) VALUES
    (1,  'Legales',          '2019-2020', 25, 25),
    (2,  'Legales_Vencidas', '2019-2020',  5,  5),
    (3,  'Legales',          '2020-2021', 22, 22),
    (4,  'Legales_Vencidas', '2020-2021',  8,  8),
    (5,  'Legales',          '2021-2022', 17, 17),
    (6,  'Legales_Vencidas', '2021-2022', 13, 13),
    (7,  'Legales',          '2022-2023', 16, 16),
    (8,  'Legales_Vencidas', '2022-2023', 14, 14),
    (9,  'Legales',          '2023-2024', 13, 13),
    (10, 'Legales_Vencidas', '2023-2024', 17, 17),
    (11, 'Legales',          '2024-2025', 30, 30),
    (12, 'Legales',          '2025-2026', 25, 25);

CREATE TABLE #Assignments (
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL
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

-- Reparto FIFO: solicitudes por fecha contra grupos en orden.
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
                THROW 50003, 'No alcanzan los grupos para repartir todas las solicitudes.', 1;
        END

        SET @Take = CASE WHEN @GRemainingReq < @GRemaining THEN @GRemainingReq ELSE @GRemaining END;

        INSERT INTO #Assignments (VacationID, Bolsa, Periodo, Dias)
        VALUES (@GVacationID, @GBolsa, @GPeriodo, @Take);

        SET @GRemainingReq = @GRemainingReq - @Take;
        SET @GRemaining = @GRemaining - @Take;
    END

    FETCH NEXT FROM req_cur INTO @GVacationID, @GStart, @GDays, @GRemainingReq;
END

CLOSE req_cur;
DEALLOCATE req_cur;
CLOSE group_cur;
DEALLOCATE group_cur;

-- Validaciones de solo lectura
SELECT g.GroupOrder, g.Bolsa, g.Periodo, g.Capacity, ISNULL(SUM(a.Dias), 0) AS Asignado
FROM #Groups g
LEFT JOIN #Assignments a ON a.Bolsa = g.Bolsa AND a.Periodo = g.Periodo
GROUP BY g.GroupOrder, g.Bolsa, g.Periodo, g.Capacity
ORDER BY g.GroupOrder;

SELECT a.VacationID, s.CalendarDays, SUM(a.Dias) AS Asignado,
       CASE WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'DESCUADRE' ELSE 'OK' END AS Estado
FROM #Assignments a
JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
GROUP BY a.VacationID, s.CalendarDays
HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01;

SELECT s.VacationID
FROM Solicitudes_Vacaciones s
WHERE s.EmployeeID = @EmployeeID AND s.Status = 'approved'
  AND NOT EXISTS (SELECT 1 FROM #Assignments a WHERE a.VacationID = s.VacationID);

IF @Aplicar = 1
BEGIN
    IF EXISTS (
        SELECT 1 FROM Solicitudes_Vacaciones s
        WHERE s.EmployeeID = @EmployeeID AND s.Status = 'approved'
          AND NOT EXISTS (SELECT 1 FROM #Assignments a WHERE a.VacationID = s.VacationID))
        THROW 50004, 'Hay solicitudes sin asignación; no se aplica.', 1;

    IF EXISTS (
        SELECT 1 FROM #Assignments a
        JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
        GROUP BY a.VacationID, s.CalendarDays
        HAVING ABS(s.CalendarDays - SUM(a.Dias)) > 0.01)
        THROW 50005, 'La matriz no cuadra; no se aplica.', 1;

    BEGIN TRAN;

    DELETE a
    FROM Solicitud_Asignaciones a
    JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
    WHERE m.EmployeeID = @EmployeeID AND m.TipoMovimiento = 'Goce';

    DELETE FROM Vacaciones_Movimientos
    WHERE EmployeeID = @EmployeeID AND TipoMovimiento = 'Goce';

    DECLARE @VacationID INT, @Total DECIMAL(10,2), @Bolsa VARCHAR(30), @Periodo NVARCHAR(20), @MovID INT;

    DECLARE ins_cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT a.VacationID, SUM(a.Dias),
               CASE WHEN COUNT(*) = 1 THEN MAX(a.Bolsa) END,
               CASE WHEN COUNT(*) = 1 THEN MAX(a.Periodo) END
        FROM #Assignments a
        GROUP BY a.VacationID
        ORDER BY a.VacationID;

    OPEN ins_cur;
    FETCH NEXT FROM ins_cur INTO @VacationID, @Total, @Bolsa, @Periodo;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        INSERT INTO Vacaciones_Movimientos
            (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
             ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
        SELECT @EmployeeID, 'Goce', @Bolsa, @Periodo, s.StartDate, -s.CalendarDays,
               'Solicitud', s.VacationID, N'Remapeo 6881 FIFO', 'Vigente', @Actor, @Ahora
        FROM Solicitudes_Vacaciones s
        WHERE s.VacationID = @VacationID;

        SET @MovID = SCOPE_IDENTITY();

        INSERT INTO Solicitud_Asignaciones
            (VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl)
        SELECT a.VacationID, @MovID, a.Bolsa, a.Periodo, a.Dias, @Ahora
        FROM #Assignments a
        WHERE a.VacationID = @VacationID;

        UPDATE Solicitudes_Vacaciones
        SET EstadoMapeo = 'Mapeada'
        WHERE VacationID = @VacationID;

        FETCH NEXT FROM ins_cur INTO @VacationID, @Total, @Bolsa, @Periodo;
    END
    CLOSE ins_cur;
    DEALLOCATE ins_cur;

    -- Ledger objetivo: capacidades consumidas y saldo final 5 + truncas 8 = 13.
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=25, Compensadas=0, Adelantadas=0, Vencidas=5,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2019-2020' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=5,  Tomadas=5,  Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2019-2020' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=22, Compensadas=0, Adelantadas=0, Vencidas=8,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2020-2021' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=8,  Tomadas=8,  Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2020-2021' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=17, Compensadas=0, Adelantadas=0, Vencidas=13, Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2021-2022' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=13, Tomadas=13, Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2021-2022' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=16, Compensadas=0, Adelantadas=0, Vencidas=14, Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2022-2023' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=14, Tomadas=14, Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2022-2023' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=13, Compensadas=0, Adelantadas=0, Vencidas=17, Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2023-2024' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=17, Tomadas=17, Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2023-2024' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=30, Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2024-2025' AND Tipo='Legales';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=0,  Tomadas=0,  Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=0, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2024-2025' AND Tipo='Legales_Vencidas';
    UPDATE Vacaciones_LedgerFinal SET Ganadas=30, Tomadas=25, Compensadas=0, Adelantadas=0, Vencidas=0,  Truncas=0, Acumuladas=0, SaldoPendiente=5, CalculadoEl=@Ahora WHERE EmployeeID=@EmployeeID AND Periodo='2025-2026' AND Tipo='Legales';

    COMMIT;
END




