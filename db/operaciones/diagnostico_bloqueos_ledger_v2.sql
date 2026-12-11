/*
   Diagnóstico de solo lectura de BlockedEmployees para la apertura Indicadores V2.
   Alcance: mismo universo del lector (CompanyID = 2 y Status exacto 'activo').
   No escribe datos. Todas las instrucciones ejecutables son SELECT/CTE.

   El corte se deriva de IntegrationRuns.RunID = 143, EndpointID = 5, convirtiendo
   StartedAt UTC a hora Perú (UTC-5). Si el ID del run difiere, cambie solo el literal
   143 en RunContext. No usar el saldo preliminar del run como valor de comparación.

   Devuelve tres conjuntos:
   1) reglas que marcan/reproducen candidatos bloqueados, ledger/Buk/conciliación;
   2) movimientos vigentes y sus vínculos/períodos ya resueltos o faltantes;
   3) asignaciones efectivas (aplicando reversos como VacationEffectiveAssignments).

   Las reglas de Periodo/Vínculo, proyección de bolsas y saldo total son código C#.
   El conjunto 2/3 entrega todos sus datos de entrada; sus resultados SQL se marcan como
   candidatos cuando la equivalencia no puede garantizarse en T-SQL sin duplicar el motor.
*/

;WITH
RunContext AS
(
    SELECT TOP (1)
        ir.RunID,
        ir.EndpointID,
        ir.TriggerType,
        ir.Status AS RunStatus,
        ir.StartedAt AS StartedAtUtc,
        CONVERT(date, DATEADD(hour, -5, ir.StartedAt)) AS FechaReferenciaPeru,
        ir.Fetched,
        ir.Inserted,
        ir.Updated,
        ir.Failed,
        ir.ErrorMessage
    FROM dbo.IntegrationRuns AS ir
    WHERE ir.RunID = 143
      AND ir.EndpointID = 5
),
Universe AS
(
    SELECT e.EmployeeID, e.FullName, e.CompanyID, e.Status,
           e.HireDate, e.FechaCese,
           e.SaldoActualBuk, e.SaldoLegalesBuk, e.SaldoLegalesVencidasBuk,
           e.SaldosBukSyncAt
    FROM dbo.Empleados AS e
    WHERE e.CompanyID = 2
      AND e.Status = 'activo'
),
LedgerCurrent AS
(
    SELECT l.LedgerID, l.EmployeeID, l.Periodo, l.Tipo,
           l.InicioPeriodo, l.FinPeriodo, l.MaximoGoce,
           l.Ganadas, l.Tomadas, l.Compensadas, l.Adelantadas,
           l.Vencidas, l.Truncas, l.Acumuladas, l.SaldoPendiente,
           l.ReservasAprobadas, l.Suspense, l.Confianza,
           l.VinculoLaboralId, l.EarningPeriodId, l.OpeningRunId,
           l.CalculadoEl
    FROM dbo.Vacaciones_LedgerFinal AS l
    INNER JOIN Universe AS u ON u.EmployeeID = l.EmployeeID
    WHERE l.EsVigente = 1
),
MovementsCurrent AS
(
    SELECT m.MovimientoID, m.EmployeeID, m.TipoMovimiento, m.Bolsa, m.Periodo,
           m.Fecha, m.Dias, m.ReferenciaTipo, m.ReferenciaID, m.Estado,
           m.VinculoLaboralId, m.EarningPeriodId, m.ReversalOfMovementId,
           m.SourceSystem, m.SourceRecordKey, m.OpeningRunId, m.Confianza,
           m.EstadoRevision, m.EsAcumulada
    FROM dbo.Vacaciones_Movimientos AS m
    INNER JOIN Universe AS u ON u.EmployeeID = m.EmployeeID
    WHERE m.Estado = 'Vigente'
),
AssignmentBase AS
(
    SELECT a.AsignacionID, a.VacationID, a.MovimientoID, a.Bolsa, a.Periodo,
           a.Dias, a.VinculoLaboralId, a.EarningPeriodId,
           m.EmployeeID, ABS(m.Dias) AS MovementDays
    FROM dbo.Solicitud_Asignaciones AS a
    INNER JOIN MovementsCurrent AS m ON m.MovimientoID = a.MovimientoID
),
ReversalTotals AS
(
    SELECT m.ReversalOfMovementId AS MovimientoID,
           SUM(ABS(m.Dias)) AS DiasRevertidos
    FROM dbo.Vacaciones_Movimientos AS m
    WHERE m.Estado = 'Vigente'
      AND m.ReversalOfMovementId IS NOT NULL
    GROUP BY m.ReversalOfMovementId
),
AssignmentWindow AS
(
    SELECT a.*,
           COALESCE(r.DiasRevertidos, 0) AS DiasRevertidos,
           COALESCE(SUM(a.Dias) OVER
             (PARTITION BY a.MovimientoID ORDER BY a.AsignacionID
              ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS DiasPreviosAsignados
    FROM AssignmentBase AS a
    LEFT JOIN ReversalTotals AS r ON r.MovimientoID = a.MovimientoID
),
EffectiveAssignments AS
(
    SELECT w.*,
           CASE
             WHEN w.MovementDays - CASE WHEN w.DiasRevertidos > w.MovementDays
                                        THEN w.MovementDays ELSE w.DiasRevertidos END <= 0.00005
               THEN CONVERT(decimal(18,4), 0)
             WHEN w.DiasRevertidos > w.DiasPreviosAsignados
               THEN w.Dias - CASE WHEN w.Dias < w.DiasRevertidos - w.DiasPreviosAsignados
                                  THEN w.Dias ELSE w.DiasRevertidos - w.DiasPreviosAsignados END
             ELSE w.Dias
           END AS DiasEfectivos,
           CASE WHEN NULLIF(LTRIM(RTRIM(w.VinculoLaboralId)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(w.EarningPeriodId)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(w.Periodo)), '') IS NOT NULL
                THEN 1 ELSE 0 END AS IdentidadCompleta
    FROM AssignmentWindow AS w
),
AssignmentByMovement AS
(
    SELECT a.MovimientoID,
           COUNT(*) AS CantidadAsignacionesEfectivas,
           SUM(CASE WHEN a.IdentidadCompleta = 1 THEN 0 ELSE 1 END) AS AsignacionesIdentidadIncompleta,
           COUNT(DISTINCT NULLIF(LTRIM(RTRIM(a.VinculoLaboralId)), '') COLLATE Latin1_General_100_CI_AS) AS CantidadVinculos,
           MIN(NULLIF(LTRIM(RTRIM(a.VinculoLaboralId)), '')) AS VinculoAsignado,
           SUM(a.DiasEfectivos) AS DiasEfectivos
    FROM EffectiveAssignments AS a
    WHERE a.DiasEfectivos > 0.00005
    GROUP BY a.MovimientoID
),
LinkSource AS
(
    SELECT ep.EmployeeID,
           COALESCE(NULLIF(LTRIM(RTRIM(ep.VinculoLaboralId)), ''),
                    CONCAT('BUK:', ep.EmployeeID, ':', CONVERT(char(10), ep.HireDateAnterior, 23))) AS VinculoLaboralId,
           ep.HireDateAnterior AS FechaIngreso,
           ep.FechaCese,
           ep.PeriodoID AS SourceID,
           'EmpleadoPeriodos' AS SourceType,
           ep.VinculoLaboralId AS VinculoPersistido
    FROM dbo.EmpleadoPeriodos AS ep
    INNER JOIN Universe AS u ON u.EmployeeID = ep.EmployeeID
    WHERE ep.HireDateAnterior IS NOT NULL
    UNION ALL
    SELECT u.EmployeeID,
           CONCAT('BUK:', u.EmployeeID, ':', CONVERT(char(10), u.HireDate, 23)),
           u.HireDate,
           u.FechaCese,
           CONVERT(int, NULL),
           'Empleados vigente',
           CONVERT(nvarchar(80), NULL)
    FROM Universe AS u
    WHERE u.HireDate IS NOT NULL
),
LinkKeyErrors AS
(
    SELECT s.EmployeeID, s.FechaIngreso, s.FechaCese, s.VinculoLaboralId,
           CONCAT('Vínculo persistido no coincide con BUK:{EmployeeID}:{HireDate}: ',
                  s.VinculoPersistido, ' vs ',
                  CONCAT('BUK:', s.EmployeeID, ':', CONVERT(char(10), s.FechaIngreso, 23))) AS Motivo,
           'VacationLaborLinkResolver.Resolve: clave canónica inconsistente' AS Regla
    FROM LinkSource AS s
    WHERE NULLIF(LTRIM(RTRIM(s.VinculoPersistido)), '') IS NOT NULL
      AND s.VinculoPersistido COLLATE Latin1_General_100_CI_AS <>
          CONCAT('BUK:', s.EmployeeID, ':', CONVERT(char(10), s.FechaIngreso, 23)) COLLATE Latin1_General_100_CI_AS
),
LinkOverlapErrors AS
(
    SELECT DISTINCT a.EmployeeID, a.FechaIngreso, a.FechaCese, a.VinculoLaboralId,
           CONCAT('Vínculos solapados: ', a.VinculoLaboralId, ' / ', b.VinculoLaboralId) AS Motivo,
           'VacationLaborLinkResolver.EnsureNoOverlap: intervalos laborales se intersectan' AS Regla
    FROM LinkSource AS a
    INNER JOIN LinkSource AS b
      ON b.EmployeeID = a.EmployeeID
     AND b.VinculoLaboralId COLLATE Latin1_General_100_CI_AS > a.VinculoLaboralId COLLATE Latin1_General_100_CI_AS
     AND a.FechaIngreso <= COALESCE(b.FechaCese, CONVERT(date, '99991231'))
     AND b.FechaIngreso <= COALESCE(a.FechaCese, CONVERT(date, '99991231'))
),
LinkDuplicateErrors AS
(
    SELECT a.EmployeeID, MIN(a.FechaIngreso) AS FechaIngreso,
           MAX(a.FechaCese) AS FechaCese, a.VinculoLaboralId,
           CONCAT('Vínculo repetido con fechas incompatibles: ', a.VinculoLaboralId) AS Motivo,
           'VacationLaborLinkResolver.Restore: misma clave con distinta fecha ingreso/cese' AS Regla
    FROM LinkSource AS a
    GROUP BY a.EmployeeID, a.VinculoLaboralId
    HAVING COUNT(DISTINCT CONCAT(CONVERT(char(10), a.FechaIngreso, 23), '|',
                                 COALESCE(CONVERT(char(10), a.FechaCese, 23), '<NULL>'))) > 1
),
LinkErrors AS
(
    SELECT * FROM LinkKeyErrors
    UNION ALL SELECT * FROM LinkOverlapErrors
    UNION ALL SELECT * FROM LinkDuplicateErrors
),
LinkErrorEmployees AS
(
    SELECT DISTINCT EmployeeID FROM LinkErrors
),
Links AS
(
    SELECT DISTINCT s.EmployeeID, s.VinculoLaboralId, s.FechaIngreso, s.FechaCese
    FROM LinkSource AS s
    WHERE NOT EXISTS (SELECT 1 FROM LinkErrorEmployees AS x WHERE x.EmployeeID = s.EmployeeID)
),
LedgerIdentityDuplicates AS
(
    SELECT l.EmployeeID, l.Periodo, l.Tipo,
           COUNT(*) AS FilasLedger,
           COUNT(DISTINCT CONCAT(COALESCE(LTRIM(RTRIM(l.VinculoLaboralId)), ''), NCHAR(31),
                                 COALESCE(LTRIM(RTRIM(l.EarningPeriodId)), ''))
                  COLLATE Latin1_General_100_CI_AS) AS Identidades
    FROM LedgerCurrent AS l
    GROUP BY l.EmployeeID, l.Periodo, l.Tipo
    HAVING COUNT(DISTINCT CONCAT(COALESCE(LTRIM(RTRIM(l.VinculoLaboralId)), ''), NCHAR(31),
                                 COALESCE(LTRIM(RTRIM(l.EarningPeriodId)), ''))
                  COLLATE Latin1_General_100_CI_AS) > 1
),
MovementEvaluation AS
(
    SELECT m.*,
           CASE WHEN m.TipoMovimiento IN ('Compensacion','Compensadas')
                     AND NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NULL THEN 1 ELSE 0 END AS EsCompensacionSuspense,
           CASE WHEN NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NOT NULL
                     AND NULLIF(LTRIM(RTRIM(m.EarningPeriodId)), '') IS NOT NULL THEN 1 ELSE 0 END AS IdentidadMovimientoCompleta,
           COALESCE(abm.CantidadAsignacionesEfectivas, 0) AS CantidadAsignacionesEfectivas,
           COALESCE(abm.AsignacionesIdentidadIncompleta, 0) AS AsignacionesIdentidadIncompleta,
           COALESCE(abm.CantidadVinculos, 0) AS CantidadVinculosAsignacion,
           abm.VinculoAsignado,
           COALESCE(lm.CantidadVinculosCoincidentes, 0) AS CantidadVinculosPeriodo,
           lm.VinculoCoincidente,
           CASE
             WHEN NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(m.EarningPeriodId)), '') IS NOT NULL
               THEN LTRIM(RTRIM(m.VinculoLaboralId))
             WHEN NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NULL
                  AND m.TipoMovimiento = 'Goce'
                  AND COALESCE(abm.CantidadAsignacionesEfectivas, 0) > 0
                  AND COALESCE(abm.AsignacionesIdentidadIncompleta, 0) = 0
                  AND COALESCE(abm.CantidadVinculos, 0) = 1
                  AND (NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NULL
                       OR m.VinculoLaboralId COLLATE Latin1_General_100_CI_AS = abm.VinculoAsignado COLLATE Latin1_General_100_CI_AS)
               THEN abm.VinculoAsignado
             WHEN NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NOT NULL
                  AND COALESCE(lm.CantidadVinculosCoincidentes, 0) = 1
               THEN lm.VinculoCoincidente
             ELSE NULL
           END AS VinculoResuelto
    FROM MovementsCurrent AS m
    LEFT JOIN AssignmentByMovement AS abm ON abm.MovimientoID = m.MovimientoID
    OUTER APPLY
    (
        SELECT COUNT(*) AS CantidadVinculosCoincidentes,
               MIN(l.VinculoLaboralId) AS VinculoCoincidente
        FROM Links AS l
        CROSS APPLY
        (
            SELECT TRY_CONVERT(int, LEFT(LTRIM(RTRIM(m.Periodo)), 4)) - YEAR(l.FechaIngreso) + 1 AS PeriodIndex
        ) AS pi
        CROSS APPLY
        (
            SELECT DATEADD(year, pi.PeriodIndex - 1, l.FechaIngreso) AS PeriodStart
        ) AS ps
        CROSS APPLY
        (
            SELECT CASE
                     WHEN CONVERT(date, (SELECT FechaReferenciaPeru FROM RunContext)) < l.FechaIngreso THEN 3
                     WHEN DATEADD(year, DATEDIFF(year, l.FechaIngreso,
                                      (SELECT FechaReferenciaPeru FROM RunContext)), l.FechaIngreso)
                          > (SELECT FechaReferenciaPeru FROM RunContext)
                       THEN DATEDIFF(year, l.FechaIngreso, (SELECT FechaReferenciaPeru FROM RunContext)) + 2
                     ELSE DATEDIFF(year, l.FechaIngreso, (SELECT FechaReferenciaPeru FROM RunContext)) + 3
                   END AS MaxGeneratedIndex
        ) AS mx
        WHERE l.EmployeeID = m.EmployeeID
          AND pi.PeriodIndex BETWEEN 1 AND mx.MaxGeneratedIndex
          AND LTRIM(RTRIM(m.Periodo)) COLLATE Latin1_General_100_CI_AS =
              CONCAT(YEAR(ps.PeriodStart), '-', YEAR(ps.PeriodStart) + 1) COLLATE Latin1_General_100_CI_AS
          AND (l.FechaCese IS NULL OR ps.PeriodStart <= l.FechaCese)
          AND (NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NULL
               OR l.VinculoLaboralId COLLATE Latin1_General_100_CI_AS = m.VinculoLaboralId COLLATE Latin1_General_100_CI_AS)
    ) AS lm
),
MovementIdentityFailures AS
(
    SELECT m.EmployeeID, m.Periodo, m.Bolsa, m.MovimientoID,
           CASE
             WHEN m.EsCompensacionSuspense = 1 THEN NULL
             WHEN m.IdentidadMovimientoCompleta = 1 THEN NULL
             WHEN NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NULL
               THEN 'Movimiento sin Periodo: no es compensación suspense ni Goce con asignaciones efectivas, identidad completa y un único vínculo'
             WHEN m.CantidadVinculosPeriodo = 0
               THEN 'No existe vínculo laboral que resuelva el Periodo del movimiento o el vínculo declarado no coincide'
             WHEN m.CantidadVinculosPeriodo > 1
               THEN 'Periodo ambiguo: más de un vínculo laboral coincide y el movimiento no fija un vínculo válido'
             ELSE NULL
           END AS Motivo
    FROM MovementEvaluation AS m
    WHERE m.EsCompensacionSuspense = 0
      AND m.IdentidadMovimientoCompleta = 0
      AND
      (
          (NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NULL
           AND NOT (m.TipoMovimiento = 'Goce'
                    AND m.CantidadAsignacionesEfectivas > 0
                    AND m.AsignacionesIdentidadIncompleta = 0
                    AND m.CantidadVinculosAsignacion = 1
                    AND (NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NULL
                         OR m.VinculoLaboralId COLLATE Latin1_General_100_CI_AS = m.VinculoAsignado COLLATE Latin1_General_100_CI_AS)))
          OR (NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NOT NULL AND m.CantidadVinculosPeriodo <> 1)
      )
),
ResolvedMovements AS
(
    SELECT m.EmployeeID, m.MovimientoID, m.Periodo, m.Bolsa,
           m.EarningPeriodId, m.VinculoResuelto
    FROM MovementEvaluation AS m
    WHERE m.EsCompensacionSuspense = 0
      AND m.VinculoResuelto IS NOT NULL
),
MultipleEarningPeriod AS
(
    SELECT EmployeeID, Periodo, VinculoResuelto,
           COUNT(DISTINCT COALESCE(NULLIF(LTRIM(RTRIM(EarningPeriodId)), ''), LTRIM(RTRIM(Periodo)))
                 COLLATE Latin1_General_100_CI_AS) AS CantidadEarningPeriod
    FROM ResolvedMovements
    WHERE NULLIF(LTRIM(RTRIM(Periodo)), '') IS NOT NULL
    GROUP BY EmployeeID, Periodo, VinculoResuelto
    HAVING COUNT(DISTINCT COALESCE(NULLIF(LTRIM(RTRIM(EarningPeriodId)), ''), LTRIM(RTRIM(Periodo)))
                 COLLATE Latin1_General_100_CI_AS) > 1
),
ProjectionIdentityCollision AS
(
    SELECT EmployeeID, Periodo, Bolsa,
           COUNT(DISTINCT VinculoResuelto COLLATE Latin1_General_100_CI_AS) AS CantidadVinculos,
           STRING_AGG(CONVERT(varchar(max), VinculoResuelto), ' | ') AS Vinculos
    FROM ResolvedMovements
    WHERE NULLIF(LTRIM(RTRIM(Periodo)), '') IS NOT NULL
      AND NULLIF(LTRIM(RTRIM(Bolsa)), '') IS NOT NULL
    GROUP BY EmployeeID, Periodo, Bolsa
    HAVING COUNT(DISTINCT VinculoResuelto COLLATE Latin1_General_100_CI_AS) > 1
),
NoMovementNoLedgerEvidence AS
(
    SELECT u.EmployeeID
    FROM Universe AS u
    WHERE NOT EXISTS (SELECT 1 FROM MovementsCurrent AS m WHERE m.EmployeeID = u.EmployeeID)
      AND NOT EXISTS (SELECT 1 FROM LedgerCurrent AS l WHERE l.EmployeeID = u.EmployeeID)
),
CurrentLinkEvidenceLoss AS
(
    SELECT u.EmployeeID, l.Periodo, l.Tipo,
           COUNT(*) AS FilasC4,
           SUM(CASE WHEN ABS(l.SaldoPendiente) > 0.00005 THEN 1 ELSE 0 END) AS FilasConSaldoNoCero
    FROM Universe AS u
    INNER JOIN LedgerCurrent AS l ON l.EmployeeID = u.EmployeeID
    OUTER APPLY
    (
        SELECT COUNT(*) AS LinkCount,
               MAX(CASE WHEN u.FechaCese IS NULL AND u.HireDate IS NOT NULL
                        THEN CONCAT('BUK:', u.EmployeeID, ':', CONVERT(char(10), u.HireDate, 23)) END) AS CurrentLink
        FROM Links AS x WHERE x.EmployeeID = u.EmployeeID
    ) AS lc
    WHERE lc.LinkCount > 1
      AND COALESCE(LTRIM(RTRIM(l.VinculoLaboralId)), '') COLLATE Latin1_General_100_CI_AS
          <> COALESCE(LTRIM(RTRIM(lc.CurrentLink)), '') COLLATE Latin1_General_100_CI_AS
    GROUP BY u.EmployeeID, l.Periodo, l.Tipo
    HAVING SUM(CASE WHEN ABS(l.SaldoPendiente) > 0.00005 THEN 1 ELSE 0 END) > 0
),
BlockReasons AS
(
    SELECT m.EmployeeID, m.Periodo, m.Bolsa,
           'MOVIMIENTO_EN_REVISION' AS MotivoCodigo,
           'Asiento vigente con EstadoRevision exacto Revision' AS Motivo,
           'OfficialV2PlanningLedgerReader: ReviewState == Revision' AS Regla,
           m.MovimientoID AS RelatedMovementID
    FROM MovementsCurrent AS m
    WHERE m.EstadoRevision COLLATE Latin1_General_100_BIN2 = N'Revision'
      AND DATALENGTH(m.EstadoRevision) = DATALENGTH(N'Revision')
    UNION ALL
    SELECT l.EmployeeID, l.Periodo, l.Tipo,
           'LEDGER_BAJA_CONFIANZA', 'Fila Ledger vigente con Confianza exacta Baja',
           'OfficialV2PlanningLedgerReader: current Ledger Confidence == Baja', NULL
    FROM LedgerCurrent AS l
    WHERE l.Confianza COLLATE Latin1_General_100_BIN2 = 'Baja'
      AND DATALENGTH(l.Confianza) = DATALENGTH('Baja')
    UNION ALL
    SELECT d.EmployeeID, d.Periodo, d.Tipo,
           'LEDGER_IDENTIDAD_DUPLICADA', CONCAT('Más de una identidad vínculo/earning period para periodo y bolsa; filas=', d.FilasLedger, ', identidades=', d.Identidades),
           'OfficialV2PlanningLedgerReader: Group(EmployeeID, Period, BagType), IdentityKey distintos', NULL
    FROM LedgerIdentityDuplicates AS d
    UNION ALL
    SELECT e.EmployeeID, NULL, NULL,
           'VINCULO_LABORAL_INVALIDO', e.Motivo, e.Regla, NULL
    FROM LinkErrors AS e
    UNION ALL
    SELECT f.EmployeeID, f.Periodo, f.Bolsa,
           'MOVIMIENTO_IDENTIDAD_NO_RESUELTA', f.Motivo,
           'OfficialV2PlanningLedgerReader: movimiento requiere vínculo/período inequívoco', f.MovimientoID
    FROM MovementIdentityFailures AS f
    WHERE f.Motivo IS NOT NULL
    UNION ALL
    SELECT e.EmployeeID, e.Periodo, NULL,
           'EARNING_PERIOD_MULTIPLE', CONCAT('Un mismo empleado/vínculo/período proyecta ', e.CantidadEarningPeriod, ' EarningPeriodId distintos'),
           'OfficialV2PlanningLedgerReader: periodEntries distinct EarningPeriodId > 1', NULL
    FROM MultipleEarningPeriod AS e
    UNION ALL
    SELECT c.EmployeeID, c.Periodo, c.Bolsa,
           'COLISION_CLAVE_PROYECCION', CONCAT('La clave LedgerFinal empleado/período/tipo colisiona entre vínculos: ', c.Vinculos),
           'OfficialV2PlanningLedgerReader: projectedForEmployee Group(Period, BagType) con vínculos distintos; candidato T-SQL', NULL
    FROM ProjectionIdentityCollision AS c
    UNION ALL
    SELECT n.EmployeeID, NULL, NULL,
           'SIN_EVIDENCIA_V2_NI_C4', 'No hay movimientos vigentes ni filas LedgerFinal vigentes para el empleado',
           'OfficialV2PlanningLedgerReader: evidence.Count == 0 sin movimientos', NULL
    FROM NoMovementNoLedgerEvidence AS n
    UNION ALL
    SELECT l.EmployeeID, l.Periodo, l.Tipo,
           'EVIDENCIA_C4_FUERA_VINCULO_VIGENTE', 'Con reingresos, C4 contiene saldo distinto de cero fuera del vínculo vigente y se perdería al filtrar evidencia',
           'OfficialV2PlanningLedgerReader: evidenceLinks.Count > 1 y currentOnly.Count != evidence.Count y saldo != 0', NULL
    FROM CurrentLinkEvidenceLoss AS l
),
MovementTotals AS
(
    SELECT m.EmployeeID, m.Periodo, m.Bolsa,
           SUM(m.Dias) AS NetoMovimientosVigentes,
           STRING_AGG(CONVERT(varchar(max), m.MovimientoID), ',') AS MovimientoIDs
    FROM MovementsCurrent AS m
    GROUP BY m.EmployeeID, m.Periodo, m.Bolsa
),
Conciliation AS
(
    SELECT c.EmployeeID, c.Periodo,
           COUNT(*) AS FilasConciliacion,
           STRING_AGG(CONVERT(varchar(max), CONCAT(c.Concepto, '=', c.Estado,
               CASE WHEN c.Delta IS NULL THEN '' ELSE CONCAT(' delta=', CONVERT(varchar(40), c.Delta)) END,
               CASE WHEN c.Detalle IS NULL THEN '' ELSE CONCAT(' detalle=', c.Detalle) END)), ' | ') AS EstadoConciliacion
    FROM dbo.Vacaciones_Conciliacion AS c
    INNER JOIN Universe AS u ON u.EmployeeID = c.EmployeeID
    GROUP BY c.EmployeeID, c.Periodo
)
SELECT rc.RunID, rc.TriggerType, rc.RunStatus, rc.StartedAtUtc, rc.FechaReferenciaPeru,
       rc.Fetched, rc.Inserted, rc.Updated, rc.Failed, rc.ErrorMessage AS RunDetail,
       u.EmployeeID, u.FullName, u.CompanyID, u.Status,
       COALESCE(br.Periodo, l.Periodo, mt.Periodo) AS PeriodoVacacional,
       COALESCE(br.Bolsa, l.Tipo, mt.Bolsa) AS Bolsa,
       br.MotivoCodigo, br.Motivo AS MotivoExacto,
       br.Regla AS ReglaValidacion, br.RelatedMovementID,
       related.SourceSystem AS OrigenMovimientoRelacionado,
       related.SourceRecordKey AS ClaveOrigenMovimiento,
       related.Confianza AS ConfianzaMovimiento,
       related.EstadoRevision AS EstadoRevisionMovimiento,
       related.Fecha AS FechaMovimientoRelacionado,
       related.Dias AS DiasMovimientoRelacionado,
       CASE
         WHEN related.EstadoRevision COLLATE Latin1_General_100_BIN2 = N'Revision'
              AND DATALENGTH(related.EstadoRevision) = DATALENGTH(N'Revision')
              AND related.SourceSystem COLLATE Latin1_General_100_BIN2 = 'Opening'
              AND DATALENGTH(related.SourceSystem) = DATALENGTH('Opening')
              AND related.Confianza COLLATE Latin1_General_100_CI_AS = 'Baja'
           THEN 'Revisión heredada de apertura: VacationOpeningReviewPolicy.IsInheritedOpeningReview la describe como histórica; verificar que el bloqueo global del lector sea intencional.'
         WHEN related.EstadoRevision COLLATE Latin1_General_100_BIN2 = N'Revision'
              AND DATALENGTH(related.EstadoRevision) = DATALENGTH(N'Revision')
           THEN 'Revisión concreta del movimiento: el lector la bloquea globalmente para el empleado.'
       END AS EvaluacionMovimientoEnRevision,
       l.LedgerID, l.InicioPeriodo, l.FinPeriodo, l.MaximoGoce,
       l.Ganadas, l.Tomadas, l.Compensadas, l.Adelantadas, l.Vencidas,
       l.Truncas, l.Acumuladas, l.SaldoPendiente AS SaldoLedger,
       l.ReservasAprobadas, l.Suspense, l.Confianza AS ConfianzaLedger,
       l.VinculoLaboralId AS VinculoLedger, l.EarningPeriodId AS EarningPeriodLedger,
       mt.NetoMovimientosVigentes,
       CASE WHEN l.SaldoPendiente IS NULL OR mt.NetoMovimientosVigentes IS NULL THEN NULL
            ELSE l.SaldoPendiente - mt.NetoMovimientosVigentes END AS DiferenciaLedgerMenosNetoMovimientos,
       u.SaldoActualBuk AS SaldoBukTotal,
       u.SaldoLegalesBuk AS SaldoBukLegales,
       u.SaldoLegalesVencidasBuk AS SaldoBukVencidas,
       u.SaldosBukSyncAt AS FechaSaldoBuk,
       c.FilasConciliacion, c.EstadoConciliacion,
       mt.MovimientoIDs,
       CASE WHEN mt.NetoMovimientosVigentes IS NOT NULL THEN
          'La diferencia Ledger-movimientos es indicativa: comparar por vínculo/período/bolsa y aplicar normalización, clasificación de apertura, reversos y reservas del motor C#.'
       END AS NotaComparacion
FROM BlockReasons AS br
INNER JOIN Universe AS u ON u.EmployeeID = br.EmployeeID
CROSS JOIN RunContext AS rc
LEFT JOIN LedgerCurrent AS l
  ON l.EmployeeID = br.EmployeeID
 AND (br.Periodo IS NULL OR l.Periodo = br.Periodo)
 AND (br.Bolsa IS NULL OR l.Tipo = br.Bolsa)
LEFT JOIN MovementsCurrent AS related ON related.MovimientoID = br.RelatedMovementID
LEFT JOIN MovementTotals AS mt
  ON mt.EmployeeID = br.EmployeeID
 AND (COALESCE(br.Periodo, l.Periodo) IS NULL OR mt.Periodo = COALESCE(br.Periodo, l.Periodo))
 AND (COALESCE(br.Bolsa, l.Tipo) IS NULL OR mt.Bolsa = COALESCE(br.Bolsa, l.Tipo))
LEFT JOIN Conciliation AS c
  ON c.EmployeeID = br.EmployeeID
 AND (COALESCE(br.Periodo, l.Periodo) IS NULL OR c.Periodo = COALESCE(br.Periodo, l.Periodo))
ORDER BY u.EmployeeID, PeriodoVacacional, Bolsa, br.MotivoCodigo;


/* 2. Entradas exactas al resolver C# de vínculo/período para los EmployeeID del primer resultado.
      Esta salida permite auditar movimientos con vínculo o EarningPeriod faltantes/ambiguos. */
;WITH
RunContext AS
(
    SELECT CONVERT(date, DATEADD(hour, -5, ir.StartedAt)) AS FechaReferenciaPeru
    FROM dbo.IntegrationRuns AS ir
    WHERE ir.RunID = 143 AND ir.EndpointID = 5
),
Universe AS
(
    SELECT e.EmployeeID, e.FullName, e.HireDate, e.FechaCese
    FROM dbo.Empleados AS e
    WHERE e.CompanyID = 2 AND e.Status = 'activo'
),
LinkRows AS
(
    SELECT ep.EmployeeID, ep.PeriodoID, ep.HireDateAnterior AS FechaIngreso,
           ep.FechaCese, ep.VinculoLaboralId,
           CONCAT('BUK:', ep.EmployeeID, ':', CONVERT(char(10), ep.HireDateAnterior, 23)) AS VinculoEsperado
    FROM dbo.EmpleadoPeriodos AS ep
    INNER JOIN Universe AS u ON u.EmployeeID = ep.EmployeeID
    WHERE ep.HireDateAnterior IS NOT NULL
    UNION ALL
    SELECT u.EmployeeID, NULL, u.HireDate, u.FechaCese, NULL,
           CONCAT('BUK:', u.EmployeeID, ':', CONVERT(char(10), u.HireDate, 23))
    FROM Universe AS u WHERE u.HireDate IS NOT NULL
),
CurrentMovements AS
(
    SELECT m.MovimientoID, m.EmployeeID, u.FullName, m.TipoMovimiento, m.Bolsa,
           m.Periodo, m.Fecha, m.Dias, m.ReferenciaTipo, m.ReferenciaID,
           m.VinculoLaboralId, m.EarningPeriodId, m.ReversalOfMovementId,
           m.SourceSystem, m.SourceRecordKey, m.OpeningRunId, m.Confianza,
           m.EstadoRevision, m.EsAcumulada,
           CASE WHEN NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NULL THEN 1 ELSE 0 END AS FaltaVinculo,
           CASE WHEN NULLIF(LTRIM(RTRIM(m.EarningPeriodId)), '') IS NULL THEN 1 ELSE 0 END AS FaltaEarningPeriod,
           CASE WHEN NULLIF(LTRIM(RTRIM(m.Periodo)), '') IS NULL THEN 1 ELSE 0 END AS FaltaPeriodo
    FROM dbo.Vacaciones_Movimientos AS m
    INNER JOIN Universe AS u ON u.EmployeeID = m.EmployeeID
    WHERE m.Estado = 'Vigente'
)
SELECT m.EmployeeID, m.FullName, m.MovimientoID, m.TipoMovimiento, m.Bolsa,
       m.Periodo, m.Fecha, m.Dias, m.ReferenciaTipo, m.ReferenciaID,
       m.VinculoLaboralId, m.EarningPeriodId, m.ReversalOfMovementId,
       m.SourceSystem, m.SourceRecordKey, m.OpeningRunId, m.Confianza, m.EstadoRevision,
       m.FaltaVinculo, m.FaltaEarningPeriod, m.FaltaPeriodo,
       l.PeriodoID, l.FechaIngreso, l.FechaCese, l.VinculoLaboralId AS VinculoEmpleadoPeriodo,
       l.VinculoEsperado, pi.PeriodIndex AS IndicePeriodoDesdeEtiqueta,
       ps.PeriodStart AS InicioPeriodoCalculado,
       CASE WHEN pi.PeriodIndex BETWEEN 1 AND mx.MaxGeneratedIndex
                  AND LTRIM(RTRIM(m.Periodo)) COLLATE Latin1_General_100_CI_AS =
                      CONCAT(YEAR(ps.PeriodStart), '-', YEAR(ps.PeriodStart) + 1) COLLATE Latin1_General_100_CI_AS
                  AND (l.FechaCese IS NULL OR ps.PeriodStart <= l.FechaCese)
                  AND (NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NULL
                       OR l.VinculoEsperado COLLATE Latin1_General_100_CI_AS = m.VinculoLaboralId COLLATE Latin1_General_100_CI_AS)
            THEN 1 ELSE 0 END AS VinculoCandidatoParaPeriodo,
       CASE
         WHEN l.PeriodoID IS NOT NULL AND NULLIF(LTRIM(RTRIM(l.VinculoLaboralId)), '') IS NOT NULL
              AND l.VinculoLaboralId COLLATE Latin1_General_100_CI_AS <> l.VinculoEsperado COLLATE Latin1_General_100_CI_AS
           THEN 'CLAVE_VINCULO_NO_CANONICA'
         WHEN m.Periodo IS NULL AND m.TipoMovimiento = 'Goce'
           THEN 'REVISAR_ASIGNACIONES_EFECTIVAS: vínculo recuperable solo con asignaciones completas y un único vínculo'
         WHEN m.Periodo IS NULL AND m.TipoMovimiento IN ('Compensacion','Compensadas')
           THEN 'SUSPENSE_COMPENSACION: el lector no exige vínculo/período para esta compensación'
         WHEN m.Periodo IS NULL THEN 'PERIODO_AUSENTE: causa de bloqueo salvo compensación suspense o Goce resoluble por asignaciones'
         WHEN NULLIF(LTRIM(RTRIM(m.VinculoLaboralId)), '') IS NOT NULL
              AND NULLIF(LTRIM(RTRIM(m.EarningPeriodId)), '') IS NOT NULL
           THEN 'IDENTIDAD_COMPLETA: el lector omite la resolución por vínculo de este asiento'
         ELSE 'EVALUAR_VacationPeriodResolver_Generate: período anual por aniversario, dos períodos futuros, baja con inicio de período <= FechaCese'
       END AS EvaluacionReglaCSharp
FROM CurrentMovements AS m
LEFT JOIN LinkRows AS l ON l.EmployeeID = m.EmployeeID
OUTER APPLY
(
    SELECT TRY_CONVERT(int, LEFT(LTRIM(RTRIM(m.Periodo)), 4)) - YEAR(l.FechaIngreso) + 1 AS PeriodIndex
) AS pi
OUTER APPLY
(
    SELECT DATEADD(year, pi.PeriodIndex - 1, l.FechaIngreso) AS PeriodStart
) AS ps
OUTER APPLY
(
    SELECT CASE
             WHEN (SELECT FechaReferenciaPeru FROM RunContext) < l.FechaIngreso THEN 3
             WHEN DATEADD(year, DATEDIFF(year, l.FechaIngreso, (SELECT FechaReferenciaPeru FROM RunContext)), l.FechaIngreso)
                  > (SELECT FechaReferenciaPeru FROM RunContext)
               THEN DATEDIFF(year, l.FechaIngreso, (SELECT FechaReferenciaPeru FROM RunContext)) + 2
             ELSE DATEDIFF(year, l.FechaIngreso, (SELECT FechaReferenciaPeru FROM RunContext)) + 3
           END AS MaxGeneratedIndex
) AS mx
ORDER BY m.EmployeeID, m.Periodo, m.Bolsa, m.MovimientoID, l.FechaIngreso;


/* 3. Asignaciones activas y efectivas por reversos. IdentidadCompleta replica el predicado C#.
      Se incluyen reservas/solicitudes aprobadas aparte: no son asientos y no originan BlockedEmployees,
      pero ayudan a explicar diferencia entre SaldoPendiente, disponible y Buk. */
;WITH
Universe AS
(
    SELECT e.EmployeeID, e.FullName, e.SaldoActualBuk, e.SaldoLegalesBuk,
           e.SaldoLegalesVencidasBuk, e.SaldosBukSyncAt
    FROM dbo.Empleados AS e
    WHERE e.CompanyID = 2 AND e.Status COLLATE Latin1_General_100_BIN2 = 'activo'
),
CurrentMovements AS
(
    SELECT m.MovimientoID, m.EmployeeID, m.TipoMovimiento, m.Bolsa, m.Periodo,
           m.Fecha, m.Dias, m.ReferenciaTipo, m.ReferenciaID,
           m.VinculoLaboralId, m.EarningPeriodId, m.ReversalOfMovementId,
           m.Confianza, m.EstadoRevision
    FROM dbo.Vacaciones_Movimientos AS m
    INNER JOIN Universe AS u ON u.EmployeeID = m.EmployeeID
    WHERE m.Estado = 'Vigente'
),
AssignmentBase AS
(
    SELECT a.AsignacionID, a.VacationID, a.MovimientoID, a.Bolsa, a.Periodo,
           a.Dias, a.VinculoLaboralId, a.EarningPeriodId,
           m.EmployeeID, m.TipoMovimiento, m.Dias AS DiasMovimiento,
           m.Fecha, m.ReferenciaTipo, m.ReferenciaID, m.VinculoLaboralId AS VinculoMovimiento,
           m.EarningPeriodId AS EarningPeriodMovimiento
    FROM dbo.Solicitud_Asignaciones AS a
    INNER JOIN CurrentMovements AS m ON m.MovimientoID = a.MovimientoID
),
ReversalTotals AS
(
    SELECT m.ReversalOfMovementId AS MovimientoID, SUM(ABS(m.Dias)) AS DiasRevertidos
    FROM dbo.Vacaciones_Movimientos AS m
    WHERE m.Estado = 'Vigente' AND m.ReversalOfMovementId IS NOT NULL
    GROUP BY m.ReversalOfMovementId
),
AssignmentWindow AS
(
    SELECT a.*, COALESCE(r.DiasRevertidos, 0) AS DiasRevertidos,
           COALESCE(SUM(a.Dias) OVER
             (PARTITION BY a.MovimientoID ORDER BY a.AsignacionID
              ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS DiasPreviosAsignados
    FROM AssignmentBase AS a
    LEFT JOIN ReversalTotals AS r ON r.MovimientoID = a.MovimientoID
),
EffectiveAssignments AS
(
    SELECT w.*,
           CASE
             WHEN ABS(w.DiasMovimiento) - CASE WHEN w.DiasRevertidos > ABS(w.DiasMovimiento)
                                               THEN ABS(w.DiasMovimiento) ELSE w.DiasRevertidos END <= 0.00005
               THEN CONVERT(decimal(18,4), 0)
             WHEN w.DiasRevertidos > w.DiasPreviosAsignados
               THEN w.Dias - CASE WHEN w.Dias < w.DiasRevertidos - w.DiasPreviosAsignados
                                  THEN w.Dias ELSE w.DiasRevertidos - w.DiasPreviosAsignados END
             ELSE w.Dias
           END AS DiasEfectivos,
           CASE WHEN NULLIF(LTRIM(RTRIM(w.VinculoLaboralId)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(w.EarningPeriodId)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(w.Periodo)), '') IS NOT NULL
                THEN 1 ELSE 0 END AS IdentidadCompleta
    FROM AssignmentWindow AS w
)
SELECT u.EmployeeID, u.FullName,
       a.VacationID, a.MovimientoID, a.TipoMovimiento,
       a.Bolsa, a.Periodo, a.Dias AS DiasAsignacionOriginal,
       a.DiasRevertidos, a.DiasEfectivos, a.Fecha,
       a.ReferenciaTipo, a.ReferenciaID,
       a.VinculoLaboralId, a.EarningPeriodId, a.IdentidadCompleta,
       a.VinculoMovimiento, a.EarningPeriodMovimiento,
       req.Status AS EstadoSolicitud, req.StartDate, req.EndDate,
       req.CalendarDays, req.RequiereAuditoria, req.EstadoMapeo,
       u.SaldoActualBuk, u.SaldoLegalesBuk, u.SaldoLegalesVencidasBuk, u.SaldosBukSyncAt,
       l.SaldoPendiente AS SaldoLedger, l.ReservasAprobadas, l.Suspense
FROM EffectiveAssignments AS a
INNER JOIN Universe AS u ON u.EmployeeID = a.EmployeeID
LEFT JOIN dbo.Solicitudes_Vacaciones AS req ON req.VacationID = a.VacationID
LEFT JOIN dbo.Vacaciones_LedgerFinal AS l
  ON l.EmployeeID = a.EmployeeID AND l.Periodo = a.Periodo AND l.Tipo = a.Bolsa AND l.EsVigente = 1
ORDER BY a.EmployeeID, a.Periodo, a.Bolsa, a.MovimientoID, a.AsignacionID;
