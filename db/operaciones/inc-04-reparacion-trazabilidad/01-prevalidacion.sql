/*
  INC-04 - Prevalidación de reparación de trazabilidad 6.S.10.5.
  SOLO LECTURA. No modifica datos, esquema ni configuración.

  Los IDs 19894, 19895 y 19898 son evidencia diagnóstica del incidente, no una regla
  funcional del sistema. El script identifica el conjunto por patrón y usa los IDs solo
  como control de alcance.
*/
SET NOCOUNT ON;

DECLARE @Expected TABLE (MovementID int NOT NULL PRIMARY KEY);
INSERT @Expected (MovementID) VALUES (19894), (19895), (19898);
DECLARE @ExpectedIncidentCount int = 8;

;WITH Candidate AS
(
    SELECT m.MovimientoID, m.EmployeeID, m.TipoMovimiento, m.Bolsa, m.Periodo,
           m.EarningPeriodId, m.ReferenciaTipo, m.ReferenciaID, m.Dias,
           m.Estado, m.CreadoPor, m.CreadoEl, m.Motivo,
           m.MovimientoAnteriorID, m.PostingKey, m.SourceSystem,
           m.SourceRecordKey, m.ReversalOfMovementId,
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
      AND ((m.PostingKey IS NULL AND m.SourceSystem IS NULL AND m.SourceRecordKey IS NULL)
           OR (m.SourceSystem = 'IBR'
               AND (m.SourceRecordKey IS NULL OR m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))
               AND (m.PostingKey IS NULL OR m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))))
)
SELECT c.*,
       p.Estado AS EstadoOriginal,
       p.Motivo AS MotivoOriginal,
       req.EmployeeID AS RequestEmployeeID,
       req.Status AS RequestStatus,
       req.StartDate,
       req.EndDate,
       req.CalendarDays,
       a.AssignmentCount,
       a.AssignmentDays,
       a.MovementCount,
       rev.MovimientoID AS ReversalMovementID,
       rev.Dias AS ReversalDays,
       rev.Estado AS ReversalState,
       active.ActiveGoceCount,
       active.ActiveGoceDays
FROM Candidate c
LEFT JOIN dbo.Vacaciones_Movimientos p
       ON p.MovimientoID = c.MovimientoAnteriorID
LEFT JOIN dbo.Solicitudes_Vacaciones req
       ON req.VacationID = c.ReferenciaID
OUTER APPLY
(
    SELECT COUNT(*) AS AssignmentCount,
           COALESCE(SUM(sa.Dias), 0) AS AssignmentDays,
           COUNT(DISTINCT sa.MovimientoID) AS MovementCount
    FROM dbo.Solicitud_Asignaciones sa
    WHERE sa.VacationID = c.ReferenciaID
      AND sa.MovimientoID = c.MovimientoID
) a
OUTER APPLY
(
    SELECT TOP (1) r.MovimientoID, r.Dias, r.Estado
    FROM dbo.Vacaciones_Movimientos r
    WHERE r.ReversalOfMovementId = c.MovimientoID
      AND r.Estado = 'Vigente'
    ORDER BY r.MovimientoID DESC
) rev
OUTER APPLY
(
    SELECT COUNT(*) AS ActiveGoceCount,
           COALESCE(SUM(x.Dias), 0) AS ActiveGoceDays
    FROM dbo.Vacaciones_Movimientos x
    WHERE x.ReferenciaTipo = 'Solicitud'
      AND x.ReferenciaID = c.ReferenciaID
      AND x.TipoMovimiento = 'Goce'
      AND x.Estado = 'Vigente'
) active
ORDER BY c.MovimientoID;

/* Control de alcance: el conjunto por patrón debe ser exactamente el incidente conocido. */
;WITH Candidate AS
(
    SELECT m.MovimientoID
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND m.MovimientoAnteriorID IS NOT NULL
      AND ((m.PostingKey IS NULL AND m.SourceSystem IS NULL AND m.SourceRecordKey IS NULL)
           OR (m.SourceSystem = 'IBR'
               AND (m.SourceRecordKey IS NULL OR m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))
               AND (m.PostingKey IS NULL OR m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))))
)
SELECT
    (SELECT COUNT(*) FROM Candidate) AS Candidatos,
    @ExpectedIncidentCount AS EsperadosIncidente,
    CASE WHEN (SELECT COUNT(*) FROM Candidate) < @ExpectedIncidentCount
         THEN @ExpectedIncidentCount - (SELECT COUNT(*) FROM Candidate) ELSE 0 END AS FaltanCandidatos,
    CASE WHEN (SELECT COUNT(*) FROM Candidate) > @ExpectedIncidentCount
         THEN (SELECT COUNT(*) FROM Candidate) - @ExpectedIncidentCount ELSE 0 END AS SobranCandidatos,
    (SELECT COUNT(*) FROM @Expected e WHERE NOT EXISTS
        (SELECT 1 FROM Candidate c WHERE c.MovimientoID = e.MovementID)) AS FaltanIDsConocidos,
    (SELECT COUNT(*) FROM Candidate c WHERE NOT EXISTS
        (SELECT 1 FROM @Expected e WHERE e.MovementID = c.MovimientoID)) AS CandidatosNoListados,
    (SELECT COUNT(*) FROM Candidate c
     WHERE c.MovimientoID IN (SELECT MovementID FROM @Expected)
       AND EXISTS
       (
           SELECT 1 FROM dbo.Vacaciones_Movimientos m
           WHERE m.MovimientoID = c.MovimientoID
             AND m.Estado = 'Vigente'
             AND NOT EXISTS
             (
                 SELECT 1 FROM dbo.Vacaciones_Movimientos r
                 WHERE r.ReversalOfMovementId = m.MovimientoID
                   AND r.Estado = 'Vigente'
             )
       )) AS EfectivosEsperados,
    (SELECT STRING_AGG(CONVERT(varchar(12), c.MovimientoID), ',')
            WITHIN GROUP (ORDER BY c.MovimientoID)
     FROM Candidate c) AS IDsCandidatos;

/* Neutralización: 5 reemplazos deben tener un único reverso vigente exacto. */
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
      AND ((m.PostingKey IS NULL AND m.SourceSystem IS NULL AND m.SourceRecordKey IS NULL)
           OR (m.SourceSystem = 'IBR'
               AND (m.SourceRecordKey IS NULL OR m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))
               AND (m.PostingKey IS NULL OR m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))))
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
    SUM(CASE WHEN c.EsEfectivo = 0
                  AND rv.ReversalCount = 1
                  AND rv.ExactCount = 1
             THEN 1 ELSE 0 END) AS NeutralizadosConReversoExacto
FROM Candidate c
JOIN Reversals rv ON rv.MovimientoID = c.MovimientoID;
/* Otras ejecuciones del mismo procedimiento, no limitadas a los IDs conocidos. */
SELECT CONVERT(date, CreadoEl) AS FechaCreacion,
       CreadoPor,
       Motivo,
       COUNT(*) AS Movimientos,
       MIN(MovimientoID) AS MinMovimientoID,
       MAX(MovimientoID) AS MaxMovimientoID
FROM dbo.Vacaciones_Movimientos
WHERE TipoMovimiento = 'Goce'
  AND ReferenciaTipo = 'Solicitud'
  AND Motivo LIKE N'%identidad%'
  AND MovimientoAnteriorID IS NOT NULL
  AND PostingKey IS NULL
  AND SourceSystem IS NULL
  AND SourceRecordKey IS NULL
GROUP BY CONVERT(date, CreadoEl), CreadoPor, Motivo
ORDER BY FechaCreacion, MinMovimientoID;

/* Colisiones de las claves que se proponen. Debe devolver 0 filas. */
;WITH Candidate AS
(
    SELECT m.MovimientoID
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND m.MovimientoAnteriorID IS NOT NULL
      AND ((m.PostingKey IS NULL AND m.SourceSystem IS NULL AND m.SourceRecordKey IS NULL)
           OR (m.SourceSystem = 'IBR'
               AND (m.SourceRecordKey IS NULL OR m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))
               AND (m.PostingKey IS NULL OR m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))))
)
SELECT m.MovimientoID, m.PostingKey, m.SourceRecordKey
FROM dbo.Vacaciones_Movimientos m
WHERE (m.PostingKey IN
      (
          SELECT CONCAT('Reparacion6105:Goce:', c.MovimientoID)
          FROM Candidate c
      )
   OR m.SourceRecordKey IN
      (
          SELECT CONCAT('Reparacion6105:Goce:', c.MovimientoID)
          FROM Candidate c
      ))
   AND m.MovimientoID NOT IN (SELECT MovimientoID FROM Candidate)
ORDER BY m.MovimientoID;

/* Línea base efectiva por solicitud. Guardar este resultado para comparar con 03. */
SELECT req.VacationID,
       (SELECT COALESCE(SUM(m.Dias), 0)
        FROM dbo.Vacaciones_Movimientos m
        WHERE m.ReferenciaTipo = 'Solicitud'
          AND m.ReferenciaID = req.VacationID
          AND m.Estado = 'Vigente') AS SaldoMovimientosVigentes,
       (SELECT COALESCE(SUM(sa.Dias), 0)
        FROM dbo.Solicitud_Asignaciones sa
        WHERE sa.VacationID = req.VacationID) AS DiasAsignados
FROM dbo.Solicitudes_Vacaciones req
WHERE req.VacationID IN
      (
          SELECT ReferenciaID
          FROM dbo.Vacaciones_Movimientos
          WHERE MovimientoID IN (SELECT MovementID FROM @Expected)
      )
ORDER BY req.VacationID;



