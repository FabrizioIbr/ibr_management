-- 2026-11-08: Backfill de solicitudes históricas de noviembre a Planificacion_Vacaciones.
-- Objetivo: que las solicitudes aprobadas/preaprobadas de noviembre dejen de ser "huérfanas"
-- en la matriz y en los indicadores, creando su plan Confirmado correspondiente.
--
-- Reglas:
--   * Solo solicitudes approved / pre_approved, sin RequiereAuditoria, que toquen noviembre 2026
--     (si empiezan en octubre y terminan en noviembre, también entran: aportan días al reporte).
--   * No duplica: si ya existe un plan con el mismo EmployeeID + fechas, no inserta.
--   * Idempotente: se puede ejecutar varias veces; la segunda no inserta nada.
--   * CreatedByEmployeeID = BossID actual del empleado (no el empleado).
--     Si BossID es nulo o apunta a un empleado inexistente, usa el propio EmployeeID.
--     Esto es solo auditoría del creador; la jerarquía sigue siendo Empleados.BossID.
--
-- Ejecutar manualmente antes del go-live:
--   sqlcmd -S <servidor> -d ibr_management -E -C -I -b -i sql\2026-11-08_backfill_planes_noviembre.sql

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @MesInicio DATE = '2026-11-01';
DECLARE @MesFin DATE = '2026-11-30';
DECLARE @Insertados INT = 0;

BEGIN TRY
    BEGIN TRANSACTION;

    ;WITH Base AS (
        SELECT
            s.VacationID,
            s.EmployeeID,
            s.StartDate,
            s.EndDate,
            CAST(
                CASE
                    WHEN s.CalendarDays > 0 THEN s.CalendarDays
                    ELSE DATEDIFF(DAY, s.StartDate, s.EndDate) + 1
                END AS DECIMAL(10, 2)
            ) AS DiasPropuestos,
            COALESCE(j.EmployeeID, e.EmployeeID) AS CreadorEmployeeID,
            COALESCE(j.Email, e.Email) AS CreadorEmail,
            ROW_NUMBER() OVER (
                PARTITION BY s.EmployeeID, s.StartDate, s.EndDate
                ORDER BY s.VacationID
            ) AS Rn
        FROM Solicitudes_Vacaciones s
        INNER JOIN Empleados e ON e.EmployeeID = s.EmployeeID
        LEFT JOIN Empleados j ON j.EmployeeID = e.BossID
        WHERE s.Status IN ('approved', 'pre_approved', 'pre-approved')
          AND ISNULL(s.RequiereAuditoria, 0) = 0
          AND s.StartDate <= @MesFin
          AND s.EndDate >= @MesInicio
          AND NOT EXISTS (
              SELECT 1
              FROM Planificacion_Vacaciones p
              WHERE p.EmployeeID = s.EmployeeID
                AND p.FechaInicioPropuesta = s.StartDate
                AND p.FechaFinPropuesta = s.EndDate
          )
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
        CreatedByEmployeeID
    )
    SELECT
        b.EmployeeID,
        b.StartDate,
        b.EndDate,
        b.DiasPropuestos,
        'Confirmado',
        N'Backfill Noviembre 2026 - Solicitud #' + CONVERT(NVARCHAR(20), b.VacationID),
        SYSUTCDATETIME(),
        SYSUTCDATETIME(),
        b.CreadorEmail,
        b.CreadorEmployeeID
    FROM Base b
    WHERE b.Rn = 1
      AND NOT EXISTS (
          SELECT 1
          FROM Planificacion_Vacaciones p
          WHERE p.EmployeeID = b.EmployeeID
            AND p.FechaInicioPropuesta = b.StartDate
            AND p.FechaFinPropuesta = b.EndDate
      );

    SET @Insertados = @@ROWCOUNT;

    COMMIT TRANSACTION;

    PRINT CONCAT('Backfill noviembre 2026 completado. Planes insertados: ', @Insertados);END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
