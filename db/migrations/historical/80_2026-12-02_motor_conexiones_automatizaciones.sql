-- =============================================================================
-- Script:     80_2026-12-02_motor_conexiones_automatizaciones.sql
-- Objetivo:   robustez del planificador, resultados PartialSuccess/Failed,
--             control AutoRunEnabled, heartbeat y nuevos procesos internos.
-- Idempotente: sí (columnas/índices/tabla condicionales).
-- Transaccional: sí.
-- -----------------------------------------------------------------------------
-- NO ejecutar en Azure SQL sin autorización. Este script no se aplica solo:
-- la aplicación no migra el esquema.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- ---------------------------------------------------------------------------
-- 1. IntegrationEndpoints: AutoRunEnabled, RecoveryPolicy, LastFiredAt
-- ---------------------------------------------------------------------------
DECLARE @addedAutoRun BIT = 0;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'AutoRunEnabled') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints
        ADD AutoRunEnabled BIT NOT NULL
            CONSTRAINT DF_IntegrationEndpoints_AutoRunEnabled DEFAULT (1);
    SET @addedAutoRun = 1;
END;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'RecoveryPolicy') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints
        ADD RecoveryPolicy NVARCHAR(20) NOT NULL
            CONSTRAINT DF_IntegrationEndpoints_RecoveryPolicy DEFAULT (N'Latest');
END;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'LastFiredAt') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints ADD LastFiredAt DATETIME2 NULL;
END;

-- Inicialización coherente con la configuración anterior:
--   * con cron  -> ejecución automática habilitada (1)
--   * sin cron  -> solo manual (0)
-- Solo se aplica la primera vez que se agrega la columna para no pisar una
-- pausa administrativa posterior.
IF @addedAutoRun = 1
BEGIN
    UPDATE dbo.IntegrationEndpoints
    SET AutoRunEnabled = CASE WHEN CronExpression IS NULL THEN 0 ELSE 1 END;
    PRINT CONCAT('AutoRunEnabled inicializado. Filas: ', @@ROWCOUNT);
END;

-- Los envíos de correo no recuperan ocurrencias atrasadas.
UPDATE dbo.IntegrationEndpoints
SET RecoveryPolicy = N'None'
WHERE Code = N'vacation-alerts-send'
  AND RecoveryPolicy <> N'None';

-- ---------------------------------------------------------------------------
-- 2. IntegrationRuns: contador Failed y estado PartialSuccess
-- ---------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.IntegrationRuns', N'Failed') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationRuns
        ADD Failed INT NOT NULL
            CONSTRAINT DF_IntegrationRuns_Failed DEFAULT (0);
END;

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_IntegrationRuns_Status')
BEGIN
    ALTER TABLE dbo.IntegrationRuns DROP CONSTRAINT CK_IntegrationRuns_Status;
END;

ALTER TABLE dbo.IntegrationRuns WITH CHECK
    ADD CONSTRAINT CK_IntegrationRuns_Status
        CHECK (Status IN (N'Running', N'Success', N'PartialSuccess', N'Failed'));

-- ---------------------------------------------------------------------------
-- 3. Una sola corrida Running por endpoint (prevención atómica entre instancias)
-- ---------------------------------------------------------------------------
-- Cierra duplicados huérfanos antes de crear el índice. Conserva la corrida más
-- reciente en Running y marca el resto como Failed (ciclo de vida, no historial).
;WITH Duplicados AS
(
    SELECT RunID,
           ROW_NUMBER() OVER (PARTITION BY EndpointID ORDER BY StartedAt DESC, RunID DESC) AS rn
    FROM dbo.IntegrationRuns
    WHERE Status = N'Running'
)
UPDATE run
SET Status = N'Failed',
    FinishedAt = SYSUTCDATETIME(),
    ErrorMessage = N'Cerrada por migración: ejecución huérfana duplicada.'
FROM dbo.IntegrationRuns AS run
JOIN Duplicados AS dup ON dup.RunID = run.RunID
WHERE dup.rn > 1;

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'UX_IntegrationRuns_Running'
                 AND object_id = OBJECT_ID(N'dbo.IntegrationRuns'))
BEGIN
    CREATE UNIQUE INDEX UX_IntegrationRuns_Running
        ON dbo.IntegrationRuns(EndpointID)
        WHERE Status = N'Running';
END;

-- ---------------------------------------------------------------------------
-- 4. Heartbeat del planificador (fila única)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationSchedulerHeartbeat', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationSchedulerHeartbeat
    (
        Id          INT NOT NULL CONSTRAINT PK_IntegrationSchedulerHeartbeat PRIMARY KEY,
        InstanceId  NVARCHAR(150) NOT NULL,
        StartedAt   DATETIME2 NOT NULL,
        LastTickAt  DATETIME2 NOT NULL,
        UpdatedAt   DATETIME2 NULL
    );
END;

-- ---------------------------------------------------------------------------
-- 5. Nombre visible de la sección del portal
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.PortalSections', N'U') IS NOT NULL
BEGIN
    UPDATE dbo.PortalSections
    SET Title = N'Procesos y automatizaciones'
    WHERE Route = N'/admin/endpoints'
      AND Title <> N'Procesos y automatizaciones';
END;

-- ---------------------------------------------------------------------------
-- 6. Nuevos procesos internos, desactivados automáticamente por defecto
-- ---------------------------------------------------------------------------
DECLARE @InternalConnectionID INT =
    (SELECT TOP (1) ConnectionID
     FROM dbo.IntegrationConnections
     WHERE Provider = N'Internal'
     ORDER BY ConnectionID);

IF @InternalConnectionID IS NULL
BEGIN
    INSERT INTO dbo.IntegrationConnections (ConnectionName, Provider, BaseUrl, AuthType, SecretKey, IsEnabled)
    VALUES (N'Sistema (interno)', N'Internal', N'internal://procesos', N'None', N'', 1);
    SET @InternalConnectionID = SCOPE_IDENTITY();
END;

-- Generación de alertas: genera alertas y outbox, nunca envía correos.
IF NOT EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = N'vacation-alerts-generate')
BEGIN
    INSERT INTO dbo.IntegrationEndpoints
        (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AutoRunEnabled,
         AllowManualRun, RecoveryPolicy, PageSize, CreatedAt)
    VALUES
        (@InternalConnectionID, N'vacation-alerts-generate', N'/alerts/generate',
         N'0 6 1 * *', N'America/Lima', 1, 0, 1, N'Latest', 100, SYSUTCDATETIME());
END;

-- Envío de advertencias: sin recuperación de atrasos y sin ejecución manual
-- hasta completar validación y autorización empresarial.
IF NOT EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = N'vacation-alerts-send')
BEGIN
    INSERT INTO dbo.IntegrationEndpoints
        (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AutoRunEnabled,
         AllowManualRun, RecoveryPolicy, PageSize, CreatedAt)
    VALUES
        (@InternalConnectionID, N'vacation-alerts-send', N'/alerts/send',
         N'0 7 * * 1', N'America/Lima', 1, 0, 0, N'None', 100, SYSUTCDATETIME());
END;

-- Sincronización de expedientes de cese: reutiliza CesesAutoSyncService.
IF NOT EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = N'ceses-autosync')
BEGIN
    INSERT INTO dbo.IntegrationEndpoints
        (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AutoRunEnabled,
         AllowManualRun, RecoveryPolicy, PageSize, CreatedAt)
    VALUES
        (@InternalConnectionID, N'ceses-autosync', N'/ceses/autosync',
         N'0 * * * *', N'America/Lima', 1, 0, 1, N'Latest', 100, SYSUTCDATETIME());
END;

COMMIT TRANSACTION;

SELECT Code, CronExpression, IsEnabled, AutoRunEnabled, AllowManualRun, RecoveryPolicy
FROM dbo.IntegrationEndpoints
ORDER BY ConnectionID, Code;
