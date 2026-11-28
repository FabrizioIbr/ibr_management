-- 2026-11-26: corrige la ruta del endpoint employees-history.
-- Buk NO tiene /employees_history; para todos los empleados (incluidos cesados) es GET /employees.
-- Idempotente.

IF OBJECT_ID(N'dbo.IntegrationEndpoints', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.IntegrationEndpoints
    SET Path = 'employees',
        UpdatedAt = SYSUTCDATETIME()
    WHERE Code = 'employees-history'
      AND Path IN ('employees_history', 'employees/history');

    PRINT 'Ruta de employees-history normalizada a "employees" (si aplicaba).';
END
ELSE
    PRINT 'IntegrationEndpoints no existe: nada que actualizar.';
GO
