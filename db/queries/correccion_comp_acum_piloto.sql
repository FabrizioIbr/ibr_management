-- Corrige primero las compensaciones que estaban en Legales_Vencidas y luego
-- reubica las acumuladas del piloto en Legales_Vencidas_Acumuladas.
-- 6965 2022-2023 (1 dia) queda pendiente: no hay Vencidas en ese periodo.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();

IF OBJECT_ID('tempdb..#CompFix') IS NOT NULL DROP TABLE #CompFix;
IF OBJECT_ID('tempdb..#AccFix') IS NOT NULL DROP TABLE #AccFix;

CREATE TABLE #CompFix (EmployeeID INT, Periodo NVARCHAR(20), Dias DECIMAL(10,2), PRIMARY KEY (EmployeeID, Periodo));
INSERT INTO #CompFix VALUES
    (6755,'2020-2021',15), (6755,'2023-2024',15),
    (6812,'2019-2020',14), (6812,'2020-2021',15),
    (6891,'2020-2021',15),
    (6907,'2021-2022',15), (6907,'2023-2024',15),
    (6910,'2022-2023',4),
    (6944,'2020-2021',14), (6944,'2021-2022',15);

CREATE TABLE #AccFix (EmployeeID INT, Periodo NVARCHAR(20), Dias DECIMAL(10,2), Modo VARCHAR(10), PRIMARY KEY (EmployeeID, Periodo));
INSERT INTO #AccFix VALUES
    (6780,'2021-2022',14,'ALL'), (6780,'2022-2023',22,'ALL'), (6780,'2023-2024',30,'ALL'),
    (6907,'2020-2021',8,'ALL'), (6907,'2021-2022',15,'ALL'),
    (12351,'2021-2022',11,'ALL'), (12351,'2022-2023',13,'ALL'), (12351,'2023-2024',7,'ALL'),
    (11761,'2021-2022',7,'PARTIAL'),
    (6755,'2020-2021',1,'ALL'), (6755,'2021-2022',30,'ALL'), (6755,'2023-2024',15,'ALL'),
    (6965,'2020-2021',30,'ALL'), (6965,'2023-2024',10,'ALL'),
    (14829,'2024-2025',9,'ALL');

BEGIN TRANSACTION;

-- 1. Compensaciones: de Legales_Vencidas a Legales.
UPDATE m
SET Bolsa = 'Legales'
FROM Vacaciones_Movimientos m
JOIN #CompFix c ON c.EmployeeID = m.EmployeeID AND c.Periodo = m.Periodo
WHERE m.TipoMovimiento = 'Compensadas'
  AND m.Bolsa = 'Legales_Vencidas'
  AND m.Estado = 'Vigente';

UPDATE l
SET Compensadas = l.Compensadas + c.Dias,
    Vencidas = l.Vencidas - c.Dias,
    SaldoPendiente = l.Ganadas - l.Tomadas - (l.Compensadas + c.Dias) - (l.Vencidas - c.Dias) + l.Truncas,
    CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #CompFix c ON c.EmployeeID = l.EmployeeID AND c.Periodo = l.Periodo
WHERE l.EsVigente = 1 AND l.Tipo = 'Legales';

UPDATE l
SET Ganadas = l.Ganadas - c.Dias,
    Compensadas = l.Compensadas - c.Dias,
    SaldoPendiente = (l.Ganadas - c.Dias) - l.Tomadas - (l.Compensadas - c.Dias) + l.Acumuladas,
    CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
JOIN #CompFix c ON c.EmployeeID = l.EmployeeID AND c.Periodo = l.Periodo
WHERE l.EsVigente = 1 AND l.Tipo = 'Legales_Vencidas';

-- Ajustar los traslados a Vencidas: la compensacion ya no sale de Vencidas.
DELETE m
FROM Vacaciones_Movimientos m
JOIN #CompFix c ON c.EmployeeID = m.EmployeeID AND c.Periodo = m.Periodo
WHERE m.TipoMovimiento = 'Vencidas'
  AND m.Bolsa = 'Legales'
  AND m.Estado = 'Vigente'
  AND m.Dias = c.Dias;

UPDATE m
SET Dias = m.Dias - c.Dias
FROM Vacaciones_Movimientos m
JOIN #CompFix c ON c.EmployeeID = m.EmployeeID AND c.Periodo = m.Periodo
WHERE m.TipoMovimiento = 'Vencidas'
  AND m.Bolsa = 'Legales'
  AND m.Estado = 'Vigente'
  AND m.Dias > c.Dias;

DELETE m
FROM Vacaciones_Movimientos m
JOIN #CompFix c ON c.EmployeeID = m.EmployeeID AND c.Periodo = m.Periodo
WHERE m.TipoMovimiento = 'Ganadas'
  AND m.Bolsa = 'Legales_Vencidas'
  AND m.Estado = 'Vigente'
  AND m.Dias = c.Dias;

UPDATE m
SET Dias = m.Dias - c.Dias
FROM Vacaciones_Movimientos m
JOIN #CompFix c ON c.EmployeeID = m.EmployeeID AND c.Periodo = m.Periodo
WHERE m.TipoMovimiento = 'Ganadas'
  AND m.Bolsa = 'Legales_Vencidas'
  AND m.Estado = 'Vigente'
  AND m.Dias > c.Dias;
-- 2. Acumuladas: mover Ganadas/Tomadas a Legales_Vencidas_Acumuladas.
DECLARE @EmployeeID INT, @Periodo NVARCHAR(20), @Dias DECIMAL(10,2), @Modo VARCHAR(10);
DECLARE @GanadaID INT, @GanadaDias DECIMAL(10,2), @GanadaFecha DATE, @GanadaRef INT;
DECLARE @NuevaGanadaID INT, @VacationID INT;

DECLARE acc_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT EmployeeID, Periodo, Dias, Modo FROM #AccFix ORDER BY EmployeeID, Periodo;
OPEN acc_cur;
FETCH NEXT FROM acc_cur INTO @EmployeeID, @Periodo, @Dias, @Modo;

WHILE @@FETCH_STATUS = 0
BEGIN
    SELECT TOP 1 @GanadaID = m.MovimientoID, @GanadaDias = m.Dias, @GanadaFecha = m.Fecha, @GanadaRef = m.ReferenciaID
    FROM Vacaciones_Movimientos m
    WHERE m.EmployeeID = @EmployeeID
      AND m.Periodo = @Periodo
      AND m.TipoMovimiento = 'Ganadas'
      AND m.Bolsa = 'Legales_Vencidas'
      AND m.Estado = 'Vigente'
    ORDER BY m.MovimientoID;

    IF @GanadaID IS NOT NULL
    BEGIN
        IF @Modo = 'ALL'
        BEGIN
            UPDATE Vacaciones_Movimientos
            SET Bolsa = 'Legales_Vencidas_Acumuladas'
            WHERE EmployeeID = @EmployeeID AND Periodo = @Periodo
              AND TipoMovimiento = 'Ganadas' AND Bolsa = 'Legales_Vencidas' AND Estado = 'Vigente';

            UPDATE Vacaciones_Movimientos
            SET Bolsa = 'Legales_Vencidas_Acumuladas'
            WHERE EmployeeID = @EmployeeID AND Periodo = @Periodo
              AND TipoMovimiento = 'Tomadas' AND Bolsa = 'Legales_Vencidas' AND Estado = 'Vigente';

            UPDATE a
            SET Bolsa = 'Legales_Vencidas_Acumuladas'
            FROM Solicitud_Asignaciones a
            JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
            WHERE m.EmployeeID = @EmployeeID AND m.Periodo = @Periodo
              AND m.TipoMovimiento = 'Tomadas' AND m.Bolsa = 'Legales_Vencidas_Acumuladas';

            IF NOT EXISTS (SELECT 1 FROM Convenios_Acumulacion c WHERE c.EmployeeID = @EmployeeID AND c.PeriodoAcumulado = @Periodo)
                INSERT INTO Convenios_Acumulacion
                    (EmployeeID, PeriodoAcumulado, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal, Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
                VALUES (@EmployeeID, @Periodo, @Dias, @GanadaFecha, NULL, 'Activo', @Ahora, 0, 0, @GanadaID);
        END
        ELSE
        BEGIN
            -- PARTIAL: solo 11761 2021-2022, 7 de 14 dias.
            UPDATE Vacaciones_Movimientos SET Dias = @GanadaDias - @Dias
            WHERE MovimientoID = @GanadaID;

            INSERT INTO Vacaciones_Movimientos
                (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias, ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
            VALUES
                (@EmployeeID, 'Ganadas', 'Legales_Vencidas_Acumuladas', @Periodo, @GanadaFecha, @Dias,
                 'Vencimiento', @GanadaRef, N'Ganadas acumuladas', 'Vigente', N'correccion-piloto', @Ahora);
            SET @NuevaGanadaID = SCOPE_IDENTITY();

            SELECT TOP 1 @VacationID = m.ReferenciaID
            FROM Vacaciones_Movimientos m
            WHERE m.EmployeeID = @EmployeeID AND m.Periodo = @Periodo
              AND m.TipoMovimiento = 'Tomadas' AND m.Bolsa = 'Legales_Vencidas' AND m.Estado = 'Vigente'
            ORDER BY m.MovimientoID;

            UPDATE Vacaciones_Movimientos
            SET Bolsa = 'Legales_Vencidas_Acumuladas'
            WHERE EmployeeID = @EmployeeID AND Periodo = @Periodo
              AND TipoMovimiento = 'Tomadas' AND Bolsa = 'Legales_Vencidas' AND ReferenciaID = @VacationID;

            UPDATE a
            SET Bolsa = 'Legales_Vencidas_Acumuladas'
            FROM Solicitud_Asignaciones a
            JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
            WHERE m.EmployeeID = @EmployeeID AND m.Periodo = @Periodo
              AND m.TipoMovimiento = 'Tomadas' AND m.Bolsa = 'Legales_Vencidas_Acumuladas';

            IF NOT EXISTS (SELECT 1 FROM Convenios_Acumulacion c WHERE c.EmployeeID = @EmployeeID AND c.PeriodoAcumulado = @Periodo)
                INSERT INTO Convenios_Acumulacion
                    (EmployeeID, PeriodoAcumulado, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal, Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
                VALUES (@EmployeeID, @Periodo, @Dias, @GanadaFecha, NULL, 'Activo', @Ahora, 0, 0, @NuevaGanadaID);
        END
    END

    FETCH NEXT FROM acc_cur INTO @EmployeeID, @Periodo, @Dias, @Modo;
END
CLOSE acc_cur;
DEALLOCATE acc_cur;

-- 3. MaximoGoce de Vencidas para los periodos con convenio.
UPDATE l
SET MaximoGoce = DATEADD(year, 1, leg.MaximoGoce),
    CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
JOIN Vacaciones_LedgerFinal leg
  ON leg.EmployeeID = l.EmployeeID
 AND leg.Periodo = l.Periodo
 AND leg.Tipo = 'Legales'
 AND leg.EsVigente = 1
WHERE l.EsVigente = 1
  AND l.Tipo = 'Legales_Vencidas'
  AND EXISTS (SELECT 1 FROM #AccFix a WHERE a.EmployeeID = l.EmployeeID AND a.Periodo = l.Periodo)
  AND leg.MaximoGoce IS NOT NULL;

SELECT m.EmployeeID, m.Periodo, m.TipoMovimiento, m.Bolsa, SUM(m.Dias) AS Dias, COUNT(*) AS N
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID IN (SELECT EmployeeID FROM #AccFix UNION SELECT EmployeeID FROM #CompFix)
  AND m.Estado = 'Vigente'
GROUP BY m.EmployeeID, m.Periodo, m.TipoMovimiento, m.Bolsa
ORDER BY m.EmployeeID, m.Periodo, m.TipoMovimiento, m.Bolsa;

SELECT c.EmployeeID, c.PeriodoAcumulado, c.DiasAcumulados, c.MovimientoID
FROM Convenios_Acumulacion c
WHERE c.EmployeeID IN (SELECT EmployeeID FROM #AccFix)
ORDER BY c.EmployeeID, c.PeriodoAcumulado;

IF @Aplicar = 1
    COMMIT TRANSACTION;
ELSE
    ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;

