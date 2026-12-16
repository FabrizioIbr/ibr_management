/* ============================================================================
   Fase 6 · Adaptación aditiva de las tablas Temp al esquema Ledger V2.
   No publica aperturas, no carga datos y no modifica las tablas oficiales.
   Reutiliza el staging existente (47/49) sin crear infraestructura duplicada.
   No depende de la migración 83: solo altera tablas Temp y no toca tablas
   oficiales. Puede aplicarse antes de 83 para cargar candidatos en staging.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD EarningPeriodId NVARCHAR(40) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'PostingKey') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD PostingKey NVARCHAR(200) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'ReversalOfMovementId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD ReversalOfMovementId INT NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'SourceSystem') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD SourceSystem VARCHAR(30) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'SourceRecordKey') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD SourceRecordKey NVARCHAR(200) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'SourceHash') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD SourceHash VARCHAR(64) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'OpeningRunId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD OpeningRunId INT NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'Confianza') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD Confianza VARCHAR(10) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'EstadoRevision') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos_Temp ADD EstadoRevision VARCHAR(30) NULL;
GO

IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD EarningPeriodId NVARCHAR(40) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'OpeningRunId') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD OpeningRunId INT NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'SourceHash') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD SourceHash VARCHAR(64) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'Confianza') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD Confianza VARCHAR(10) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'ReservasAprobadas') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD ReservasAprobadas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Reservas DEFAULT (0);
GO
IF COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'Suspense') IS NULL
    ALTER TABLE dbo.Vacaciones_LedgerFinal_Temp ADD Suspense DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Suspense DEFAULT (0);
GO

IF COL_LENGTH('dbo.Solicitud_Asignaciones_Temp', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Solicitud_Asignaciones_Temp ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Solicitud_Asignaciones_Temp', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Solicitud_Asignaciones_Temp ADD EarningPeriodId NVARCHAR(40) NULL;
GO

IF COL_LENGTH('dbo.Convenios_Acumulacion_Temp', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Convenios_Acumulacion_Temp ADD VinculoLaboralId NVARCHAR(80) NULL;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Mov_Temp_Vinculo_Periodo_Bolsa'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos_Temp'))
BEGIN
    CREATE INDEX IX_Mov_Temp_Vinculo_Periodo_Bolsa
        ON dbo.Vacaciones_Movimientos_Temp (VinculoLaboralId, Periodo, Bolsa);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Mov_Temp_PostingKey'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos_Temp'))
BEGIN
    CREATE UNIQUE INDEX UX_Mov_Temp_PostingKey
        ON dbo.Vacaciones_Movimientos_Temp (PostingKey)
        WHERE PostingKey IS NOT NULL;
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Ledger_Temp_Vinculo_Periodo'
      AND object_id = OBJECT_ID('dbo.Vacaciones_LedgerFinal_Temp'))
BEGIN
    CREATE INDEX IX_Ledger_Temp_Vinculo_Periodo
        ON dbo.Vacaciones_LedgerFinal_Temp (VinculoLaboralId, Periodo);
END
GO

COMMIT TRANSACTION;
GO

/* Verificación de solo lectura posterior. */
SELECT
    COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'VinculoLaboralId') AS MovTemp_Vinculo,
    COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'PostingKey') AS MovTemp_PostingKey,
    COL_LENGTH('dbo.Vacaciones_Movimientos_Temp', 'OpeningRunId') AS MovTemp_OpeningRun,
    COL_LENGTH('dbo.Vacaciones_LedgerFinal_Temp', 'VinculoLaboralId') AS LedgerTemp_Vinculo,
    COL_LENGTH('dbo.Solicitud_Asignaciones_Temp', 'VinculoLaboralId') AS AsigTemp_Vinculo,
    COL_LENGTH('dbo.Convenios_Acumulacion_Temp', 'VinculoLaboralId') AS ConvTemp_Vinculo;
GO
