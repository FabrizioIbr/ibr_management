-- OBSOLETO: usar rebuild_movimientos_6903_6881.sql (modelo Ganadas/Tomadas/Vencidas/Compensadas).
-- Mapeo completo del empleado 6903 (DNI 70908821) usando la matriz manual.
-- Regla: un Goce por solicitud; una o más asignaciones por solicitud.
-- Las compensaciones ya existen: 15 en 2023-2024 y 15 en 2024-2025.
--
-- @Aplicar = 0 -> simulación
-- @Aplicar = 1 -> crea Goces/asignaciones y corrige LedgerFinal
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @EmployeeID INT = 6903;
DECLARE @Codigo VARCHAR(20) = '70908821';
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Actor NVARCHAR(100) = N'mapeo-6903-matriz';

IF OBJECT_ID('tempdb..#Asignaciones') IS NOT NULL DROP TABLE #Asignaciones;

CREATE TABLE #Asignaciones (
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL
);

INSERT INTO #Asignaciones (VacationID, Bolsa, Periodo, Dias) VALUES
    -- 2019-2020 Legales
    (5800, 'Legales', '2019-2020', 7),
    (5801, 'Legales', '2019-2020', 8),
    (5802, 'Legales', '2019-2020', 11),
    (5803, 'Legales', '2019-2020', 4),
    -- 2020-2021 Legales
    (5804, 'Legales', '2020-2021', 2),
    (5805, 'Legales', '2020-2021', 7),
    (5806, 'Legales', '2020-2021', 3),
    (5807, 'Legales', '2020-2021', 2),
    (61,   'Legales', '2020-2021', 7),
    -- 2020-2021 Legales Vencidas
    (1381, 'Legales_Vencidas', '2020-2021', 9),
    -- 2021-2022 Legales
    (1381, 'Legales', '2021-2022', 1),
    (2266, 'Legales', '2021-2022', 15),
    (2565, 'Legales', '2021-2022', 12),
    (2598, 'Legales', '2021-2022', 2),
    -- 2022-2023 Legales Vencidas
    (6733, 'Legales_Vencidas', '2022-2023', 1),
    (7158, 'Legales_Vencidas', '2022-2023', 1),
    (7341, 'Legales_Vencidas', '2022-2023', 1),
    (7466, 'Legales_Vencidas', '2022-2023', 1),
    (7628, 'Legales_Vencidas', '2022-2023', 1),
    (7644, 'Legales_Vencidas', '2022-2023', 3),
    (7904, 'Legales_Vencidas', '2022-2023', 1),
    (7952, 'Legales_Vencidas', '2022-2023', 1),
    (8148, 'Legales_Vencidas', '2022-2023', 1),
    (8478, 'Legales_Vencidas', '2022-2023', 1),
    (8574, 'Legales_Vencidas', '2022-2023', 1),
    (8765, 'Legales_Vencidas', '2022-2023', 2),
    (8883, 'Legales_Vencidas', '2022-2023', 1),
    (9160, 'Legales_Vencidas', '2022-2023', 1),
    (9365, 'Legales_Vencidas', '2022-2023', 1),
    (9895, 'Legales_Vencidas', '2022-2023', 1),
    (9938, 'Legales_Vencidas', '2022-2023', 1),
    (9939, 'Legales_Vencidas', '2022-2023', 7),
    -- 2023-2024 Legales
    (9942, 'Legales', '2023-2024', 4),
    (9945, 'Legales', '2023-2024', 7),
    (9952, 'Legales', '2023-2024', 1),
    (9953, 'Legales', '2023-2024', 2),
    -- 2023-2024 Legales Vencidas
    (9954, 'Legales_Vencidas', '2023-2024', 1),
    -- 2022-2023 Legales Vencidas (resto de 9942)
    (9942, 'Legales_Vencidas', '2022-2023', 3),
    -- 2024-2025 Legales
    (9954, 'Legales', '2024-2025', 1),
    -- 2024-2025 Legales Vencidas
    (10542, 'Legales_Vencidas', '2024-2025', 7),
    (10543, 'Legales_Vencidas', '2024-2025', 7),
    -- 2025-2026 Legales
    (10543, 'Legales', '2025-2026', 1);

-- Validación: todas las solicitudes deben ser del empleado, aprobadas,
-- y la suma de asignaciones debe ser exactamente CalendarDays.
SELECT
    a.VacationID,
    s.StartDate,
    s.EndDate,
    s.CalendarDays,
    SUM(a.Dias) AS DiasAsignados,
    CASE
        WHEN s.VacationID IS NULL THEN 'SOLICITUD_NO_EXISTE'
        WHEN s.EmployeeID <> @EmployeeID THEN 'OTRO_EMPLEADO'
        WHEN s.Status <> 'approved' THEN 'NO_APROBADA'
        WHEN ABS(s.CalendarDays - SUM(a.Dias)) > 0.01 THEN 'SUMA_NO_CUADRA'
        ELSE 'OK'
    END AS Estado
FROM #Asignaciones a
LEFT JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
GROUP BY a.VacationID, s.StartDate, s.EndDate, s.CalendarDays, s.EmployeeID, s.Status, s.VacationID
ORDER BY a.VacationID;

-- Solicitudes del empleado que no están en la matriz.
SELECT s.VacationID, s.StartDate, s.EndDate, s.CalendarDays
FROM Solicitudes_Vacaciones s
WHERE s.EmployeeID = @EmployeeID
  AND s.Status = 'approved'
  AND NOT EXISTS (SELECT 1 FROM #Asignaciones a WHERE a.VacationID = s.VacationID)
ORDER BY s.StartDate;

IF @Aplicar = 1
BEGIN
    IF EXISTS (
        SELECT 1
        FROM #Asignaciones a
        LEFT JOIN Solicitudes_Vacaciones s ON s.VacationID = a.VacationID
        WHERE s.VacationID IS NULL
           OR s.EmployeeID <> @EmployeeID
           OR s.Status <> 'approved'
        GROUP BY a.VacationID, s.CalendarDays
        HAVING ABS(ISNULL(s.CalendarDays, 0) - SUM(a.Dias)) > 0.01)
        THROW 50001, 'La matriz no cuadra; no se aplica.', 1;

    IF EXISTS (
        SELECT 1 FROM Solicitudes_Vacaciones s
        WHERE s.EmployeeID = @EmployeeID
          AND s.Status = 'approved'
          AND NOT EXISTS (SELECT 1 FROM #Asignaciones a WHERE a.VacationID = s.VacationID))
        THROW 50002, 'Hay solicitudes aprobadas fuera de la matriz; no se aplica.', 1;

    BEGIN TRAN;

    DECLARE @VacationID INT, @Total DECIMAL(10,2), @Bolsa VARCHAR(30), @Periodo NVARCHAR(20), @MovimientoID INT;

    DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT a.VacationID, SUM(a.Dias) AS Total,
               CASE WHEN COUNT(*) = 1 THEN MAX(a.Bolsa) END,
               CASE WHEN COUNT(*) = 1 THEN MAX(a.Periodo) END
        FROM #Asignaciones a
        GROUP BY a.VacationID
        ORDER BY a.VacationID;

    OPEN cur;
    FETCH NEXT FROM cur INTO @VacationID, @Total, @Bolsa, @Periodo;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF NOT EXISTS (
            SELECT 1 FROM Vacaciones_Movimientos m
            WHERE m.EmployeeID = @EmployeeID
              AND m.TipoMovimiento = 'Goce'
              AND m.ReferenciaTipo = 'Solicitud'
              AND m.ReferenciaID = @VacationID
              AND m.Estado = 'Vigente')
        BEGIN
            INSERT INTO Vacaciones_Movimientos
                (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
                 ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
            SELECT @EmployeeID, 'Goce', @Bolsa, @Periodo, s.StartDate, -s.CalendarDays,
                   'Solicitud', s.VacationID, N'Mapeo matriz 6903', 'Vigente', @Actor, @Ahora
            FROM Solicitudes_Vacaciones s
            WHERE s.VacationID = @VacationID;

            SET @MovimientoID = SCOPE_IDENTITY();

            INSERT INTO Solicitud_Asignaciones
                (VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl)
            SELECT a.VacationID, @MovimientoID, a.Bolsa, a.Periodo, a.Dias, @Ahora
            FROM #Asignaciones a
            WHERE a.VacationID = @VacationID;

            UPDATE Solicitudes_Vacaciones
            SET EstadoMapeo = 'Mapeada'
            WHERE VacationID = @VacationID;
        END

        FETCH NEXT FROM cur INTO @VacationID, @Total, @Bolsa, @Periodo;
    END
    CLOSE cur;
    DEALLOCATE cur;

    -- Ledger 2023-2024
    UPDATE Vacaciones_LedgerFinal
    SET Ganadas = 30, Tomadas = 14, Compensadas = 15, Adelantadas = 0, Vencidas = 1,
        Truncas = 0, Acumuladas = 0, SaldoPendiente = 0, CalculadoEl = @Ahora
    WHERE EmployeeID = @EmployeeID AND Periodo = '2023-2024' AND Tipo = 'Legales';

    UPDATE Vacaciones_LedgerFinal
    SET Ganadas = 1, Tomadas = 1, Compensadas = 0, Adelantadas = 0, Vencidas = 0,
        Truncas = 0, Acumuladas = 0, SaldoPendiente = 0, CalculadoEl = @Ahora
    WHERE EmployeeID = @EmployeeID AND Periodo = '2023-2024' AND Tipo = 'Legales_Vencidas';

    -- Ledger 2024-2025
    UPDATE Vacaciones_LedgerFinal
    SET Ganadas = 30, Tomadas = 1, Compensadas = 15, Adelantadas = 0, Vencidas = 14,
        Truncas = 0, Acumuladas = 0, SaldoPendiente = 0, CalculadoEl = @Ahora
    WHERE EmployeeID = @EmployeeID AND Periodo = '2024-2025' AND Tipo = 'Legales';

    UPDATE Vacaciones_LedgerFinal
    SET Ganadas = 14, Tomadas = 14, Compensadas = 0, Adelantadas = 0, Vencidas = 0,
        Truncas = 0, Acumuladas = 0, SaldoPendiente = 0, CalculadoEl = @Ahora
    WHERE EmployeeID = @EmployeeID AND Periodo = '2024-2025' AND Tipo = 'Legales_Vencidas';

    COMMIT;
END




