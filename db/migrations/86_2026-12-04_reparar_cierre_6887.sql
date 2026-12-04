/*
    Reparación selectiva y trazable del cierre V2 incorrecto de EmployeeID 6887.

    Evidencia del defecto:
      - CierreID 337 / periodo 2021-2022.
      - El cierre tomó como derecho objetivo 42 = 30 Legales + 12 Legales_Vencidas.
      - Publicó un Devengo residual de 12 días que no corresponde.

    Este script NO se ejecuta automáticamente. Es idempotente:
      - Solo actúa si el cierre conserva exactamente la evidencia incorrecta.
      - Si ya existe la corrección, no duplica el asiento.
      - No toca la apertura 847, Temp, ni cierres correctos.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @closureId INT = 337;
DECLARE @employeeId INT = 6887;
DECLARE @period NVARCHAR(20) = N'2021-2022';
DECLARE @correctionKey NVARCHAR(200) = N'Repair:Closing:6887:337:-12';
DECLARE @reason NVARCHAR(500) = N'Reparación cierre V2: derecho anual 30, no sumar Legales vencidas 12';

IF NOT EXISTS (
    SELECT 1
    FROM dbo.Vacaciones_Cierres
    WHERE CierreID = @closureId
      AND EmployeeID = @employeeId
      AND Periodo = @period
      AND DiasDevengados = 42.00
      AND DerechosReconocidos = 30.00
      AND SaldoCierre = 12.00)
BEGIN
    PRINT 'Sin cambios: el cierre no conserva la evidencia incorrecta esperada.';
END
ELSE
BEGIN
    BEGIN TRANSACTION;

IF NOT EXISTS (
    SELECT 1
    FROM dbo.Vacaciones_Movimientos
    WHERE PostingKey = @correctionKey)
BEGIN
    INSERT INTO dbo.Vacaciones_Movimientos
    (
        EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
        ReferenciaTipo, ReferenciaID, Motivo, Estado,
        CreadoPor, CreadoEl, VinculoLaboralId, EarningPeriodId,
        PostingKey, SourceSystem, SourceRecordKey
    )
    SELECT
        c.EmployeeID,
        'Ajuste',
        'Legales',
        c.Periodo,
        c.FechaCorte,
        -12.00,
        'Cierre',
        c.CierreID,
        @reason,
        'Vigente',
        'ReparacionCierreV2',
        SYSUTCDATETIME(),
        c.VinculoLaboralId,
        c.EarningPeriodId,
        @correctionKey,
        'IBR',
        'Repair:6887:2021-2022:Closed12'
    FROM dbo.Vacaciones_Cierres c
    WHERE c.CierreID = @closureId;
END;

UPDATE c
SET DiasDevengados = 30.00,
    SaldoCierre = 0.00
FROM dbo.Vacaciones_Cierres c
WHERE c.CierreID = @closureId
  AND c.EmployeeID = @employeeId
  AND c.Periodo = @period
  AND c.DiasDevengados = 42.00
  AND c.SaldoCierre = 12.00;

COMMIT TRANSACTION;

SELECT
    c.CierreID,
    c.EmployeeID,
    c.Periodo,
    c.DiasDevengados,
    c.DerechosReconocidos,
    c.DiasGozados,
    c.SaldoCierre,
    (SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos m
     WHERE m.PostingKey = @correctionKey) AS Correcciones
FROM dbo.Vacaciones_Cierres c
WHERE c.CierreID = @closureId;

END;
