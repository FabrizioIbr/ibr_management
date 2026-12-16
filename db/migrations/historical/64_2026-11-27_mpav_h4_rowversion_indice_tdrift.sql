-- 2026-11-27: H4 MPAV. rowversion real, snapshot T con hash, índice único filtrado
-- (solo bloques vivos) y normalización de órdenes negativos heredados.
-- Idempotente y reversible manualmente.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.MPAV_Periodos', 'RowVersion') IS NULL
BEGIN
    ALTER TABLE dbo.MPAV_Periodos ADD RowVersion ROWVERSION NOT NULL;
    PRINT 'MPAV_Periodos.RowVersion creada.';
END
ELSE
    PRINT 'MPAV_Periodos.RowVersion ya existe: nada que hacer.';

IF COL_LENGTH('dbo.MPAV_Periodos', 'SnapshotC4Hash') IS NULL
BEGIN
    ALTER TABLE dbo.MPAV_Periodos ADD SnapshotC4Hash VARCHAR(64) NULL;
    PRINT 'MPAV_Periodos.SnapshotC4Hash creada.';
END
ELSE
    PRINT 'MPAV_Periodos.SnapshotC4Hash ya existe: nada que hacer.';

IF COL_LENGTH('dbo.MPAV_Periodos', 'SnapshotC4CalculatedAt') IS NULL
BEGIN
    ALTER TABLE dbo.MPAV_Periodos ADD SnapshotC4CalculatedAt DATETIME2(3) NULL;
    PRINT 'MPAV_Periodos.SnapshotC4CalculatedAt creada.';
END
ELSE
    PRINT 'MPAV_Periodos.SnapshotC4CalculatedAt ya existe: nada que hacer.';

-- Sin órdenes negativos: los cancelados/rechazados se mueven a una banda positiva y quedan
-- fuera del índice único filtrado.
UPDATE dbo.MPAV_Bloques
SET [Order] = 1000000 + Id
WHERE [Order] < 0;

COMMIT TRANSACTION;
GO

IF EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_MPAV_Bloques_Periodo_Orden' AND object_id = OBJECT_ID(N'dbo.MPAV_Bloques')
)
BEGIN
    DROP INDEX UX_MPAV_Bloques_Periodo_Orden ON dbo.MPAV_Bloques;
    PRINT 'Índice anterior UX_MPAV_Bloques_Periodo_Orden eliminado.';
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_MPAV_Bloques_Vivos_Orden' AND object_id = OBJECT_ID(N'dbo.MPAV_Bloques')
)
BEGIN
    CREATE UNIQUE INDEX UX_MPAV_Bloques_Vivos_Orden
        ON dbo.MPAV_Bloques (PeriodId, [Order])
        WHERE State <> 'CANCELLED' AND State <> 'REJECTED';
    PRINT 'Índice filtrado UX_MPAV_Bloques_Vivos_Orden creado.';
END
ELSE
    PRINT 'UX_MPAV_Bloques_Vivos_Orden ya existe: nada que hacer.';
GO

-- ROLLBACK manual:
-- DROP INDEX UX_MPAV_Bloques_Vivos_Orden ON dbo.MPAV_Bloques;
-- CREATE UNIQUE INDEX UX_MPAV_Bloques_Periodo_Orden ON dbo.MPAV_Bloques (PeriodId, [Order]);
-- ALTER TABLE dbo.MPAV_Periodos DROP COLUMN SnapshotC4CalculatedAt;
-- ALTER TABLE dbo.MPAV_Periodos DROP COLUMN SnapshotC4Hash;
-- ALTER TABLE dbo.MPAV_Periodos DROP COLUMN RowVersion;
