-- 2026-11-22: BLOQUE 2 — sync de empleados tolerante a fallos.
--
--  1. Empleados.MissingSyncs  ausencias consecutivas en employees/active. Al llegar a
--                             Buk:MissingSyncsBeforeInactive (3) se inactiva el vínculo.
--  2. IX_Empleados_PersonID   reconocimiento de la persona entre vínculos (reconciliación por
--                             PersonID y resolución de cuenta del bloque 1).
--  3. SyncBukLog              bitácora por corrida: contadores + anomalías (una por línea).
--
-- Idempotente y transaccional. Ejecutar antes del build que usa el modelo nuevo.

SET NOCOUNT ON;

BEGIN TRANSACTION;

BEGIN TRY
    -- 1. MissingSyncs
    IF COL_LENGTH('dbo.Empleados', 'MissingSyncs') IS NULL
        ALTER TABLE dbo.Empleados
            ADD MissingSyncs INT NOT NULL
                CONSTRAINT DF_Empleados_MissingSyncs DEFAULT (0);

    -- 2. Índice por persona
    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = 'IX_Empleados_PersonID' AND object_id = OBJECT_ID('dbo.Empleados'))
        CREATE NONCLUSTERED INDEX IX_Empleados_PersonID
            ON dbo.Empleados (PersonID)
            INCLUDE (CompanyID, Status);

    -- 3. Bitácora del sync
    IF OBJECT_ID('dbo.SyncBukLog', 'U') IS NULL
    BEGIN
        CREATE TABLE dbo.SyncBukLog
        (
            SyncBukLogID      INT IDENTITY(1, 1) NOT NULL
                CONSTRAINT PK_SyncBukLog PRIMARY KEY,
            ConnectionID      INT NULL,
            StartedAt         DATETIME2(0) NOT NULL,
            FinishedAt        DATETIME2(0) NULL,
            Status            VARCHAR(20) NOT NULL,
            EmployeesRead     INT NOT NULL CONSTRAINT DF_SyncBukLog_EmployeesRead DEFAULT (0),
            EmployeesCreated  INT NOT NULL CONSTRAINT DF_SyncBukLog_EmployeesCreated DEFAULT (0),
            EmployeesUpdated  INT NOT NULL CONSTRAINT DF_SyncBukLog_EmployeesUpdated DEFAULT (0),
            UsersCreated      INT NOT NULL CONSTRAINT DF_SyncBukLog_UsersCreated DEFAULT (0),
            MissingPending    INT NOT NULL CONSTRAINT DF_SyncBukLog_MissingPending DEFAULT (0),
            Deactivated       INT NOT NULL CONSTRAINT DF_SyncBukLog_Deactivated DEFAULT (0),
            PersonReconciled  INT NOT NULL CONSTRAINT DF_SyncBukLog_PersonReconciled DEFAULT (0),
            Alerts            INT NOT NULL CONSTRAINT DF_SyncBukLog_Alerts DEFAULT (0),
            Detail            NVARCHAR(MAX) NULL,
            CONSTRAINT CK_SyncBukLog_Status
                CHECK (Status IN ('En curso', 'Completado', 'Abortado', 'Error'))
        );

        CREATE NONCLUSTERED INDEX IX_SyncBukLog_StartedAt
            ON dbo.SyncBukLog (StartedAt DESC);
    END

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
-- SELECT COL_LENGTH('dbo.Empleados', 'MissingSyncs');                  -- 4
-- SELECT name FROM sys.indexes WHERE name = 'IX_Empleados_PersonID';    -- 1 fila
-- SELECT TOP (10) * FROM dbo.SyncBukLog ORDER BY StartedAt DESC;
