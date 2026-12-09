-- Limpieza de snapshots obsoletos de Indicadores — diciembre 2026
-- Transaccional e idempotente. Solo elimina filas de Indicadores_Snapshot_Mensual
-- de diciembre 2026 cuyo colaborador no tenía vínculo laboral efectivo en diciembre:
--   * cese anterior al 01/12/2026, o
--   * pendiente sin ingreso/ingreso posterior a diciembre.
-- No elimina solicitudes, planificaciones, empleados, ledger ni movimientos.
-- No toca noviembre ni otros periodos.
--
-- Validación previa realizada: 34 filas, todas con FechaCese < 2026-12-01.

SET XACT_ABORT ON;
SET NOCOUNT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Consulta previa: registros que se eliminarán.
    SELECT
        s.SnapshotID,
        s.EmployeeID,
        e.FullName,
        e.Status,
        e.HireDate,
        e.FechaCese
    FROM dbo.Indicadores_Snapshot_Mensual AS s
    INNER JOIN dbo.Empleados AS e ON e.EmployeeID = s.EmployeeID
    WHERE s.Anio = 2026
      AND s.Mes = 12
      AND (
            (e.FechaCese IS NOT NULL AND e.FechaCese < '2026-12-01')
            OR (e.Status = 'pendiente' AND (e.HireDate IS NULL OR e.HireDate > '2026-12-31'))
          )
    ORDER BY e.FullName;

    -- 2. Eliminación acotada exclusivamente a diciembre 2026.
    DELETE s
    FROM dbo.Indicadores_Snapshot_Mensual AS s
    INNER JOIN dbo.Empleados AS e ON e.EmployeeID = s.EmployeeID
    WHERE s.Anio = 2026
      AND s.Mes = 12
      AND (
            (e.FechaCese IS NOT NULL AND e.FechaCese < '2026-12-01')
            OR (e.Status = 'pendiente' AND (e.HireDate IS NULL OR e.HireDate > '2026-12-31'))
          );

    DECLARE @DeletedRows INT = @@ROWCOUNT;

    -- 3. Verificación posterior: no deben quedar filas obsoletas para diciembre 2026.
    DECLARE @RemainingObsolete INT;
    SELECT @RemainingObsolete = COUNT(*)
    FROM dbo.Indicadores_Snapshot_Mensual AS s
    INNER JOIN dbo.Empleados AS e ON e.EmployeeID = s.EmployeeID
    WHERE s.Anio = 2026
      AND s.Mes = 12
      AND (
            (e.FechaCese IS NOT NULL AND e.FechaCese < '2026-12-01')
            OR (e.Status = 'pendiente' AND (e.HireDate IS NULL OR e.HireDate > '2026-12-31'))
          );

    SELECT
        @DeletedRows AS FilasEliminadas,
        @RemainingObsolete AS FilasObsoletasRestantes;

    IF @RemainingObsolete <> 0
    BEGIN
        THROW 51000, 'La limpieza dejó snapshots obsoletos de diciembre. Se revierte la transacción.', 1;
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
