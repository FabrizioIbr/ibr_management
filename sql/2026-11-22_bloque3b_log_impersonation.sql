-- 2026-11-22: 3B — resolución de cuenta y origen en la auditoría de suplantación.
--
-- Añade a Log_Impersonation:
--   ResolvedAppUserID / ResolvedEmployeeID  cuenta y vínculo realmente resueltos.
--   ResolutionMode                          Exact | SamePerson (NULL si no aplica).
--   Ip                                      IP de origen del inicio.
-- Sin claves foráneas: la auditoría debe sobrevivir al borrado de cuentas/empleados.
--
-- Idempotente y transaccional.

SET NOCOUNT ON;

BEGIN TRANSACTION;

BEGIN TRY
    IF COL_LENGTH('dbo.Log_Impersonation', 'ResolvedAppUserID') IS NULL
        ALTER TABLE dbo.Log_Impersonation ADD ResolvedAppUserID INT NULL;

    IF COL_LENGTH('dbo.Log_Impersonation', 'ResolvedEmployeeID') IS NULL
        ALTER TABLE dbo.Log_Impersonation ADD ResolvedEmployeeID INT NULL;

    IF COL_LENGTH('dbo.Log_Impersonation', 'ResolutionMode') IS NULL
        ALTER TABLE dbo.Log_Impersonation ADD ResolutionMode VARCHAR(20) NULL;

    IF COL_LENGTH('dbo.Log_Impersonation', 'Ip') IS NULL
        ALTER TABLE dbo.Log_Impersonation ADD Ip VARCHAR(45) NULL;

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Log_Impersonation_ResolutionMode')
        ALTER TABLE dbo.Log_Impersonation
            ADD CONSTRAINT CK_Log_Impersonation_ResolutionMode
                CHECK (ResolutionMode IS NULL OR ResolutionMode IN ('Exact', 'SamePerson'));

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;

---------------------------------------------------------------------------------------------------
-- Verificación posterior (solo lectura)
---------------------------------------------------------------------------------------------------
-- SELECT COLUMN_NAME FROM sys.columns
-- WHERE object_id = OBJECT_ID('dbo.Log_Impersonation')
--   AND COLUMN_NAME IN ('ResolvedAppUserID','ResolvedEmployeeID','ResolutionMode','Ip');
