-- 2026-11-27: CesadoProceso admite más de un cese por empleado.
-- Se retira la unicidad de EmployeeID y se deja un índice no único para búsquedas.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_CesadoProceso_Emp'
      AND object_id = OBJECT_ID('dbo.CesadoProceso'))
BEGIN
    DROP INDEX UX_CesadoProceso_Emp ON dbo.CesadoProceso;
    PRINT 'UX_CesadoProceso_Emp eliminado.';
END
ELSE
    PRINT 'UX_CesadoProceso_Emp no existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_CesadoProceso_Emp'
      AND object_id = OBJECT_ID('dbo.CesadoProceso'))
BEGIN
    CREATE INDEX IX_CesadoProceso_Emp
        ON dbo.CesadoProceso (EmployeeID);
    PRINT 'IX_CesadoProceso_Emp creado.';
END
ELSE
    PRINT 'IX_CesadoProceso_Emp ya existe: nada que hacer.';

COMMIT TRANSACTION;
