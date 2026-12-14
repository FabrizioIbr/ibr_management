/*
  INC-04 - Postvalidación de la reparación de trazabilidad 6.S.10.5.
  SOLO LECTURA. Ejecutar después de 02-reparacion.sql y comparar los totales por solicitud
  con la salida de 01-prevalidacion.sql.
*/
SET NOCOUNT ON;

DECLARE @ExpectedEffective TABLE (MovementID int NOT NULL PRIMARY KEY);
INSERT @ExpectedEffective (MovementID) VALUES (19894), (19895), (19898);

;WITH Candidate AS
(
    SELECT m.MovimientoID, m.EmployeeID, m.TipoMovimiento, m.Bolsa, m.Periodo,
           m.EarningPeriodId, m.ReferenciaTipo, m.ReferenciaID, m.Dias,
           m.Estado, m.CreadoEl, m.Motivo, m.MovimientoAnteriorID,
           m.PostingKey, m.SourceSystem, m.SourceRecordKey,
           CASE WHEN m.Estado = 'Vigente'
                 AND NOT EXISTS
                 (
                     SELECT 1 FROM dbo.Vacaciones_Movimientos r
                     WHERE r.ReversalOfMovementId = m.MovimientoID
                       AND r.Estado = 'Vigente'
                 )
                THEN 1 ELSE 0 END AS EsEfectivo
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND (m.SourceRecordKey LIKE 'Reparacion6105:Goce:%'
           OR m.MovimientoID IN (SELECT MovementID FROM @ExpectedEffective))
      AND m.MovimientoAnteriorID IS NOT NULL
)
SELECT c.*,
       p.Estado AS EstadoOriginal,
       req.EmployeeID AS RequestEmployeeID,
       req.Status AS RequestStatus,
       req.StartDate,
       req.EndDate,
       req.CalendarDays,
       a.AssignmentCount,
       a.AssignmentDays,
       rev.MovimientoID AS ReversalMovementID,
       rev.Estado AS ReversalState,
       CASE WHEN c.EsEfectivo = 1
                 AND c.MovimientoAnteriorID IS NOT NULL
                 AND c.PostingKey = CONCAT('Reparacion6105:Goce:', c.MovimientoID)
                THEN 'SKIP_MANUAL_PRESERVADA'
            WHEN c.EsEfectivo = 1 THEN 'REVISAR_POSTINGKEY'
            ELSE 'HISTORICO_NEUTRALIZADO' END AS SincronizacionEsperada
FROM Candidate c
LEFT JOIN dbo.Vacaciones_Movimientos p
       ON p.MovimientoID = c.MovimientoAnteriorID
LEFT JOIN dbo.Solicitudes_Vacaciones req
       ON req.VacationID = c.ReferenciaID
OUTER APPLY
(
    SELECT COUNT(*) AS AssignmentCount,
           COALESCE(SUM(sa.Dias), 0) AS AssignmentDays
    FROM dbo.Solicitud_Asignaciones sa
    WHERE sa.VacationID = c.ReferenciaID
      AND sa.MovimientoID = c.MovimientoID
) a
OUTER APPLY
(
    SELECT TOP (1) r.MovimientoID, r.Estado
    FROM dbo.Vacaciones_Movimientos r
    WHERE r.ReversalOfMovementId = c.MovimientoID
      AND r.Estado = 'Vigente'
    ORDER BY r.MovimientoID DESC
) rev
ORDER BY c.EsEfectivo DESC, c.MovimientoID;

/* Controles agregados: 8 reemplazos, 8 con fuente, 3 efectivos con clave, 5 históricos sin clave. */
SELECT
    COUNT(*) AS Reemplazos,
    SUM(CASE WHEN SourceSystem = 'IBR' THEN 1 ELSE 0 END) AS ConSourceSystem,
    SUM(CASE WHEN SourceRecordKey = CONCAT('Reparacion6105:Goce:', MovimientoID) THEN 1 ELSE 0 END) AS ConSourceRecordKey,
    SUM(CASE WHEN EsEfectivo = 1 THEN 1 ELSE 0 END) AS Efectivos,
    SUM(CASE WHEN EsEfectivo = 1 AND PostingKey = CONCAT('Reparacion6105:Goce:', MovimientoID) THEN 1 ELSE 0 END) AS EfectivosConPostingKey,
    SUM(CASE WHEN EsEfectivo = 0 AND PostingKey IS NULL THEN 1 ELSE 0 END) AS NeutralizadosSinPostingKey,
    SUM(CASE WHEN EsEfectivo = 0 THEN 1 ELSE 0 END) AS Neutralizados,
    SUM(CASE WHEN (SourceSystem IS NOT NULL AND SourceSystem <> 'IBR')
                  OR (SourceRecordKey IS NOT NULL AND SourceRecordKey <> CONCAT('Reparacion6105:Goce:', MovimientoID))
                  OR (EsEfectivo = 0 AND PostingKey IS NOT NULL)
                  OR (EsEfectivo = 1 AND PostingKey IS NOT NULL
                      AND PostingKey <> CONCAT('Reparacion6105:Goce:', MovimientoID))
             THEN 1 ELSE 0 END) AS MetadataIncompatible
FROM
(
    SELECT m.*, CASE WHEN m.Estado = 'Vigente'
                           AND NOT EXISTS
                           (
                               SELECT 1 FROM dbo.Vacaciones_Movimientos r
                               WHERE r.ReversalOfMovementId = m.MovimientoID
                                 AND r.Estado = 'Vigente'
                           )
                      THEN 1 ELSE 0 END AS EsEfectivo
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.MovimientoAnteriorID IS NOT NULL
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND (m.SourceRecordKey LIKE 'Reparacion6105:Goce:%'
           OR m.MovimientoID IN (SELECT MovementID FROM @ExpectedEffective))
) x;

/* Neutralización exacta: 5 neutralizados con un único reverso vigente de días opuestos. */
;WITH Candidate AS
(
    SELECT m.MovimientoID, m.EmployeeID, m.Dias,
           CASE WHEN m.Estado = 'Vigente'
                 AND NOT EXISTS
                 (
                     SELECT 1 FROM dbo.Vacaciones_Movimientos r
                     WHERE r.ReversalOfMovementId = m.MovimientoID
                       AND r.Estado = 'Vigente'
                 )
                THEN 1 ELSE 0 END AS EsEfectivo
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND m.MovimientoAnteriorID IS NOT NULL
      AND (m.SourceRecordKey LIKE 'Reparacion6105:Goce:%'
           OR m.MovimientoID IN (SELECT MovementID FROM @ExpectedEffective))
),
Reversals AS
(
    SELECT c.MovimientoID,
           COUNT(r.MovimientoID) AS ReversalCount,
           SUM(CASE WHEN r.EmployeeID = c.EmployeeID AND r.Dias = -c.Dias
                    THEN 1 ELSE 0 END) AS ExactCount
    FROM Candidate c
    LEFT JOIN dbo.Vacaciones_Movimientos r
           ON r.ReversalOfMovementId = c.MovimientoID
          AND r.Estado = 'Vigente'
    GROUP BY c.MovimientoID, c.EmployeeID, c.Dias
)
SELECT
    SUM(CASE WHEN c.EsEfectivo = 1 THEN 1 ELSE 0 END) AS Efectivos,
    SUM(CASE WHEN c.EsEfectivo = 0 THEN 1 ELSE 0 END) AS Neutralizados,
    SUM(CASE WHEN c.EsEfectivo = 0 AND rv.ReversalCount = 1 AND rv.ExactCount = 1
             THEN 1 ELSE 0 END) AS NeutralizadosConReversoExacto
FROM Candidate c
JOIN Reversals rv ON rv.MovimientoID = c.MovimientoID;
/* No debe haber colisiones de PostingKey vigente. */
SELECT PostingKey, COUNT(*) AS Cantidad
FROM dbo.Vacaciones_Movimientos
WHERE PostingKey IS NOT NULL
GROUP BY PostingKey
HAVING COUNT(*) > 1;

/* Verificación de integridad por solicitud: asignaciones vs días del movimiento efectivo. */
SELECT c.ReferenciaID AS VacationID,
       c.MovimientoID,
       ABS(c.Dias) AS DiasMovimiento,
       COALESCE(SUM(sa.Dias), 0) AS DiasAsignados,
       CASE WHEN ABS(c.Dias) <> COALESCE(SUM(sa.Dias), 0) THEN 'REVISAR' ELSE 'OK' END AS EstadoAsignacion
FROM dbo.Vacaciones_Movimientos c
LEFT JOIN dbo.Solicitud_Asignaciones sa
       ON sa.VacationID = c.ReferenciaID
      AND sa.MovimientoID = c.MovimientoID
WHERE c.MovimientoID IN (SELECT MovementID FROM @ExpectedEffective)
   OR c.SourceRecordKey LIKE 'Reparacion6105:Goce:%'
GROUP BY c.ReferenciaID, c.MovimientoID, c.Dias
ORDER BY c.MovimientoID;

/* Totales efectivos por solicitud; comparar esta salida con 01-prevalidacion.sql. */
SELECT req.VacationID,
       SUM(CASE WHEN m.Estado = 'Vigente' THEN m.Dias ELSE 0 END) AS SaldoMovimientosVigentes,
       (SELECT COALESCE(SUM(sa.Dias), 0) FROM dbo.Solicitud_Asignaciones sa
        WHERE sa.VacationID = req.VacationID) AS DiasAsignados
FROM dbo.Solicitudes_Vacaciones req
LEFT JOIN dbo.Vacaciones_Movimientos m
       ON m.ReferenciaTipo = 'Solicitud'
      AND m.ReferenciaID = req.VacationID
WHERE req.VacationID IN
      (
          SELECT ReferenciaID
          FROM dbo.Vacaciones_Movimientos
          WHERE MovimientoID IN (SELECT MovementID FROM @ExpectedEffective)
             OR SourceRecordKey LIKE 'Reparacion6105:Goce:%'
      )
GROUP BY req.VacationID
ORDER BY req.VacationID;
