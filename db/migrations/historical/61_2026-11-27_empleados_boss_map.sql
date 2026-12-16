-- 2026-11-27: Empleados.BossIDMap (jefe interno).
-- Override permanente del jefe que reporta Buk (BossID). Cuando tiene valor reemplaza a BossID
-- en la jerarquía operativa (vacaciones, alertas e indicadores). Buk nunca escribe esta columna.
-- Idempotente: se puede ejecutar varias veces.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Empleados', 'BossIDMap') IS NULL
BEGIN
    ALTER TABLE dbo.Empleados ADD BossIDMap INT NULL;
    PRINT 'Empleados.BossIDMap creada.';
END
ELSE
    PRINT 'Empleados.BossIDMap ya existe: nada que hacer.';

COMMIT TRANSACTION;
GO

-- La FK y el índice referencian la columna recién creada: van en lotes separados.
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Empleados_BossMap')
BEGIN
    ALTER TABLE dbo.Empleados WITH NOCHECK
        ADD CONSTRAINT FK_Empleados_BossMap
        FOREIGN KEY (BossIDMap) REFERENCES dbo.Empleados (EmployeeID);
    PRINT 'FK_Empleados_BossMap creada.';
END
ELSE
    PRINT 'FK_Empleados_BossMap ya existe: nada que hacer.';
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Empleados_BossIDMap' AND object_id = OBJECT_ID(N'dbo.Empleados')
)
BEGIN
    CREATE INDEX IX_Empleados_BossIDMap ON dbo.Empleados (BossIDMap);
    PRINT 'IX_Empleados_BossIDMap creado.';
END
ELSE
    PRINT 'IX_Empleados_BossIDMap ya existe: nada que hacer.';
GO

-- ROLLBACK (a mano, solo si hay que revertir):
-- IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Empleados_BossIDMap' AND object_id = OBJECT_ID(N'dbo.Empleados'))
--     DROP INDEX IX_Empleados_BossIDMap ON dbo.Empleados;
-- IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Empleados_BossMap')
--     ALTER TABLE dbo.Empleados DROP CONSTRAINT FK_Empleados_BossMap;
-- IF COL_LENGTH('dbo.Empleados', 'BossIDMap') IS NOT NULL
--     ALTER TABLE dbo.Empleados DROP COLUMN BossIDMap;
