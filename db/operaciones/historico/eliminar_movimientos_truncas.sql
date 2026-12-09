-- Las Truncas viven solo en Vacaciones_LedgerFinal.Truncas.
-- Se eliminan los asientos de Vacaciones_Movimientos para no duplicar el dato.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

DELETE a
FROM Solicitud_Asignaciones a
JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
WHERE m.TipoMovimiento = 'Truncas' OR m.Bolsa = 'Truncas';

UPDATE m
SET MovimientoAnteriorID = NULL
FROM Vacaciones_Movimientos m
WHERE m.MovimientoAnteriorID IN (
    SELECT x.MovimientoID
    FROM Vacaciones_Movimientos x
    WHERE x.TipoMovimiento = 'Truncas' OR x.Bolsa = 'Truncas'
);

DELETE m
FROM Vacaciones_Movimientos m
WHERE m.TipoMovimiento = 'Truncas' OR m.Bolsa = 'Truncas';

COMMIT TRANSACTION;

SELECT COUNT(*) AS TruncasMovimientosRestantes
FROM Vacaciones_Movimientos
WHERE TipoMovimiento = 'Truncas' OR Bolsa = 'Truncas';


