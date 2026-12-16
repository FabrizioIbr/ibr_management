-- 39: backfill de Truncas de ApiBuk a Vacaciones_Movimientos.
--
-- Contexto: la sincronizacion actualiza Vacaciones_LedgerFinal.Truncas, pero el motor FIFO
-- solo construye bolsas desde Vacaciones_Movimientos. Sin este asiento, las truncas del
-- periodo actual no estan disponibles para asignar solicitudes y aparecen falsos "SinSaldo"
-- o "CeldaNoCuadra" en el paso 2.
--
-- La sincronizacion ya crea/actualiza este movimiento para los proximos ciclos. Este script
-- hace el backfill idempotente de los colaboradores existentes.
--
-- Regla:
--   * una sola fila vigente por empleado/periodo con Bolsa='Truncas' y Dias>0;
--   * no crea duplicado si ya existe cualquier movimiento manual de truncas del periodo;
--   * no modifica el Historial ni el saldo: solo refleja en el libro lo que ya esta en C4.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

INSERT INTO dbo.Vacaciones_Movimientos
(
    EmployeeID,
    TipoMovimiento,
    Bolsa,
    Periodo,
    Fecha,
    Dias,
    ReferenciaTipo,
    ReferenciaID,
    Motivo,
    Estado,
    CreadoPor,
    CreadoEl,
    EsAcumulada
)
SELECT
    l.EmployeeID,
    'Truncas',
    'Truncas',
    l.Periodo,
    COALESCE(l.InicioPeriodo, CAST(GETDATE() AS DATE)),
    l.Truncas,
    'Cierre',
    NULL,
    'Truncas API',
    'Vigente',
    'API Buk',
    SYSUTCDATETIME(),
    0
FROM dbo.Vacaciones_LedgerFinal l
WHERE l.Tipo = 'Legales'
  AND l.EsVigente = 1
  AND l.Truncas > 0
  AND NOT EXISTS
  (
      SELECT 1
      FROM dbo.Vacaciones_Movimientos m
      WHERE m.EmployeeID = l.EmployeeID
        AND m.Periodo = l.Periodo
        AND m.Bolsa = 'Truncas'
        AND m.Dias > 0
        AND m.Estado = 'Vigente'
  );

DECLARE @Filas INT = @@ROWCOUNT;

COMMIT TRANSACTION;

PRINT CONCAT('39 aplicado: ', @Filas, ' movimiento(s) de Truncas API creados.');
