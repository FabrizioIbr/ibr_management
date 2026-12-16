-- 3c-1: TTL y renovaciones de la suplantación.
-- Idempotente y transaccional. La columna usada por un CHECK se crea con ALTER y el CHECK va
-- en un lote aparte (EXEC) para que SQL Server no intente resolverla al compilar el batch.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Log_Impersonation', 'Renewals') IS NULL
    ALTER TABLE dbo.Log_Impersonation
        ADD Renewals int NOT NULL CONSTRAINT DF_Log_Impersonation_Renewals DEFAULT (0);

IF COL_LENGTH('dbo.Log_Impersonation', 'CloseReason') IS NULL
    ALTER TABLE dbo.Log_Impersonation
        ADD CloseReason nvarchar(20) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Log_Impersonation_CloseReason')
    EXEC('ALTER TABLE dbo.Log_Impersonation ADD CONSTRAINT CK_Log_Impersonation_CloseReason
          CHECK (CloseReason IS NULL OR CloseReason IN (''manual'', ''expirada'', ''huerfana''))');

COMMIT TRANSACTION;
