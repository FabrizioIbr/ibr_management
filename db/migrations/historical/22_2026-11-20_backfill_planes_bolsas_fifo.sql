-- 2026-11-20 (Opción A): migración histórica del desglose FIFO de 4 bolsas.
-- Busca Solicitudes_Vacaciones aprobadas/preaprobadas CREADAS desde noviembre de 2026 en adelante
-- que NO tienen registro en Planificacion_Vacaciones y genera el plan retroactivo con su
-- DesgloseBolsas, aplicando la misma regla del motor C# (VacationBagFifo) sobre el saldo ACTUAL
-- del Historial Final (C4):
--   Vencida     = Legales_Vencidas: SaldoPendiente − Acumuladas (Def-16 sin convenio)
--   Acumulada   = Legales_Vencidas: columna Acumuladas (convenio vigente)
--   Disponible  = Legales con Ganadas > 0 (normales)
--   Adelantada  = Legales con Ganadas <= 0 (truncas: primer año, sin periodo completo)
-- El consumo es secuencial por empleado (orden StartDate, VacationID): la primera solicitud agota
-- Vencida/Acumulada y las siguientes continúan desde donde quedó la bolsa. Lo que excede el saldo
-- se registra como {"Tipo":"SinSaldo",...} para que la suma del desglose iguale los días del plan.
-- El objetivo: que el motor del C4, al procesar las solicitudes actuales, encuentre este plan
-- retroactivo y sepa exactamente de qué bolsa restar, sin adivinar.
-- Idempotente: las solicitudes que ya tienen un plan con las mismas fechas exactas se ignoran;
-- re-ejecutar el script no inserta nada nuevo.
--
-- Prepara: sql\2026-11-20_planificacion_desglose_bolsas.sql (columna + limpieza).
-- Ejecutar manualmente:
--   sqlcmd -S <servidor> -d ibr_management -E -C -I -b -i sql\2026-11-20_backfill_planes_bolsas_fifo.sql

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @Desde DATE = '2026-11-01';
DECLARE @Insertados INT = 0;

BEGIN TRY
    BEGIN TRANSACTION;

    ;WITH Solicitudes AS (
        SELECT
            s.VacationID,
            s.EmployeeID,
            s.StartDate,
            s.EndDate,
            Dias = CAST(CASE WHEN s.CalendarDays > 0 THEN s.CalendarDays
                             ELSE DATEDIFF(DAY, s.StartDate, s.EndDate) + 1 END AS DECIMAL(10, 2)),
            CreadorEmployeeID = COALESCE(j.EmployeeID, e.EmployeeID),
            CreadorEmail = COALESCE(j.Email, e.Email),
            Rn = ROW_NUMBER() OVER (
                PARTITION BY s.EmployeeID, s.StartDate, s.EndDate
                ORDER BY s.VacationID)
        FROM Solicitudes_Vacaciones s
        INNER JOIN Empleados e ON e.EmployeeID = s.EmployeeID
        LEFT JOIN Empleados j ON j.EmployeeID = e.BossID
        WHERE s.Status IN ('approved', 'pre_approved', 'pre-approved')
          AND ISNULL(s.RequiereAuditoria, 0) = 0
          AND CONVERT(DATE, ISNULL(s.CreatedAt, s.RequestedAt)) >= @Desde
          AND NOT EXISTS (
              SELECT 1
              FROM Planificacion_Vacaciones p
              WHERE p.EmployeeID = s.EmployeeID
                AND p.FechaInicioPropuesta = s.StartDate
                AND p.FechaFinPropuesta = s.EndDate)
    ),
    Base AS (
        SELECT
            q.VacationID,
            q.EmployeeID,
            q.StartDate,
            q.EndDate,
            q.Dias,
            q.CreadorEmployeeID,
            q.CreadorEmail,
            Fin = SUM(q.Dias) OVER (
                PARTITION BY q.EmployeeID
                ORDER BY q.StartDate, q.VacationID
                ROWS UNBOUNDED PRECEDING)
        FROM Solicitudes q
        WHERE q.Rn = 1
          AND q.Dias > 0
    ),
    Bolsas AS (
        SELECT
            l.EmployeeID,
            Vencida    = SUM(x.Vencida),
            Acumulada  = SUM(x.Acumulada),
            Disponible = SUM(x.Disponible),
            Adelantada = SUM(x.Adelantada)
        FROM Vacaciones_LedgerFinal l
        CROSS APPLY (SELECT Saldo = CASE WHEN l.SaldoPendiente > 0 THEN l.SaldoPendiente ELSE 0.0 END) s
        CROSS APPLY (SELECT Rescatado =
                        CASE WHEN s.Saldo > 0 AND ISNULL(l.Acumuladas, 0) > 0
                             THEN CASE WHEN l.Acumuladas < s.Saldo THEN l.Acumuladas ELSE s.Saldo END
                             ELSE 0.0 END) r
        CROSS APPLY (SELECT
            Vencida    = CASE WHEN l.Tipo = 'Legales_Vencidas' THEN s.Saldo - r.Rescatado ELSE 0.0 END,
            Acumulada  = CASE WHEN l.Tipo = 'Legales_Vencidas'  THEN r.Rescatado
                              WHEN l.Tipo = 'Legales_Acumuladas' THEN s.Saldo
                              ELSE 0.0 END,
            Disponible = CASE WHEN l.Tipo = 'Legales' AND ISNULL(l.Ganadas, 0) > 0 THEN s.Saldo ELSE 0.0 END,
            Adelantada = CASE WHEN l.Tipo = 'Legales' AND ISNULL(l.Ganadas, 0) <= 0 THEN s.Saldo ELSE 0.0 END) x
        GROUP BY l.EmployeeID
    ),
    Reparto AS (
        SELECT
            b.*,
            Ini = b.Fin - b.Dias,
            FinV = ISNULL(bo.Vencida, 0.0),
            IniA = ISNULL(bo.Vencida, 0.0),
            FinA = ISNULL(bo.Vencida, 0.0) + ISNULL(bo.Acumulada, 0.0),
            IniD = ISNULL(bo.Vencida, 0.0) + ISNULL(bo.Acumulada, 0.0),
            FinD = ISNULL(bo.Vencida, 0.0) + ISNULL(bo.Acumulada, 0.0) + ISNULL(bo.Disponible, 0.0),
            IniAd = ISNULL(bo.Vencida, 0.0) + ISNULL(bo.Acumulada, 0.0) + ISNULL(bo.Disponible, 0.0),
            FinAd = ISNULL(bo.Vencida, 0.0) + ISNULL(bo.Acumulada, 0.0)
                    + ISNULL(bo.Disponible, 0.0) + ISNULL(bo.Adelantada, 0.0)
        FROM Base b
        LEFT JOIN Bolsas bo ON bo.EmployeeID = b.EmployeeID
    ),
    Cortes AS (
        SELECT
            r.*,
            DiasVencida = CASE WHEN v.Hi > v.Lo THEN v.Hi - v.Lo ELSE 0.0 END,
            DiasAcumulada = CASE WHEN a.Hi > a.Lo THEN a.Hi - a.Lo ELSE 0.0 END,
            DiasDisponible = CASE WHEN d.Hi > d.Lo THEN d.Hi - d.Lo ELSE 0.0 END,
            DiasAdelantada = CASE WHEN ad.Hi > ad.Lo THEN ad.Hi - ad.Lo ELSE 0.0 END,
            DiasSinSaldo = CASE WHEN r.Fin > r.FinAd THEN r.Fin - CASE WHEN r.Ini > r.FinAd THEN r.Ini ELSE r.FinAd END ELSE 0.0 END
        FROM Reparto r
        CROSS APPLY (SELECT Hi = CASE WHEN r.Fin < r.FinV THEN r.Fin ELSE r.FinV END,
                            Lo = CASE WHEN r.Ini > 0.0 THEN r.Ini ELSE 0.0 END) v
        CROSS APPLY (SELECT Hi = CASE WHEN r.Fin < r.FinA THEN r.Fin ELSE r.FinA END,
                            Lo = CASE WHEN r.Ini > r.IniA THEN r.Ini ELSE r.IniA END) a
        CROSS APPLY (SELECT Hi = CASE WHEN r.Fin < r.FinD THEN r.Fin ELSE r.FinD END,
                            Lo = CASE WHEN r.Ini > r.IniD THEN r.Ini ELSE r.IniD END) d
        CROSS APPLY (SELECT Hi = CASE WHEN r.Fin < r.FinAd THEN r.Fin ELSE r.FinAd END,
                            Lo = CASE WHEN r.Ini > r.IniAd THEN r.Ini ELSE r.IniAd END) ad
    )
    INSERT INTO Planificacion_Vacaciones (
        EmployeeID,
        FechaInicioPropuesta,
        FechaFinPropuesta,
        DiasPropuestos,
        Estado,
        Observaciones,
        CreatedAt,
        UpdatedAt,
        CreatedByEmail,
        CreatedByEmployeeID,
        DesgloseBolsas
    )
    SELECT
        c.EmployeeID,
        c.StartDate,
        c.EndDate,
        c.Dias,
        'Confirmado',
        N'Migración FIFO 2026-11-20 (Opción A) - Solicitud #' + CONVERT(NVARCHAR(20), c.VacationID),
        SYSUTCDATETIME(),
        SYSUTCDATETIME(),
        c.CreadorEmail,
        c.CreadorEmployeeID,
        N'[' + STUFF(
              CASE WHEN c.DiasVencida > 0
                   THEN N',{"Tipo":"Vencida","Dias":' + FORMAT(c.DiasVencida, '0.##', 'en-US') + N'}' ELSE N'' END
            + CASE WHEN c.DiasAcumulada > 0
                   THEN N',{"Tipo":"Acumulada","Dias":' + FORMAT(c.DiasAcumulada, '0.##', 'en-US') + N'}' ELSE N'' END
            + CASE WHEN c.DiasDisponible > 0
                   THEN N',{"Tipo":"Disponible","Dias":' + FORMAT(c.DiasDisponible, '0.##', 'en-US') + N'}' ELSE N'' END
            + CASE WHEN c.DiasAdelantada > 0
                   THEN N',{"Tipo":"Adelantada","Dias":' + FORMAT(c.DiasAdelantada, '0.##', 'en-US') + N'}' ELSE N'' END
            + CASE WHEN c.DiasSinSaldo > 0
                   THEN N',{"Tipo":"SinSaldo","Dias":' + FORMAT(c.DiasSinSaldo, '0.##', 'en-US') + N'}' ELSE N'' END,
            1, 1, N'') + N']'
    FROM Cortes c
    WHERE NOT EXISTS (
        SELECT 1
        FROM Planificacion_Vacaciones p
        WHERE p.EmployeeID = c.EmployeeID
          AND p.FechaInicioPropuesta = c.StartDate
          AND p.FechaFinPropuesta = c.EndDate);

    SET @Insertados = @@ROWCOUNT;

    COMMIT TRANSACTION;

    PRINT CONCAT('Migración FIFO 4 bolsas completada. Planes retroactivos insertados: ', @Insertados);
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
