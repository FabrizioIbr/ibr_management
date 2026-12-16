-- 2026-11-27: Borrado lógico de planes (Planificacion_Vacaciones).
-- El plan deja de existir para el motor/UI mediante filtro global EF, pero se conserva
-- para auditoría con actor y motivo.
-- Idempotente.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Planificacion_Vacaciones', 'DeletedAt') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones ADD DeletedAt DATETIME2(3) NULL;
    PRINT 'Planificacion_Vacaciones.DeletedAt creada.';
END
ELSE
    PRINT 'Planificacion_Vacaciones.DeletedAt ya existe: nada que hacer.';

IF COL_LENGTH('dbo.Planificacion_Vacaciones', 'DeletedByEmployeeID') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones ADD DeletedByEmployeeID INT NULL;
    PRINT 'Planificacion_Vacaciones.DeletedByEmployeeID creada.';
END
ELSE
    PRINT 'Planificacion_Vacaciones.DeletedByEmployeeID ya existe: nada que hacer.';

IF COL_LENGTH('dbo.Planificacion_Vacaciones', 'DeleteReason') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones ADD DeleteReason VARCHAR(300) NULL;
    PRINT 'Planificacion_Vacaciones.DeleteReason creada.';
END
ELSE
    PRINT 'Planificacion_Vacaciones.DeleteReason ya existe: nada que hacer.';

COMMIT TRANSACTION;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Planificacion_Vacaciones_Vigentes' AND object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones')
)
BEGIN
    CREATE INDEX IX_Planificacion_Vacaciones_Vigentes
        ON dbo.Planificacion_Vacaciones (EmployeeID, FechaInicioPropuesta)
        WHERE DeletedAt IS NULL;
    PRINT 'IX_Planificacion_Vacaciones_Vigentes creado.';
END
ELSE
    PRINT 'IX_Planificacion_Vacaciones_Vigentes ya existe: nada que hacer.';
GO
