/* ============================================================================
   Apertura oficial V2 · migración ADITIVA.
   Agrega dimensiones de apertura y trazabilidad que 83 no cubre.
   No promueve datos ni modifica filas existentes.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'Confianza') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD Confianza VARCHAR(10) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'EstadoRevision') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD EstadoRevision VARCHAR(30) NULL;
GO

IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD EarningPeriodId NVARCHAR(40) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'OpeningRunId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD OpeningRunId INT NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'ReservasAprobadas') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD ReservasAprobadas DECIMAL(10,2) NOT NULL
        CONSTRAINT DF_Ledger_Oficial_Reservas DEFAULT (0);
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'Suspense') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD Suspense DECIMAL(10,2) NOT NULL
        CONSTRAINT DF_Ledger_Oficial_Suspense DEFAULT (0);
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'Confianza') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal ADD Confianza VARCHAR(10) NULL;
GO

IF COL_LENGTH('dbo.Solicitud_Asignaciones', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Solicitud_Asignaciones ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Solicitud_Asignaciones', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Solicitud_Asignaciones ADD EarningPeriodId NVARCHAR(40) NULL;
GO

IF OBJECT_ID('dbo.Vacaciones_Apertura_Reemplazos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Apertura_Reemplazos
    (
        ReemplazoID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Apertura_Reemplazos PRIMARY KEY,
        OpeningRunId INT NOT NULL,
        MovimientoID INT NULL,
        LedgerID INT NULL,
        Tipo VARCHAR(20) NOT NULL,
        CreadoEl DATETIME2 NOT NULL CONSTRAINT DF_Apertura_Reemplazos_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_Apertura_Reemplazos_Tipo CHECK (Tipo IN ('Movimiento','Ledger')),
        CONSTRAINT CK_Apertura_Reemplazos_Referencia CHECK (
            (Tipo = 'Movimiento' AND MovimientoID IS NOT NULL AND LedgerID IS NULL)
            OR (Tipo = 'Ledger' AND LedgerID IS NOT NULL AND MovimientoID IS NULL))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Mov_OpeningRun'
               AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
    CREATE INDEX IX_Mov_OpeningRun ON dbo.Vacaciones_Movimientos (OpeningRunId, Estado);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Ledger_OpeningRun'
               AND object_id = OBJECT_ID('dbo.Vacaciones_LedgerFinal'))
    CREATE INDEX IX_Ledger_OpeningRun ON dbo.Vacaciones_LedgerFinal (OpeningRunId, EsVigente);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Ledger_Vinculo_Periodo'
               AND object_id = OBJECT_ID('dbo.Vacaciones_LedgerFinal'))
    CREATE INDEX IX_Ledger_Vinculo_Periodo ON dbo.Vacaciones_LedgerFinal (VinculoLaboralId, Periodo);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Apertura_Reemplazo_Movimiento'
               AND object_id = OBJECT_ID('dbo.Vacaciones_Apertura_Reemplazos'))
    CREATE UNIQUE INDEX UX_Apertura_Reemplazo_Movimiento
        ON dbo.Vacaciones_Apertura_Reemplazos (OpeningRunId, MovimientoID)
        WHERE MovimientoID IS NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Apertura_Reemplazo_Ledger'
               AND object_id = OBJECT_ID('dbo.Vacaciones_Apertura_Reemplazos'))
    CREATE UNIQUE INDEX UX_Apertura_Reemplazo_Ledger
        ON dbo.Vacaciones_Apertura_Reemplazos (OpeningRunId, LedgerID)
        WHERE LedgerID IS NOT NULL;
GO

COMMIT TRANSACTION;
GO

SELECT
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'Confianza') AS Mov_Confianza,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'EstadoRevision') AS Mov_EstadoRevision,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'VinculoLaboralId') AS Ledger_Vinculo,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'EarningPeriodId') AS Ledger_Earning,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'OpeningRunId') AS Ledger_OpeningRun,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'ReservasAprobadas') AS Ledger_Reservas,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'Suspense') AS Ledger_Suspense,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'Confianza') AS Ledger_Confianza,
    COL_LENGTH('dbo.Solicitud_Asignaciones', 'VinculoLaboralId') AS Asig_Vinculo,
    COL_LENGTH('dbo.Solicitud_Asignaciones', 'EarningPeriodId') AS Asig_Earning,
    OBJECT_ID('dbo.Vacaciones_Apertura_Reemplazos') AS Reemplazos;
GO
