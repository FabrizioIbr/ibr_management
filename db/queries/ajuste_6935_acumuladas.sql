-- 6935: las filas ACUMULACION del Excel deben quedar en
-- Legales_Vencidas_Acumuladas y con su Convenio_Acumulacion.
-- 2020-2021: 3 dias. 2021-2022: 2 + 2 + 18 = 22 dias.
-- La solicitud 2616 conserva 18 en acumuladas y 4 en Legales 2022-2023.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @EmployeeID INT = 6935;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();

BEGIN TRANSACTION;

UPDATE m
SET Bolsa = 'Legales_Vencidas_Acumuladas'
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID = @EmployeeID
  AND m.Estado = 'Vigente'
  AND m.Periodo IN ('2020-2021', '2021-2022')
  AND m.TipoMovimiento IN ('Ganadas', 'Tomadas')
  AND m.Bolsa = 'Legales_Vencidas';

UPDATE a
SET Bolsa = 'Legales_Vencidas_Acumuladas'
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
WHERE m.EmployeeID = @EmployeeID
  AND m.Periodo IN ('2020-2021', '2021-2022')
  AND m.TipoMovimiento = 'Tomadas'
  AND m.Bolsa = 'Legales_Vencidas_Acumuladas';

INSERT INTO Convenios_Acumulacion
    (EmployeeID, PeriodoAcumulado, DiasAcumulados, FechaDocumento, NumeroDocumentoLegal,
     Estado, CreatedAt, DocumentoSubidoBuk, DocumentoFirmado, MovimientoID)
SELECT @EmployeeID, g.Periodo, g.Dias, g.Fecha, NULL,
       'Activo', @Ahora, 0, 0, g.MovimientoID
FROM Vacaciones_Movimientos g
WHERE g.EmployeeID = @EmployeeID
  AND g.TipoMovimiento = 'Ganadas'
  AND g.Bolsa = 'Legales_Vencidas_Acumuladas'
  AND g.Periodo IN ('2020-2021', '2021-2022')
  AND NOT EXISTS (
      SELECT 1 FROM Convenios_Acumulacion c
      WHERE c.EmployeeID = @EmployeeID
        AND c.PeriodoAcumulado = g.Periodo
        AND c.Estado <> 'Anulado'
  );

UPDATE l
SET MaximoGoce = '2023-01-22', CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
WHERE l.EmployeeID = @EmployeeID
  AND l.Periodo = '2020-2021'
  AND l.Tipo = 'Legales_Vencidas'
  AND l.EsVigente = 1;

UPDATE l
SET MaximoGoce = '2024-01-23', CalculadoEl = @Ahora
FROM Vacaciones_LedgerFinal l
WHERE l.EmployeeID = @EmployeeID
  AND l.Periodo = '2021-2022'
  AND l.Tipo = 'Legales_Vencidas'
  AND l.EsVigente = 1;

SELECT m.Periodo, m.TipoMovimiento, m.Bolsa, SUM(m.Dias) AS Dias, COUNT(*) AS N
FROM Vacaciones_Movimientos m
WHERE m.EmployeeID = @EmployeeID
  AND m.Estado = 'Vigente'
  AND m.Periodo IN ('2020-2021', '2021-2022')
GROUP BY m.Periodo, m.TipoMovimiento, m.Bolsa
ORDER BY m.Periodo, m.TipoMovimiento, m.Bolsa;

SELECT c.PeriodoAcumulado, c.DiasAcumulados, c.FechaDocumento, c.MovimientoID
FROM Convenios_Acumulacion c
WHERE c.EmployeeID = @EmployeeID
ORDER BY c.PeriodoAcumulado;

IF @Aplicar = 1
    COMMIT TRANSACTION;
ELSE
    ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;
