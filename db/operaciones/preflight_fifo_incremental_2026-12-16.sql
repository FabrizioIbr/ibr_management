/*
  FIFO incremental posterior al corte 14/12/2026. Diagnostico exclusivamente de lectura.
  CreadoEl es datetime2 sin zona: se compara como valor almacenado; no convertir UTC/Lima.
  El respaldo Backup_Corte20261214_* se tomo antes de aplicar el corte y NO es la referencia
  conciliada. La referencia posterior es el lote validado Corte20261214 en las tablas Temp.
*/
SET NOCOUNT ON;

DECLARE @BusquedaDesde datetime2(7) = '2026-12-14T00:00:00';
DECLARE @BusquedaHasta datetime2(7) = '2026-12-17T00:00:00';

IF OBJECT_ID(N'dbo.Remapeo_Lotes', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Vacaciones_Movimientos_Temp', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Solicitud_Asignaciones_Temp', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Vacaciones_LedgerFinal_Temp', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Backup_Corte20261214_Manifest', N'U') IS NULL
    THROW 51230, 'Falta evidencia del lote validado del corte 14/12; no usar Backup como sustituto.', 1;

/* Reloj almacenado y procedencia de las dos fotografias. Los valores se muestran sin zona. */
SELECT DB_NAME() AS BaseConsultada,
       @BusquedaDesde AS BusquedaCreadoElDesde,
       @BusquedaHasta AS BusquedaCreadoElHastaExclusivo,
       N'datetime2 sin zona; ventana amplia por valor almacenado, sin conversion UTC/Lima' AS ConvencionTemporal;

SELECT Tabla, Filas, RespaldadoEl,
       N'Respaldo previo a la aplicacion del corte; solo evidencia pre-corte' AS UsoPermitido
FROM dbo.Backup_Corte20261214_Manifest
WHERE Tabla IN (N'Backup_Corte20261214_Vacaciones_Movimientos',
                N'Backup_Corte20261214_Solicitud_Asignaciones',
                N'Backup_Corte20261214_Vacaciones_LedgerFinal')
ORDER BY Tabla;

SELECT MIN(manifest.RespaldadoEl) AS RespaldoMasTemprano,
       MIN(m.CreadoEl) AS PrimerMovimientoPublicadoPorCorte,
       MAX(m.CreadoEl) AS UltimoMovimientoPublicadoPorCorte,
       CASE WHEN MIN(manifest.RespaldadoEl) < MIN(m.CreadoEl)
            THEN N'RESPALDO PREVIO AL CORTE: no usar como foto conciliada posterior'
            ELSE N'ORDEN TEMPORAL NO CONFIRMADO: revisar la evidencia del corte'
       END AS ValidacionReferencia
FROM dbo.Backup_Corte20261214_Manifest manifest
CROSS JOIN dbo.Vacaciones_Movimientos m
WHERE manifest.Tabla = N'Backup_Corte20261214_Vacaciones_Movimientos'
  AND m.CreadoPor = N'Corte definitivo vacaciones 2026-12-14'
  AND m.Estado = 'Vigente'
  AND m.PostingKey LIKE N'Corte20261214:%';

SELECT Alcance, Politica, Estado, COUNT_BIG(*) AS Lotes,
       MIN(IniciadoEl) AS PrimerInicioRegistrado,
       MAX(CerradoEl) AS UltimoCierreRegistrado
FROM dbo.Remapeo_Lotes
WHERE Alcance = N'Corte20261214'
GROUP BY Alcance, Politica, Estado
ORDER BY Estado, Politica;

/* Selecciona la fotografia validada posterior al corte, un lote por colaborador. */
;WITH Lotes AS
(
    SELECT r.EmployeeID, r.LoteID, r.CerradoEl,
           ROW_NUMBER() OVER
             (PARTITION BY r.EmployeeID ORDER BY r.CerradoEl DESC, r.LoteID DESC) AS rn
    FROM dbo.Remapeo_Lotes r
    WHERE r.Alcance = N'Corte20261214'
      AND r.Estado = 'Validado'
      AND r.Politica = 'False'
      AND r.CerradoEl IS NOT NULL
)
SELECT EmployeeID, LoteID, CerradoEl
INTO #CorteLotes
FROM Lotes
WHERE rn = 1;

IF NOT EXISTS (SELECT 1 FROM #CorteLotes)
    THROW 51231, 'No existe lote validado posterior al corte 14/12.', 1;

DECLARE @CorteFinRegistro datetime2(7);
SELECT @CorteFinRegistro = MAX(CerradoEl) FROM #CorteLotes;

SELECT COUNT_BIG(*) AS ColaboradoresEnFotografia,
       MIN(CerradoEl) AS PrimerCierre,
       MAX(CerradoEl) AS UltimoCierre,
       DATEDIFF(SECOND, MIN(CerradoEl), MAX(CerradoEl)) AS DiferenciaCierreSegundos
FROM #CorteLotes;

SELECT COUNT_BIG(*) AS MovimientosFotoPosterior,
       COUNT(DISTINCT m.EmployeeID) AS ColaboradoresConMovimiento,
       MIN(m.CreatedAt) AS PrimerCreatedAtFoto,
       MAX(m.CreatedAt) AS UltimoCreatedAtFoto
FROM dbo.Vacaciones_Movimientos_Temp m
JOIN #CorteLotes l ON l.LoteID = m.LoteID
WHERE m.EstadoTemp = 'Revisado'
  AND m.PostingKey LIKE N'Corte20261214:Snapshot:%';

SELECT @CorteFinRegistro AS CorteConciliadoCerradoEl,
       N'Comparacion por datetime2 almacenado; sin conversion de zona' AS Convencion;

/* Movimientos y asignaciones generados en la ventana amplia, incluidos reversos y reemplazos.
   La hora se conserva literalmente como fue almacenada. */
SELECT m.MovimientoID, m.EmployeeID, m.TipoMovimiento, m.Dias,
       m.ReferenciaTipo, m.ReferenciaID AS VacationID, m.Bolsa, m.Periodo,
       m.VinculoLaboralId, m.EarningPeriodId, m.Fecha, m.CreadoPor, m.CreadoEl,
       m.PostingKey, m.ReversalOfMovementId, m.MovimientoAnteriorID,
       a.AsignacionID, a.Bolsa AS BolsaAsignada, a.Periodo AS PeriodoAsignado,
       a.Dias AS DiasAsignados, a.VinculoLaboralId AS VinculoAsignado,
       a.EarningPeriodId AS EarningPeriodAsignado,
       r.MovimientoID AS ReversoID, r.Dias AS DiasReverso,
       r.CreadoPor AS ReversoCreadoPor, r.CreadoEl AS ReversoCreadoEl,
       r.PostingKey AS ReversalPostingKey
FROM dbo.Vacaciones_Movimientos m
LEFT JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID = m.MovimientoID
LEFT JOIN dbo.Vacaciones_Movimientos r
  ON r.ReversalOfMovementId = m.MovimientoID AND r.Estado = 'Vigente'
WHERE (m.CreadoPor = 'BukLedger'
       AND m.CreadoEl >= @BusquedaDesde AND m.CreadoEl < @BusquedaHasta)
   OR (r.CreadoPor = 'BukLedger'
       AND r.CreadoEl >= @BusquedaDesde AND r.CreadoEl < @BusquedaHasta)
ORDER BY m.EmployeeID, m.ReferenciaID, m.MovimientoID, a.AsignacionID;

/* Construye asignaciones efectivas del lote de corte. El reverso parcial consume primero las
   asignaciones mas antiguas, igual que VacationEffectiveAssignments. */
;WITH ReversosCorte AS
(
    SELECT reversal.LoteID, original.TempMovimientoID,
           SUM(ABS(reversal.Dias)) AS DiasRevertidos
    FROM dbo.Vacaciones_Movimientos_Temp reversal
    JOIN #CorteLotes l ON l.LoteID = reversal.LoteID
    JOIN dbo.Vacaciones_Movimientos_Temp original
      ON original.LoteID = reversal.LoteID
     AND original.MovimientoOficialID = reversal.ReversalOfMovementId
    WHERE reversal.EstadoTemp = 'Revisado'
      AND reversal.ReversalOfMovementId IS NOT NULL
    GROUP BY reversal.LoteID, original.TempMovimientoID
), AsignacionesCorte AS
(
    SELECT a.LoteID, m.EmployeeID, a.VacationID, a.TempMovimientoID,
           a.Bolsa, a.Periodo, a.Dias, a.VinculoLaboralId, a.EarningPeriodId,
           m.Dias AS DiasMovimiento,
           ISNULL(r.DiasRevertidos, 0) AS DiasRevertidos,
           ISNULL(SUM(a.Dias) OVER
             (PARTITION BY a.LoteID, a.TempMovimientoID
              ORDER BY a.TempAsignacionID ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS DiasPrevios
    FROM dbo.Solicitud_Asignaciones_Temp a
    JOIN #CorteLotes l ON l.LoteID = a.LoteID
    JOIN dbo.Vacaciones_Movimientos_Temp m
      ON m.LoteID = a.LoteID AND m.TempMovimientoID = a.TempMovimientoID
    LEFT JOIN ReversosCorte r
      ON r.LoteID = a.LoteID AND r.TempMovimientoID = a.TempMovimientoID
    WHERE a.EstadoTemp = 'Revisado'
      AND m.EstadoTemp = 'Revisado'
      AND m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.ReferenciaID IS NOT NULL
      AND m.ReversalOfMovementId IS NULL
      AND m.Dias < 0
)
SELECT LoteID, EmployeeID, VacationID, TempMovimientoID, Bolsa, Periodo,
       VinculoLaboralId, EarningPeriodId,
       CASE
         WHEN DiasRevertidos >= ABS(DiasMovimiento) THEN 0
         WHEN DiasRevertidos <= DiasPrevios THEN Dias
         WHEN DiasRevertidos >= DiasPrevios + Dias THEN 0
         ELSE DiasPrevios + Dias - DiasRevertidos
       END AS DiasEfectivos
INTO #AsignacionesCorteEfectivas
FROM AsignacionesCorte;

/* Asignaciones efectivas actuales: mismo tratamiento de reversos totales/parciales. */
;WITH ReversosActuales AS
(
    SELECT r.ReversalOfMovementId AS MovimientoID,
           SUM(ABS(r.Dias)) AS DiasRevertidos
    FROM dbo.Vacaciones_Movimientos r
    WHERE r.Estado = 'Vigente' AND r.ReversalOfMovementId IS NOT NULL
    GROUP BY r.ReversalOfMovementId
), AsignacionesActuales AS
(
    SELECT m.EmployeeID, a.VacationID, a.MovimientoID, a.Bolsa, a.Periodo,
           a.Dias, a.VinculoLaboralId, a.EarningPeriodId,
           m.Dias AS DiasMovimiento, m.Estado, m.ReversalOfMovementId,
           ISNULL(r.DiasRevertidos, 0) AS DiasRevertidos,
           ISNULL(SUM(a.Dias) OVER
             (PARTITION BY a.MovimientoID
              ORDER BY a.AsignacionID ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS DiasPrevios
    FROM dbo.Solicitud_Asignaciones a
    JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
    LEFT JOIN ReversosActuales r ON r.MovimientoID = a.MovimientoID
    WHERE m.Estado = 'Vigente'
      AND m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Dias < 0
      AND m.ReversalOfMovementId IS NULL
)
SELECT EmployeeID, VacationID, MovimientoID, Bolsa, Periodo,
       VinculoLaboralId, EarningPeriodId,
       CASE
         WHEN DiasRevertidos >= ABS(DiasMovimiento) THEN 0
         WHEN DiasRevertidos <= DiasPrevios THEN Dias
         WHEN DiasRevertidos >= DiasPrevios + Dias THEN 0
         ELSE DiasPrevios + Dias - DiasRevertidos
       END AS DiasEfectivos
INTO #AsignacionesActualesEfectivas
FROM AsignacionesActuales;

/* Delta por solicitud y dimensiones contables. Incluye vínculo, periodo devengado y bolsa;
   así detecta reatribuciones que no causaron saldo negativo visible. */
;WITH Corte AS
(
    SELECT EmployeeID, VacationID, Bolsa, Periodo, VinculoLaboralId, EarningPeriodId,
           SUM(DiasEfectivos) AS DiasCorte
    FROM #AsignacionesCorteEfectivas
    WHERE DiasEfectivos > 0.00005
    GROUP BY EmployeeID, VacationID, Bolsa, Periodo, VinculoLaboralId, EarningPeriodId
), Actual AS
(
    SELECT EmployeeID, VacationID, Bolsa, Periodo, VinculoLaboralId, EarningPeriodId,
           SUM(DiasEfectivos) AS DiasActuales
    FROM #AsignacionesActualesEfectivas
    WHERE DiasEfectivos > 0.00005
    GROUP BY EmployeeID, VacationID, Bolsa, Periodo, VinculoLaboralId, EarningPeriodId
), Delta AS
(
    SELECT COALESCE(c.EmployeeID, a.EmployeeID) AS EmployeeID,
           COALESCE(c.VacationID, a.VacationID) AS VacationID,
           c.Bolsa AS BolsaCorte, c.Periodo AS PeriodoCorte,
           c.VinculoLaboralId AS VinculoCorte, c.EarningPeriodId AS EarningPeriodCorte,
           ISNULL(c.DiasCorte, 0) AS DiasCorte,
           a.Bolsa AS BolsaActual, a.Periodo AS PeriodoActual,
           a.VinculoLaboralId AS VinculoActual, a.EarningPeriodId AS EarningPeriodActual,
           ISNULL(a.DiasActuales, 0) AS DiasActuales,
           ISNULL(a.DiasActuales, 0) - ISNULL(c.DiasCorte, 0) AS DeltaDias
    FROM Corte c
    FULL JOIN Actual a
      ON a.EmployeeID = c.EmployeeID AND a.VacationID = c.VacationID
     AND a.Bolsa = c.Bolsa
     AND ISNULL(a.Periodo, N'') = ISNULL(c.Periodo, N'')
     AND ISNULL(a.VinculoLaboralId, N'') = ISNULL(c.VinculoLaboralId, N'')
     AND ISNULL(a.EarningPeriodId, N'') = ISNULL(c.EarningPeriodId, N'')
)
SELECT * INTO #DeltasAsignacion FROM Delta;

;WITH Resumen AS
(
    SELECT EmployeeID, VacationID,
           SUM(DiasCorte) AS DiasCorte,
           SUM(DiasActuales) AS DiasActuales,
           SUM(CASE WHEN ABS(DeltaDias) > 0.00005 THEN 1 ELSE 0 END) AS DimensionesConCambio,
           SUM(CASE WHEN DeltaDias > 0 THEN DeltaDias ELSE 0 END) AS DiasIncorporados,
           SUM(CASE WHEN DeltaDias < 0 THEN -DeltaDias ELSE 0 END) AS DiasRetirados,
           MAX(ABS(DeltaDias)) AS MayorDeltaDimension
    FROM #DeltasAsignacion
    GROUP BY EmployeeID, VacationID
), Actividad AS
(
    SELECT EmployeeID, ReferenciaID AS VacationID,
           COUNT_BIG(*) AS MovimientosBukLedgerEnBusqueda,
           MIN(CreadoEl) AS PrimerCreadoEl,
           MAX(CreadoEl) AS UltimoCreadoEl,
           SUM(CASE WHEN ReversalOfMovementId IS NOT NULL THEN 1 ELSE 0 END) AS CantidadReversos,
           SUM(CASE WHEN TipoMovimiento = 'Goce' AND ReversalOfMovementId IS NULL AND Dias < 0 THEN 1 ELSE 0 END) AS CantidadGocesNegativos
    FROM dbo.Vacaciones_Movimientos
    WHERE ReferenciaTipo = 'Solicitud'
      AND ReferenciaID IS NOT NULL
      AND CreadoPor = 'BukLedger'
      AND CreadoEl > @CorteFinRegistro
      AND CreadoEl >= @BusquedaDesde AND CreadoEl < @BusquedaHasta
    GROUP BY EmployeeID, ReferenciaID
)
SELECT COALESCE(r.EmployeeID, a.EmployeeID) AS EmployeeID,
       COALESCE(r.VacationID, a.VacationID) AS VacationID,
       ISNULL(r.DiasCorte, 0) AS DiasEfectivosAlCorte,
       ISNULL(r.DiasActuales, 0) AS DiasEfectivosActuales,
       ISNULL(r.DiasIncorporados, 0) AS DiasNetoAgregado,
       ISNULL(r.DiasRetirados, 0) AS DiasNetoRetirado,
       ISNULL(r.DimensionesConCambio, 0) AS DimensionesConCambio,
       ISNULL(a.MovimientosBukLedgerEnBusqueda, 0) AS MovimientosBukLedgerEnBusqueda,
       a.PrimerCreadoEl, a.UltimoCreadoEl, a.CantidadReversos, a.CantidadGocesNegativos,
       CASE
         WHEN ISNULL(r.DiasCorte, 0) = 0 AND ISNULL(r.DiasActuales, 0) > 0 THEN N'SOLICITUD_NUEVA'
         WHEN ISNULL(r.DiasActuales, 0) > ISNULL(r.DiasCorte, 0)
              AND ISNULL(r.DimensionesConCambio, 0) > 0 THEN N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION'
         WHEN ISNULL(r.DiasActuales, 0) > ISNULL(r.DiasCorte, 0) THEN N'INCREMENTO'
         WHEN ISNULL(r.DiasActuales, 0) < ISNULL(r.DiasCorte, 0)
              AND ISNULL(r.DimensionesConCambio, 0) > 0 THEN N'REDUCCION_O_REVERSO'
         WHEN ISNULL(r.DiasActuales, 0) < ISNULL(r.DiasCorte, 0) THEN N'REVERSO_O_REDUCCION'
         WHEN ISNULL(r.DimensionesConCambio, 0) > 0 THEN N'REATRIBUCION_MISMO_TOTAL'
         WHEN ISNULL(a.MovimientosBukLedgerEnBusqueda, 0) > 0 THEN N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION'
         ELSE N'SIN_CAMBIO'
       END AS ClasificacionPreliminar
INTO #ClasificacionPreliminar
FROM Resumen r
FULL JOIN Actividad a ON a.EmployeeID = r.EmployeeID AND a.VacationID = r.VacationID
WHERE ISNULL(r.DimensionesConCambio, 0) > 0
   OR ISNULL(a.MovimientosBukLedgerEnBusqueda, 0) > 0
;

SELECT ClasificacionPreliminar,
       COUNT_BIG(*) AS Solicitudes,
       COUNT(DISTINCT EmployeeID) AS Colaboradores,
       SUM(DiasEfectivosActuales) AS DiasEfectivosActuales
FROM #ClasificacionPreliminar
GROUP BY ClasificacionPreliminar
ORDER BY ClasificacionPreliminar;

SELECT *
FROM #ClasificacionPreliminar
ORDER BY EmployeeID, VacationID;

/* Detalle de cada diferencia: original conciliado contra atribucion efectiva actual. */
SELECT EmployeeID, VacationID,
       BolsaCorte, PeriodoCorte, VinculoCorte, EarningPeriodCorte, DiasCorte,
       BolsaActual, PeriodoActual, VinculoActual, EarningPeriodActual, DiasActuales,
       DeltaDias
FROM #DeltasAsignacion
WHERE ABS(DeltaDias) > 0.00005
ORDER BY EmployeeID, VacationID, PeriodoCorte, PeriodoActual, BolsaCorte, BolsaActual;

/* Saldos por las dimensiones involucradas: foto posterior al corte y estado actual.
   El saldo despues de reparacion debe calcularse con el delta aprobado y reproyectarse
   mediante el proyector oficial; este reporte no simula ni modifica LedgerFinal. */
;WITH Dimensiones AS
(
    SELECT DISTINCT EmployeeID, VinculoCorte AS VinculoLaboralId,
           EarningPeriodCorte AS EarningPeriodId, PeriodoCorte AS Periodo, BolsaCorte AS Bolsa
    FROM #DeltasAsignacion WHERE ABS(DeltaDias) > 0.00005
    UNION
    SELECT DISTINCT EmployeeID, VinculoActual, EarningPeriodActual, PeriodoActual, BolsaActual
    FROM #DeltasAsignacion WHERE ABS(DeltaDias) > 0.00005
)
SELECT d.EmployeeID, d.VinculoLaboralId, d.EarningPeriodId, d.Periodo, d.Bolsa,
       cut.SaldoPendiente AS SaldoEnCorteConciliado,
       actualLedger.SaldoPendiente AS SaldoLedgerActual,
       cut.ReservasAprobadas AS ReservasEnCorte,
       actualLedger.ReservasAprobadas AS ReservasActuales,
       cut.Truncas AS TruncasEnCorte,
       actualLedger.Truncas AS TruncasActuales
FROM Dimensiones d
LEFT JOIN #CorteLotes l ON l.EmployeeID = d.EmployeeID
LEFT JOIN dbo.Vacaciones_LedgerFinal_Temp cut
  ON cut.LoteID = l.LoteID AND cut.EmployeeID = d.EmployeeID
 AND cut.VinculoLaboralId = d.VinculoLaboralId
 AND ISNULL(cut.EarningPeriodId, N'') = ISNULL(d.EarningPeriodId, N'')
 AND cut.Periodo = d.Periodo AND cut.Tipo = d.Bolsa AND cut.EstadoTemp = 'Revisado'
LEFT JOIN dbo.Vacaciones_LedgerFinal actualLedger
  ON actualLedger.EmployeeID = d.EmployeeID
 AND actualLedger.VinculoLaboralId = d.VinculoLaboralId
 AND ISNULL(actualLedger.EarningPeriodId, N'') = ISNULL(d.EarningPeriodId, N'')
 AND actualLedger.Periodo = d.Periodo AND actualLedger.Tipo = d.Bolsa AND actualLedger.EsVigente = 1
ORDER BY d.EmployeeID, d.VinculoLaboralId, d.Periodo, d.Bolsa;

/* Foto completa de saldos por periodo para la poblacion con actividad/diferencias.
   Incluye filas sin delta de atribucion (por ejemplo, truncas vigentes del colaborador). */
;WITH EmpleadosAlcance AS
(
    SELECT DISTINCT EmployeeID FROM #ClasificacionPreliminar
), SaldoCorte AS
(
    SELECT l.EmployeeID, l.VinculoLaboralId, l.EarningPeriodId, l.Periodo, l.Tipo,
           l.Ganadas, l.Tomadas, l.Compensadas, l.Adelantadas, l.Vencidas, l.Truncas,
           l.SaldoPendiente, l.ReservasAprobadas, l.Suspense
    FROM dbo.Vacaciones_LedgerFinal_Temp l
    JOIN #CorteLotes lot ON lot.LoteID = l.LoteID AND lot.EmployeeID = l.EmployeeID
    JOIN EmpleadosAlcance e ON e.EmployeeID = l.EmployeeID
    WHERE l.EstadoTemp = 'Revisado'
), SaldoActual AS
(
    SELECT l.EmployeeID, l.VinculoLaboralId, l.EarningPeriodId, l.Periodo, l.Tipo,
           l.Ganadas, l.Tomadas, l.Compensadas, l.Adelantadas, l.Vencidas, l.Truncas,
           l.SaldoPendiente, l.ReservasAprobadas, l.Suspense
    FROM dbo.Vacaciones_LedgerFinal l
    JOIN EmpleadosAlcance e ON e.EmployeeID = l.EmployeeID
    WHERE l.EsVigente = 1
)
SELECT COALESCE(c.EmployeeID, a.EmployeeID) AS EmployeeID,
       COALESCE(c.VinculoLaboralId, a.VinculoLaboralId) AS VinculoLaboralId,
       COALESCE(c.EarningPeriodId, a.EarningPeriodId) AS EarningPeriodId,
       COALESCE(c.Periodo, a.Periodo) AS Periodo,
       COALESCE(c.Tipo, a.Tipo) AS Bolsa,
       c.Ganadas AS GanadasEnCorte, a.Ganadas AS GanadasActuales,
       c.Tomadas AS TomadasEnCorte, a.Tomadas AS TomadasActuales,
       c.Compensadas AS CompensadasEnCorte, a.Compensadas AS CompensadasActuales,
       c.Adelantadas AS AdelantadasEnCorte, a.Adelantadas AS AdelantadasActuales,
       c.Vencidas AS VencidasEnCorte, a.Vencidas AS VencidasActuales,
       c.Truncas AS TruncasEnCorte, a.Truncas AS TruncasActuales,
       c.SaldoPendiente AS SaldoEnCorte, a.SaldoPendiente AS SaldoActual,
       c.ReservasAprobadas AS ReservasEnCorte, a.ReservasAprobadas AS ReservasActuales,
       c.Suspense AS SuspenseEnCorte, a.Suspense AS SuspenseActuales
FROM SaldoCorte c
FULL JOIN SaldoActual a
  ON a.EmployeeID = c.EmployeeID
 AND ISNULL(a.VinculoLaboralId, N'') = ISNULL(c.VinculoLaboralId, N'')
 AND ISNULL(a.EarningPeriodId, N'') = ISNULL(c.EarningPeriodId, N'')
 AND a.Periodo = c.Periodo AND a.Tipo = c.Tipo
ORDER BY COALESCE(c.EmployeeID, a.EmployeeID),
         COALESCE(c.VinculoLaboralId, a.VinculoLaboralId),
         COALESCE(c.Periodo, a.Periodo), COALESCE(c.Tipo, a.Tipo);

/* Anomalias de vínculo en asignaciones del intervalo, incluidas las históricas y revertidas. */
SELECT m.EmployeeID, m.ReferenciaID AS VacationID, m.MovimientoID,
       m.VinculoLaboralId AS VinculoMovimiento, a.VinculoLaboralId AS VinculoAsignacion,
       m.EarningPeriodId AS EarningPeriodMovimiento,
       a.EarningPeriodId AS EarningPeriodAsignacion,
       m.Periodo AS PeriodoMovimiento, a.Periodo AS PeriodoAsignacion,
       m.Bolsa AS BolsaMovimiento, a.Bolsa AS BolsaAsignacion, a.Dias
FROM dbo.Vacaciones_Movimientos m
JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID = m.MovimientoID
WHERE m.TipoMovimiento = 'Goce' AND m.ReferenciaTipo = 'Solicitud'
  AND m.CreadoEl >= @BusquedaDesde AND m.CreadoEl < @BusquedaHasta
  AND m.CreadoPor = 'BukLedger'
  AND (ISNULL(a.VinculoLaboralId, N'') <> ISNULL(m.VinculoLaboralId, N'')
       OR NULLIF(LTRIM(RTRIM(a.VinculoLaboralId)), N'') IS NULL
       OR NULLIF(LTRIM(RTRIM(a.Periodo)), N'') IS NULL
       OR NULLIF(LTRIM(RTRIM(a.EarningPeriodId)), N'') IS NULL)
ORDER BY m.EmployeeID, m.ReferenciaID, m.MovimientoID, a.AsignacionID;

/* Anomalias en sumas: compara el movimiento neto con sus asignaciones efectivas tras reversos. */
SELECT m.EmployeeID, m.ReferenciaID AS VacationID, m.MovimientoID,
       ABS(m.Dias) AS DiasMovimiento,
       ISNULL(r.DiasRevertidos, 0) AS DiasRevertidos,
       CASE WHEN ABS(m.Dias) > ISNULL(r.DiasRevertidos, 0)
            THEN ABS(m.Dias) - ISNULL(r.DiasRevertidos, 0) ELSE 0 END AS DiasMovimientoEfectivo,
       ISNULL(a.DiasAsignados, 0) AS DiasAsignadosEfectivos,
       ISNULL(a.CantidadAsignaciones, 0) AS CantidadAsignacionesEfectivas
FROM dbo.Vacaciones_Movimientos m
OUTER APPLY
(
    SELECT SUM(ABS(reversal.Dias)) AS DiasRevertidos
    FROM dbo.Vacaciones_Movimientos reversal
    WHERE reversal.ReversalOfMovementId = m.MovimientoID AND reversal.Estado = 'Vigente'
) r
OUTER APPLY
(
    SELECT SUM(e.DiasEfectivos) AS DiasAsignados,
           COUNT_BIG(*) AS CantidadAsignaciones
    FROM #AsignacionesActualesEfectivas e
    WHERE e.MovimientoID = m.MovimientoID
) a
WHERE m.TipoMovimiento = 'Goce' AND m.ReferenciaTipo = 'Solicitud'
  AND m.Estado = 'Vigente' AND m.ReversalOfMovementId IS NULL
  AND m.CreadoPor = 'BukLedger'
  AND m.CreadoEl >= @BusquedaDesde AND m.CreadoEl < @BusquedaHasta
  AND ABS((CASE WHEN ABS(m.Dias) > ISNULL(r.DiasRevertidos, 0)
                THEN ABS(m.Dias) - ISNULL(r.DiasRevertidos, 0) ELSE 0 END)
          - ISNULL(a.DiasAsignados, 0)) > 0.00005
ORDER BY m.EmployeeID, m.ReferenciaID, m.MovimientoID;

/* Saldos negativos vigentes actuales, sin filtrar por poblacion activa. */
SELECT EmployeeID, VinculoLaboralId, EarningPeriodId, Periodo, Tipo,
       Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas,
       SaldoPendiente, ReservasAprobadas, Suspense, CalculadoEl
FROM dbo.Vacaciones_LedgerFinal
WHERE EsVigente = 1 AND SaldoPendiente < 0
ORDER BY EmployeeID, VinculoLaboralId, EarningPeriodId, Periodo, Tipo;
