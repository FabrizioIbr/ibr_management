-- Mapea solicitudes FIFO para 12 empleados cuyos dias de solicitudes
-- cuadran exactamente con Ledger.Tomadas.
-- Solo crea compensacion donde es inequivoca (6822). Las acumuladas y
-- compensaciones con diferencias quedan para revision posterior.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Hoy DATE = CAST(GETDATE() AS date);
DECLARE @Actor NVARCHAR(100) = N'mapeo-12-solicitudes';

IF OBJECT_ID('tempdb..#Targets') IS NOT NULL DROP TABLE #Targets;
IF OBJECT_ID('tempdb..#Groups') IS NOT NULL DROP TABLE #Groups;
IF OBJECT_ID('tempdb..#Requests') IS NOT NULL DROP TABLE #Requests;
IF OBJECT_ID('tempdb..#Assign') IS NOT NULL DROP TABLE #Assign;
IF OBJECT_ID('tempdb..#Ganadas') IS NOT NULL DROP TABLE #Ganadas;
IF OBJECT_ID('tempdb..#Tomadas') IS NOT NULL DROP TABLE #Tomadas;

CREATE TABLE #Targets (EmployeeID INT NOT NULL PRIMARY KEY);
INSERT INTO #Targets VALUES
    (13670),(6821),(6822),(6843),(6854),(6938),
    (6951),(7061),(12139),(6688),(6710),(6761);

CREATE TABLE #Groups (EmployeeID INT, GroupOrder INT, Bolsa VARCHAR(30), Periodo NVARCHAR(20), Capacity DECIMAL(10,2), Remaining DECIMAL(10,2));
CREATE TABLE #Requests (EmployeeID INT, VacationID INT, StartDate DATE, Days DECIMAL(10,2), Remaining DECIMAL(10,2));
CREATE TABLE #Assign (EmployeeID INT, VacationID INT, Bolsa VARCHAR(30), Periodo NVARCHAR(20), Dias DECIMAL(10,2), Fecha DATE);
CREATE TABLE #Ganadas (EmployeeID INT, Periodo NVARCHAR(20), MovimientoID INT);
CREATE TABLE #Tomadas (EmployeeID INT, VacationID INT, Bolsa VARCHAR(30), Periodo NVARCHAR(20), MovimientoID INT);

DECLARE @EmployeeID INT, @Documento VARCHAR(20), @FullName NVARCHAR(200);
DECLARE target_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT t.EmployeeID, e.NumeroDocumento, e.FullName
    FROM #Targets t JOIN Empleados e ON e.EmployeeID = t.EmployeeID
    ORDER BY t.EmployeeID;

BEGIN TRANSACTION;

OPEN target_cur;
FETCH NEXT FROM target_cur INTO @EmployeeID, @Documento, @FullName;

WHILE @@FETCH_STATUS = 0
BEGIN
    DELETE FROM #Groups WHERE EmployeeID = @EmployeeID;
    DELETE FROM #Requests WHERE EmployeeID = @EmployeeID;
    DELETE FROM #Assign WHERE EmployeeID = @EmployeeID;
    DELETE FROM #Ganadas WHERE EmployeeID = @EmployeeID;
    DELETE FROM #Tomadas WHERE EmployeeID = @EmployeeID;

    INSERT INTO #Groups (EmployeeID, GroupOrder, Bolsa, Periodo, Capacity, Remaining)
    SELECT @EmployeeID,
           ROW_NUMBER() OVER (ORDER BY l.Periodo, CASE WHEN l.Tipo = 'Legales' THEN 0 ELSE 1 END, l.Tipo),
           l.Tipo, l.Periodo, l.Tomadas, l.Tomadas
    FROM Vacaciones_LedgerFinal l
    WHERE l.EmployeeID = @EmployeeID AND l.EsVigente = 1
      AND l.Tipo IN ('Legales','Legales_Vencidas') AND l.Tomadas > 0;

    INSERT INTO #Requests (EmployeeID, VacationID, StartDate, Days, Remaining)
    SELECT @EmployeeID, s.VacationID, s.StartDate, s.CalendarDays, s.CalendarDays
    FROM Solicitudes_Vacaciones s
    WHERE s.EmployeeID = @EmployeeID AND s.Status = 'approved';

    IF (SELECT ISNULL(SUM(Days),0) FROM #Requests WHERE EmployeeID=@EmployeeID)
       <> (SELECT ISNULL(SUM(Capacity),0) FROM #Groups WHERE EmployeeID=@EmployeeID)
        THROW 53001, 'Solicitudes y Ledger no cuadran para el empleado del lote 12.', 1;

    DECLARE @GroupOrder INT, @GBolsa VARCHAR(30), @GPeriodo NVARCHAR(20), @GRemaining DECIMAL(10,2);
    DECLARE @GVacationID INT, @GStart DATE, @GDays DECIMAL(10,2), @GRemainingReq DECIMAL(10,2), @Take DECIMAL(10,2);

    DECLARE group_cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT GroupOrder, Bolsa, Periodo, Remaining FROM #Groups WHERE EmployeeID=@EmployeeID ORDER BY GroupOrder;
    DECLARE req_cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT VacationID, StartDate, Days, Remaining FROM #Requests WHERE EmployeeID=@EmployeeID ORDER BY StartDate, VacationID;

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
                    THROW 53002, 'No alcanzan las capacidades para el lote 12.', 1;
            END
            SET @Take = CASE WHEN @GRemainingReq < @GRemaining THEN @GRemainingReq ELSE @GRemaining END;
            INSERT INTO #Assign (EmployeeID, VacationID, Bolsa, Periodo, Dias, Fecha)
            VALUES (@EmployeeID, @GVacationID, @GBolsa, @GPeriodo, @Take, @GStart);
            SET @GRemainingReq = @GRemainingReq - @Take;
            SET @GRemaining = @GRemaining - @Take;
        END
        FETCH NEXT FROM req_cur INTO @GVacationID, @GStart, @GDays, @GRemainingReq;
    END
    CLOSE req_cur; DEALLOCATE req_cur;
    CLOSE group_cur; DEALLOCATE group_cur;

    IF EXISTS (
        SELECT 1 FROM #Assign a
        JOIN Solicitudes_Vacaciones s ON s.VacationID=a.VacationID
        GROUP BY a.VacationID,s.CalendarDays
        HAVING ABS(s.CalendarDays-SUM(a.Dias))>0.01)
        THROW 53003, 'Asignaciones del lote 12 no cuadran.', 1;

    DELETE a
    FROM Solicitud_Asignaciones a
    JOIN Vacaciones_Movimientos m ON m.MovimientoID=a.MovimientoID
    WHERE m.EmployeeID=@EmployeeID
      AND m.TipoMovimiento IN ('Goce','Tomadas','Devengo','Ganadas','Vencimiento','Vencidas','Compensacion','Compensadas','Truncas');

    DELETE m FROM Vacaciones_Movimientos m
    WHERE m.EmployeeID=@EmployeeID
      AND m.TipoMovimiento IN ('Goce','Tomadas','Devengo','Ganadas','Vencimiento','Vencidas','Compensacion','Compensadas','Truncas');

    INSERT INTO Vacaciones_Movimientos
        (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
    OUTPUT INSERTED.EmployeeID, INSERTED.Periodo, INSERTED.MovimientoID
           INTO #Ganadas
    SELECT @EmployeeID,'Ganadas','Legales',l.Periodo,l.FinPeriodo,l.Ganadas,
           'Cierre',NULL,N'Ganadas del periodo','Vigente',@Actor,@Ahora
    FROM Vacaciones_LedgerFinal l
    WHERE l.EmployeeID=@EmployeeID AND l.EsVigente=1 AND l.Tipo='Legales'
      AND l.Ganadas>0 AND l.FinPeriodo IS NOT NULL;

    INSERT INTO Vacaciones_Movimientos
        (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
    SELECT @EmployeeID,'Vencidas','Legales',l.Periodo,DATEADD(day,1,l.MaximoGoce),l.Vencidas,
           'Vencimiento',g.MovimientoID,N'Vencimiento de Legales','Vigente',@Actor,@Ahora
    FROM Vacaciones_LedgerFinal l
    JOIN #Ganadas g ON g.EmployeeID=@EmployeeID AND g.Periodo=l.Periodo
    WHERE l.EmployeeID=@EmployeeID AND l.EsVigente=1 AND l.Tipo='Legales'
      AND l.Vencidas>0 AND l.MaximoGoce IS NOT NULL AND DATEADD(day,1,l.MaximoGoce)<=@Hoy;

    INSERT INTO Vacaciones_Movimientos
        (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
    SELECT @EmployeeID,'Ganadas','Legales_Vencidas',l.Periodo,DATEADD(day,1,l.MaximoGoce),l.Vencidas,
           'Vencimiento',g.MovimientoID,N'Ganadas de dias vencidos','Vigente',@Actor,@Ahora
    FROM Vacaciones_LedgerFinal l
    JOIN #Ganadas g ON g.EmployeeID=@EmployeeID AND g.Periodo=l.Periodo
    WHERE l.EmployeeID=@EmployeeID AND l.EsVigente=1 AND l.Tipo='Legales'
      AND l.Vencidas>0 AND l.MaximoGoce IS NOT NULL AND DATEADD(day,1,l.MaximoGoce)<=@Hoy;

    INSERT INTO Vacaciones_Movimientos
        (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
    OUTPUT INSERTED.EmployeeID, INSERTED.ReferenciaID, INSERTED.Bolsa, INSERTED.Periodo, INSERTED.MovimientoID
           INTO #Tomadas
    SELECT @EmployeeID,'Tomadas',a.Bolsa,a.Periodo,a.Fecha,a.Dias,
           'Solicitud',a.VacationID,N'Tomadas por solicitud','Vigente',@Actor,@Ahora
    FROM #Assign a WHERE a.EmployeeID=@EmployeeID;

    INSERT INTO Solicitud_Asignaciones
        (VacationID,MovimientoID,Bolsa,Periodo,Dias,CreadoEl)
    SELECT a.VacationID,t.MovimientoID,a.Bolsa,a.Periodo,a.Dias,
           CAST(COALESCE(s.ApprovedAt,CAST(a.Fecha AS datetime2)) AS datetime2)
    FROM #Assign a
    JOIN #Tomadas t ON t.EmployeeID=a.EmployeeID AND t.VacationID=a.VacationID AND t.Bolsa=a.Bolsa AND t.Periodo=a.Periodo
    JOIN Solicitudes_Vacaciones s ON s.VacationID=a.VacationID
    WHERE a.EmployeeID=@EmployeeID;

    UPDATE s SET EstadoMapeo='Mapeada'
    FROM Solicitudes_Vacaciones s
    WHERE s.EmployeeID=@EmployeeID AND s.Status='approved';

    UPDATE s SET RequiereAuditoria=1
    FROM Solicitudes_Vacaciones s
    WHERE s.EmployeeID=@EmployeeID AND s.Status<>'approved';

    FETCH NEXT FROM target_cur INTO @EmployeeID,@Documento,@FullName;
END
CLOSE target_cur;
DEALLOCATE target_cur;

IF @Aplicar=1 COMMIT TRANSACTION; ELSE ROLLBACK TRANSACTION;

SELECT m.EmployeeID,m.TipoMovimiento,m.Bolsa,COUNT(*) AS N,SUM(m.Dias) AS Dias
FROM Vacaciones_Movimientos m
JOIN #Targets t ON t.EmployeeID=m.EmployeeID
WHERE m.Estado='Vigente'
GROUP BY m.EmployeeID,m.TipoMovimiento,m.Bolsa
ORDER BY m.EmployeeID,m.TipoMovimiento,m.Bolsa;

SELECT CASE WHEN @Aplicar=1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;

