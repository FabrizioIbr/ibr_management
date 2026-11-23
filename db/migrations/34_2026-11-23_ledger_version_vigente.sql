-- 34: versión vigente del ledger de vacaciones (switch de publicación del asistente).
--
--   Vacaciones_LedgerFinal
--     + EsVigente BIT NOT NULL DEFAULT 1
--
--   El índice único pasa a ser FILTRADO por EsVigente = 1: se conserva el histórico
--   (EsVigente = 0) y solo puede haber una fila vigente por empleado × periodo × tipo.
--
-- Idempotente y transaccional. La app no migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Vacaciones_LedgerFinal', 'EsVigente') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_LedgerFinal
        ADD EsVigente BIT NOT NULL
            CONSTRAINT DF_Ledger_EsVigente DEFAULT (1);
END;

-- El índice único anterior no permitía convivir histórico y versión vigente.
-- Puede existir como UNIQUE CONSTRAINT (esquema original) o como índice filtrado (re-ejecución).
IF EXISTS (SELECT 1 FROM sys.key_constraints
           WHERE name = N'UX_Ledger_Empleado_Periodo_Tipo'
             AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'))
BEGIN
    EXEC sys.sp_executesql N'ALTER TABLE dbo.Vacaciones_LedgerFinal DROP CONSTRAINT UX_Ledger_Empleado_Periodo_Tipo;';
END
ELSE IF EXISTS (SELECT 1 FROM sys.indexes
                WHERE name = N'UX_Ledger_Empleado_Periodo_Tipo'
                  AND object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'))
BEGIN
    EXEC sys.sp_executesql N'DROP INDEX UX_Ledger_Empleado_Periodo_Tipo ON dbo.Vacaciones_LedgerFinal;';
END;

-- Se recrea filtrado por versión vigente (dinámico: la columna se creó en este mismo lote).
EXEC sys.sp_executesql N'
    CREATE UNIQUE NONCLUSTERED INDEX UX_Ledger_Empleado_Periodo_Tipo
        ON dbo.Vacaciones_LedgerFinal (EmployeeID, Periodo, Tipo)
        WHERE EsVigente = 1;';

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Ledger_EsVigente'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'))
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Ledger_EsVigente
            ON dbo.Vacaciones_LedgerFinal (EsVigente);';
END;

COMMIT TRANSACTION;
