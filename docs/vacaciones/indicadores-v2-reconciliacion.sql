/*
   Diagnóstico SELECT-only para comparar obligación Ledger V2 con la línea base persistida.
   Ejecutar manualmente solo en la base autorizada. No contiene DML/DDL ni usa valores preliminares.
*/
DECLARE @FechaReferencia date = '2026-12-15';
DECLARE @InicioHorizonte date = '2027-01-01';
DECLARE @FinHorizonte date = '2027-03-31';
DECLARE @Anio smallint = 2027;
DECLARE @Mes tinyint = 1;
DECLARE @EmployeeID int = NULL; -- NULL = todos
DECLARE @PoliticaVencidos char(1) = 'C'; -- C=Carry, F=Freeze

IF @FinHorizonte < @InicioHorizonte OR @InicioHorizonte <= @FechaReferencia
BEGIN
    ;THROW 51101, 'Parámetros de fecha inválidos para el horizonte Indicadores V2.', 1;
END;

;WITH CurrentLedger AS
(
    SELECT l.LedgerID, l.EmployeeID, l.Periodo, l.VinculoLaboralId, l.EarningPeriodId,
           l.Tipo AS Bolsa, l.MaximoGoce AS FechaVencimiento,
           CONVERT(decimal(12,4), COALESCE(l.SaldoPendiente,0)) AS SaldoPendiente,
           CONVERT(decimal(12,4), COALESCE(l.Truncas,0)) AS Truncas,
           CONVERT(decimal(12,4), COALESCE(l.Acumuladas,0)) AS Acumuladas,
           CONVERT(decimal(12,4), COALESCE(l.ReservasAprobadas,0)) AS ReservasAprobadas
    FROM dbo.Vacaciones_LedgerFinal l
    JOIN dbo.Empleados e ON e.EmployeeID=l.EmployeeID AND e.CompanyID=2 AND e.Status='activo'
    WHERE l.EsVigente=1 AND (@EmployeeID IS NULL OR l.EmployeeID=@EmployeeID)
), Eligible AS
(
    SELECT *, CONVERT(decimal(12,4), CASE
         WHEN SaldoPendiente-Truncas <= 0 THEN 0
         WHEN @PoliticaVencidos='F' AND Bolsa='Legales_Vencidas'
             THEN CASE WHEN Acumuladas<SaldoPendiente-Truncas THEN Acumuladas ELSE SaldoPendiente-Truncas END
         WHEN @PoliticaVencidos='F' AND Bolsa='Legales' AND FechaVencimiento<@FechaReferencia
             THEN CASE WHEN Acumuladas<SaldoPendiente-Truncas THEN Acumuladas ELSE SaldoPendiente-Truncas END
         ELSE SaldoPendiente-Truncas END) AS SaldoCarry
    FROM CurrentLedger
), CriticalEligible AS
(
    SELECT *, CONVERT(decimal(12,4), CASE
        WHEN Bolsa='Legales_Acumuladas' THEN SaldoCarry
        WHEN Bolsa IN ('Legales','Legales_Vencidas')
            THEN CASE WHEN Acumuladas<SaldoCarry THEN Acumuladas ELSE SaldoCarry END
        ELSE 0 END) AS AcumuladasProtegidas
    FROM Eligible
), IndependentNeed AS
(
    SELECT *, CONVERT(decimal(12,4), CASE
        WHEN FechaVencimiento IS NULL THEN 0
        WHEN FechaVencimiento < @FechaReferencia THEN SaldoCarry
        WHEN FechaVencimiento >= @InicioHorizonte AND FechaVencimiento <= @FinHorizonte THEN SaldoCarry
        ELSE 0 END) AS NecesidadIndependiente,
        CONVERT(decimal(12,4), CASE
        WHEN FechaVencimiento IS NULL THEN 0
        WHEN FechaVencimiento < @FechaReferencia THEN SaldoCarry-AcumuladasProtegidas
        WHEN FechaVencimiento >= @InicioHorizonte AND FechaVencimiento <= @FinHorizonte THEN SaldoCarry-AcumuladasProtegidas
        ELSE 0 END) AS NecesidadCritica,
        CASE WHEN FechaVencimiento < @FechaReferencia THEN 'vencido'
             WHEN FechaVencimiento >= @InicioHorizonte AND FechaVencimiento <= @FinHorizonte THEN 'por-vencer'
             WHEN FechaVencimiento >= @FechaReferencia AND FechaVencimiento < @InicioHorizonte THEN 'transicion'
             ELSE 'fuera-horizonte' END AS Clasificacion
    FROM CriticalEligible
)
SELECT i.EmployeeID, i.Periodo, i.VinculoLaboralId, i.EarningPeriodId, i.Bolsa,
       i.LedgerID, i.FechaVencimiento, i.SaldoPendiente, i.Truncas, i.ReservasAprobadas,
       COALESCE(a.DiasAsignadosAprobados,0) AS DiasAsignadosAprobados,
       COALESCE(a.CantidadAsignaciones,0) AS CantidadAsignaciones,
       a.AsignacionIDs,
       a.MovimientoIDs,
       i.Clasificacion, i.AcumuladasProtegidas, i.NecesidadCritica, i.NecesidadIndependiente AS NecesidadOperativaCarry,
       d.DiasNecesarios AS NecesidadPersistida,
       CONVERT(decimal(12,4), i.NecesidadCritica-COALESCE(d.DiasNecesarios,0)) AS DiferenciaCritica,
       CONVERT(decimal(12,4), i.NecesidadIndependiente-i.NecesidadCritica) AS CarryExcluidoGerencial,
       CASE WHEN i.Clasificacion='vencido' AND @PoliticaVencidos='F' AND i.Bolsa='Legales'
                 THEN 'Revisar política Freeze y exclusión de legales vencidas'
            WHEN i.NecesidadIndependiente>i.NecesidadCritica THEN 'Acumulación protegida: fuera del denominador crítico, permanece en Carry y FIFO'
            WHEN i.ReservasAprobadas>0 THEN 'Mostrar reserva aprobada por separado; no cambiar la obligación sin trazar su asignación FIFO'
            WHEN COALESCE(a.DiasAsignadosAprobados,0)>0 THEN 'Inspeccionar MovimientoID y asignación FIFO; no restar evidencia dos veces'
            WHEN d.LedgerID IS NULL THEN 'Sin detalle de línea base persistido'
            WHEN i.NecesidadIndependiente<>d.DiasNecesarios THEN 'Revisar política, vínculo, bolsa o versión de Ledger'
            ELSE 'Conciliado' END AS Motivo
FROM IndependentNeed i
LEFT JOIN
(
    SELECT sv.EmployeeID, sa.Periodo, sa.Bolsa, sa.VinculoLaboralId, sa.EarningPeriodId,
           SUM(sa.Dias) AS DiasAsignadosAprobados, COUNT_BIG(*) AS CantidadAsignaciones,
           STRING_AGG(CONVERT(varchar(max),sa.AsignacionID), ',') AS AsignacionIDs,
           STRING_AGG(CONVERT(varchar(max),sa.MovimientoID), ',') AS MovimientoIDs
    FROM dbo.Solicitud_Asignaciones sa
    JOIN dbo.Solicitudes_Vacaciones sv ON sv.VacationID=sa.VacationID
    WHERE LOWER(LTRIM(RTRIM(sv.Status)))='approved'
      AND ISNULL(sv.RequiereAuditoria,0)=0
    GROUP BY sv.EmployeeID, sa.Periodo, sa.Bolsa, sa.VinculoLaboralId, sa.EarningPeriodId
) a ON a.EmployeeID=i.EmployeeID AND a.Periodo=i.Periodo AND a.Bolsa=i.Bolsa
   AND ISNULL(a.VinculoLaboralId,'')=ISNULL(i.VinculoLaboralId,'')
   AND ISNULL(a.EarningPeriodId,'')=ISNULL(i.EarningPeriodId,'')
LEFT JOIN dbo.Indicadores_Snapshot_Mensual s
  ON s.Anio=@Anio AND s.Mes=@Mes AND s.EmployeeID=i.EmployeeID
 AND s.CicloHito='apertura' AND s.VersionCalculo=2
LEFT JOIN dbo.Indicadores_Ciclo_Necesidad_Detalle d
  ON d.SnapshotID=s.SnapshotID AND d.LedgerID=i.LedgerID AND d.Clasificacion=i.Clasificacion
WHERE i.NecesidadIndependiente>0 OR d.DetailID IS NOT NULL
ORDER BY i.EmployeeID, i.Periodo, i.Bolsa, i.FechaVencimiento;

/* Casos sintéticos autocontenidos, expresados como VALUES de lectura (sin DML). */
;WITH Synthetic(Fecha, Dias) AS
(
    SELECT Fecha, Dias FROM (VALUES
        (CONVERT(date,'2026-12-14'),CONVERT(decimal(12,4),1.1250)),
        (CONVERT(date,'2026-12-15'),CONVERT(decimal(12,4),2.0000)),
        (CONVERT(date,'2026-12-31'),CONVERT(decimal(12,4),3.0000)),
        (CONVERT(date,'2027-01-01'),CONVERT(decimal(12,4),4.0000)),
        (CONVERT(date,'2027-03-31'),CONVERT(decimal(12,4),5.0000)),
        (CONVERT(date,'2027-04-01'),CONVERT(decimal(12,4),6.0000))
    ) v(Fecha,Dias)
)
SELECT 'synthetic-boundaries' AS Caso,
       SUM(CASE WHEN Fecha<@FechaReferencia THEN Dias ELSE 0 END) AS Vencido,
       SUM(CASE WHEN Fecha>=@InicioHorizonte AND Fecha<=@FinHorizonte THEN Dias ELSE 0 END) AS PorVencer,
       SUM(CASE WHEN Fecha>=@FechaReferencia AND Fecha<@InicioHorizonte THEN Dias ELSE 0 END) AS Transicion,
       SUM(CASE WHEN Fecha>@FinHorizonte THEN Dias ELSE 0 END) AS FueraHorizonte
FROM Synthetic;

/* Caso sintético de separación gerencial/Carry y cobertura FIFO sin atribuir acumulación protegida. */
;WITH SyntheticNeed(Fecha, Dias, Protegida) AS
(
    SELECT Fecha, Dias, Protegida FROM (VALUES
        (CONVERT(date,'2027-01-15'),CONVERT(decimal(12,4),14.0000),CONVERT(bit,1)),
        (CONVERT(date,'2027-03-31'),CONVERT(decimal(12,4),5.0000),CONVERT(bit,0))
    ) n(Fecha,Dias,Protegida)
), NeedTotals AS
(
    SELECT SUM(CASE WHEN Fecha<@FechaReferencia OR Fecha BETWEEN @InicioHorizonte AND @FinHorizonte THEN Dias ELSE 0 END) AS Carry,
           SUM(CASE WHEN Protegida=0 AND (Fecha<@FechaReferencia OR Fecha BETWEEN @InicioHorizonte AND @FinHorizonte) THEN Dias ELSE 0 END) AS Critica,
           SUM(CASE WHEN Protegida=1 AND (Fecha<@FechaReferencia OR Fecha BETWEEN @InicioHorizonte AND @FinHorizonte) THEN Dias ELSE 0 END) AS Protegida
    FROM SyntheticNeed
), FifoOrder AS
(
    SELECT *, SUM(Dias) OVER (ORDER BY Fecha, Protegida DESC ROWS UNBOUNDED PRECEDING) AS FinAcumulado
    FROM SyntheticNeed
)
SELECT Carry AS NecesidadCarry, Critica AS NecesidadCritica, Protegida AS AcumulacionExcluida,
       CONVERT(decimal(12,4), CASE WHEN 15-ProtectedDays>0 THEN
           CASE WHEN 15-ProtectedDays<Critica THEN 15-ProtectedDays ELSE Critica END ELSE 0 END) AS CoberturaCriticaFifo
FROM NeedTotals
CROSS APPLY (SELECT SUM(CASE WHEN Protegida=1 AND FinAcumulado<=15 THEN Dias
                              WHEN Protegida=1 AND FinAcumulado>15 THEN CASE WHEN Dias-(FinAcumulado-15)>0 THEN Dias-(FinAcumulado-15) ELSE 0 END
                              ELSE 0 END) AS ProtectedDays FROM FifoOrder) p;
