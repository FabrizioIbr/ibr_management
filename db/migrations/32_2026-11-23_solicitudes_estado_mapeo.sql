-- 32: limpieza de Solicitudes_Vacaciones para el mapeo FIFO del asistente de importación.
--
--   + EstadoMapeo  VARCHAR(20) NOT NULL DEFAULT 'Pendiente'
--                  CHECK (EstadoMapeo IN ('Pendiente', 'Mapeada', 'Ignorada'))
--   - VacationTypeCode  (el código del tipo se resuelve por JOIN con Vacaciones_Definitions
--                        a través de VacationTypeID; mantenerlo duplicado desincroniza el dato).
--
-- Idempotente y transaccional. La app no migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1. Nueva columna de estado de mapeo (las filas existentes quedan 'Pendiente').
IF COL_LENGTH('dbo.Solicitudes_Vacaciones', 'EstadoMapeo') IS NULL
BEGIN
    ALTER TABLE dbo.Solicitudes_Vacaciones
        ADD EstadoMapeo VARCHAR(20) NOT NULL
            CONSTRAINT DF_Solicitudes_EstadoMapeo DEFAULT ('Pendiente');
END;

-- 2. CHECK de estados válidos (solo si falta).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Solicitudes_EstadoMapeo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Solicitudes_Vacaciones'))
BEGIN
    ALTER TABLE dbo.Solicitudes_Vacaciones
        ADD CONSTRAINT CK_Solicitudes_EstadoMapeo
            CHECK (EstadoMapeo IN ('Pendiente', 'Mapeada', 'Ignorada'));
END;

-- 3. Índice de consulta para el motor de mapeo (pendientes por empleado).
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Solicitudes_EstadoMapeo_EmployeeID'
                 AND object_id = OBJECT_ID(N'dbo.Solicitudes_Vacaciones'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_Solicitudes_EstadoMapeo_EmployeeID
        ON dbo.Solicitudes_Vacaciones (EstadoMapeo, EmployeeID);
END;

-- 4. Retirar VacationTypeCode (con su default si lo tuviera) de forma idempotente.
IF COL_LENGTH('dbo.Solicitudes_Vacaciones', 'VacationTypeCode') IS NOT NULL
BEGIN
    DECLARE @defaultConstraint sysname;

    SELECT @defaultConstraint = dc.name
    FROM sys.default_constraints AS dc
    INNER JOIN sys.columns AS c
        ON c.object_id = dc.parent_object_id
       AND c.column_id = dc.parent_column_id
    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.Solicitudes_Vacaciones')
      AND c.name = N'VacationTypeCode';

    IF @defaultConstraint IS NOT NULL
    BEGIN
        EXEC(N'ALTER TABLE dbo.Solicitudes_Vacaciones DROP CONSTRAINT ' + QUOTENAME(@defaultConstraint) + N';');
    END;

    ALTER TABLE dbo.Solicitudes_Vacaciones DROP COLUMN VacationTypeCode;
END;

COMMIT TRANSACTION;
