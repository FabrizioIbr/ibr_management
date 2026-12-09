-- OBSOLETO para 6903/6881: usar rebuild_movimientos_6903_6881.sql.
-- Muestra: 4 empleados de la lista de acumuladas/compensadas.
-- Solo crea:
--   1) Goce + asignación para solicitudes que la lista cubre COMPLETAS.
--   2) Movimiento Compensacion para filas que no son solicitudes.
-- NO toca solicitudes parciales (quedan pendientes).
--
-- @Aplicar = 0 -> simulación
-- @Aplicar = 1 -> aplica y COMMIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Actor NVARCHAR(100) = N'mapeo-historico';

IF OBJECT_ID('tempdb..#Goces') IS NOT NULL DROP TABLE #Goces;
IF OBJECT_ID('tempdb..#Compensaciones') IS NOT NULL DROP TABLE #Compensaciones;

CREATE TABLE #Goces (
    Codigo VARCHAR(20) NOT NULL,
    VacationID INT NOT NULL,
    Bolsa VARCHAR(30) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    PRIMARY KEY (VacationID)
);

CREATE TABLE #Compensaciones (
    Codigo VARCHAR(20) NOT NULL,
    Periodo NVARCHAR(20) NOT NULL,
    Dias DECIMAL(10,2) NOT NULL,
    PRIMARY KEY (Codigo, Periodo)
);

-- Solicitudes cubiertas completas por la lista.
INSERT INTO #Goces (Codigo, VacationID, Bolsa, Periodo) VALUES
    ('003372135', 1416, 'Legales_Vencidas', '2020-2021'),
    ('003372135', 1685, 'Legales_Vencidas', '2020-2021'),
    ('003372135', 8073, 'Legales_Vencidas', '2023-2024'),
    ('74749800',   983, 'Legales_Vencidas', '2020-2021'),
    ('74749800',  2416, 'Legales_Vencidas', '2021-2022'),
    ('74749800',  2417, 'Legales_Vencidas', '2021-2022'),
    ('60944408',  1874, 'Legales_Vencidas', '2020-2021'),
    ('60944408',  1971, 'Legales_Vencidas', '2020-2021'),
    ('60944408',  2036, 'Legales_Vencidas', '2020-2021'),
    ('60944408',  2037, 'Legales_Vencidas', '2020-2021'),
    ('60944408',  3119, 'Legales_Vencidas', '2021-2022'),
    ('60944408',  6724, 'Legales_Vencidas', '2022-2023'),
    ('60944408',  7168, 'Legales_Vencidas', '2022-2023');

-- Filas sin solicitud: compensaciones agrupadas por empleado y periodo.
INSERT INTO #Compensaciones (Codigo, Periodo, Dias) VALUES
    ('003372135', '2023-2024', 15.00),
    ('74749800',  '2023-2024', 15.00),
    ('70908821',  '2023-2024', 15.00),
    ('70908821',  '2024-2025', 15.00);

-- Validación: códigos, solicitudes, días completos y no duplicados.
SELECT
    g.Codigo,
    e.EmployeeID,
    g.VacationID,
    s.StartDate,
    s.EndDate,
    s.CalendarDays,
    g.Bolsa,
    g.Periodo,
    CASE
        WHEN e.EmployeeID IS NULL THEN 'CODIGO_NO_EXISTE'
        WHEN s.VacationID IS NULL THEN 'SOLICITUD_NO_EXISTE'
        WHEN s.EmployeeID <> e.EmployeeID THEN 'SOLICITUD_OTRO_EMPLEADO'
        WHEN s.Status <> 'approved' THEN 'SOLICITUD_NO_APROBADA'
        WHEN s.RequiereAuditoria = 1 THEN 'REQUIERE_AUDITORIA'
        WHEN EXISTS (
            SELECT 1 FROM Vacaciones_Movimientos m
            WHERE m.EmployeeID = e.EmployeeID
              AND m.TipoMovimiento = 'Goce'
              AND m.ReferenciaTipo = 'Solicitud'
              AND m.ReferenciaID = s.VacationID
              AND m.Estado = 'Vigente') THEN 'YA_TIENE_GOCE'
        ELSE 'OK'
    END AS Estado
FROM #Goces g
LEFT JOIN Empleados e ON e.NumeroDocumento = g.Codigo
LEFT JOIN Solicitudes_Vacaciones s ON s.VacationID = g.VacationID;

SELECT
    c.Codigo,
    e.EmployeeID,
    c.Periodo,
    c.Dias,
    CASE
        WHEN e.EmployeeID IS NULL THEN 'CODIGO_NO_EXISTE'
        WHEN EXISTS (
            SELECT 1 FROM Vacaciones_Movimientos m
            WHERE m.EmployeeID = e.EmployeeID
              AND m.TipoMovimiento = 'Compensacion'
              AND m.Bolsa = 'Legales'
              AND m.Periodo = c.Periodo
              AND m.Estado = 'Vigente') THEN 'YA_TIENE_COMPENSACION'
        ELSE 'OK'
    END AS Estado
FROM #Compensaciones c
LEFT JOIN Empleados e ON e.NumeroDocumento = c.Codigo;

IF @Aplicar = 1
BEGIN
    BEGIN TRAN;

    DECLARE @Codigo VARCHAR(20), @VacationID INT, @Bolsa VARCHAR(30), @Periodo NVARCHAR(20);
    DECLARE @EmployeeID INT, @Dias DECIMAL(10,2), @MovimientoID INT;

    DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT g.Codigo, g.VacationID, g.Bolsa, g.Periodo, e.EmployeeID, s.CalendarDays
        FROM #Goces g
        JOIN Empleados e ON e.NumeroDocumento = g.Codigo
        JOIN Solicitudes_Vacaciones s ON s.VacationID = g.VacationID
        WHERE s.EmployeeID = e.EmployeeID
          AND s.Status = 'approved'
          AND ISNULL(s.RequiereAuditoria, 0) = 0
          AND NOT EXISTS (
              SELECT 1 FROM Vacaciones_Movimientos m
              WHERE m.EmployeeID = e.EmployeeID
                AND m.TipoMovimiento = 'Goce'
                AND m.ReferenciaTipo = 'Solicitud'
                AND m.ReferenciaID = s.VacationID
                AND m.Estado = 'Vigente');

    OPEN cur;
    FETCH NEXT FROM cur INTO @Codigo, @VacationID, @Bolsa, @Periodo, @EmployeeID, @Dias;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        INSERT INTO Vacaciones_Movimientos
            (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
             ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
        SELECT @EmployeeID, 'Goce', @Bolsa, @Periodo, s.StartDate, -s.CalendarDays,
               'Solicitud', s.VacationID, N'Mapeo histórico acumuladas', 'Vigente', @Actor, @Ahora
        FROM Solicitudes_Vacaciones s
        WHERE s.VacationID = @VacationID;

        SET @MovimientoID = SCOPE_IDENTITY();

        INSERT INTO Solicitud_Asignaciones
            (VacationID, MovimientoID, Bolsa, Periodo, Dias, CreadoEl)
        SELECT s.VacationID, @MovimientoID, @Bolsa, @Periodo, s.CalendarDays, @Ahora
        FROM Solicitudes_Vacaciones s
        WHERE s.VacationID = @VacationID;

        UPDATE Solicitudes_Vacaciones
        SET EstadoMapeo = 'Mapeada'
        WHERE VacationID = @VacationID;

        FETCH NEXT FROM cur INTO @Codigo, @VacationID, @Bolsa, @Periodo, @EmployeeID, @Dias;
    END
    CLOSE cur;
    DEALLOCATE cur;

    DECLARE curC CURSOR LOCAL FAST_FORWARD FOR
        SELECT c.Codigo, c.Periodo, c.Dias, e.EmployeeID
        FROM #Compensaciones c
        JOIN Empleados e ON e.NumeroDocumento = c.Codigo
        WHERE NOT EXISTS (
            SELECT 1 FROM Vacaciones_Movimientos m
            WHERE m.EmployeeID = e.EmployeeID
              AND m.TipoMovimiento = 'Compensacion'
              AND m.Bolsa = 'Legales'
              AND m.Periodo = c.Periodo
              AND m.Estado = 'Vigente');

    OPEN curC;
    FETCH NEXT FROM curC INTO @Codigo, @Periodo, @Dias, @EmployeeID;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        INSERT INTO Vacaciones_Movimientos
            (EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
             ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl)
        VALUES
            (@EmployeeID, 'Compensacion', 'Legales', @Periodo,
             DATEFROMPARTS(CAST(LEFT(@Periodo, 4) AS INT) + 1, 2, 1), -@Dias,
             'Manual', NULL, N'Compensación histórica', 'Vigente', @Actor, @Ahora, 0);

        FETCH NEXT FROM curC INTO @Codigo, @Periodo, @Dias, @EmployeeID;
    END
    CLOSE curC;
    DEALLOCATE curC;

    COMMIT;
END




