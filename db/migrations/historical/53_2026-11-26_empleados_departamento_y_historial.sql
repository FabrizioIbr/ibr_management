-- 2026-11-26: Empleados.Departamento (desde custom_attributes.DPTO de Buk) y endpoint employees_history.
-- Idempotente: se puede ejecutar varias veces.

IF COL_LENGTH('dbo.Empleados', 'Departamento') IS NULL
BEGIN
    ALTER TABLE dbo.Empleados ADD Departamento VARCHAR(500) NULL;
    PRINT 'Empleados.Departamento creada.';
END
ELSE
    PRINT 'Empleados.Departamento ya existe: nada que hacer.';
GO

-- Endpoint para traer todos los vínculos, incluidos los cesados (employees_history).
-- Se crea como MANUAL (CronExpression NULL) reutilizando la conexión del endpoint 'employees'.
IF OBJECT_ID(N'dbo.IntegrationEndpoints', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = 'employees')
BEGIN
    IF NOT EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = 'employees-history')
    BEGIN
        INSERT INTO dbo.IntegrationEndpoints
            (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AllowManualRun, PageSize)
        SELECT ConnectionID, 'employees-history', 'employees', NULL, TimeZoneId, 1, 1, PageSize
        FROM dbo.IntegrationEndpoints
        WHERE Code = 'employees';

        PRINT 'Endpoint employees-history creado (manual).';
    END
    ELSE
        PRINT 'Endpoint employees-history ya existe: nada que hacer.';
END
ELSE
    PRINT 'No hay endpoint employees: no se creó employees-history.';
GO
