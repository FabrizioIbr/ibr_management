-- =============================================================================
-- Script:     86_2026-12-06_orquestacion_flujos.sql
-- Objetivo:   modelo de datos del motor de orquestación: flujos, pasos,
--             ejecuciones de flujo y vínculo con las corridas individuales.
-- Idempotente: sí (creación condicional de tablas, índices y CHECK).
-- Transaccional: sí.
-- -----------------------------------------------------------------------------
-- NO ejecutar en Azure SQL sin autorización. Este script no se aplica solo:
-- la aplicación no migra el esquema. Fase 1: solo modelo de datos.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- ---------------------------------------------------------------------------
-- 1. IntegrationRuns: nuevo origen "Flow" para ejecuciones internas de un flujo
--    (se diferencia de Cron/Manual sin relajar las validaciones del runner).
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationRuns', N'U') IS NOT NULL
BEGIN
    IF EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_IntegrationRuns_Trigger'
                 AND parent_object_id = OBJECT_ID(N'dbo.IntegrationRuns'))
    BEGIN
        ALTER TABLE dbo.IntegrationRuns DROP CONSTRAINT CK_IntegrationRuns_Trigger;
    END;

    ALTER TABLE dbo.IntegrationRuns WITH CHECK
        ADD CONSTRAINT CK_IntegrationRuns_Trigger
            CHECK (TriggerType IN (N'Cron', N'Manual', N'Flow'));
END;

-- ---------------------------------------------------------------------------
-- 2. IntegrationFlows
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationFlows', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationFlows
    (
        FlowID                       INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_IntegrationFlows PRIMARY KEY,
        Name                         NVARCHAR(150) NOT NULL,
        Description                  NVARCHAR(500) NULL,
        IsEnabled                    BIT NOT NULL
            CONSTRAINT DF_IntegrationFlows_IsEnabled DEFAULT (1),
        AutoRunEnabled               BIT NOT NULL
            CONSTRAINT DF_IntegrationFlows_AutoRunEnabled DEFAULT (0),
        AllowManualRun               BIT NOT NULL
            CONSTRAINT DF_IntegrationFlows_AllowManualRun DEFAULT (1),
        CronExpression               NVARCHAR(50) NULL,
        TimeZoneId                   NVARCHAR(50) NOT NULL
            CONSTRAINT DF_IntegrationFlows_TimeZoneId DEFAULT (N'America/Lima'),
        RecoveryPolicy               NVARCHAR(20) NOT NULL
            CONSTRAINT DF_IntegrationFlows_RecoveryPolicy DEFAULT (N'Latest'),
        FailurePolicy                NVARCHAR(20) NOT NULL
            CONSTRAINT DF_IntegrationFlows_FailurePolicy DEFAULT (N'Stop'),
        DefaultContinuationCondition NVARCHAR(30) NOT NULL
            CONSTRAINT DF_IntegrationFlows_Continuation DEFAULT (N'SuccessOnly'),
        MaxRetries                   INT NOT NULL
            CONSTRAINT DF_IntegrationFlows_MaxRetries DEFAULT (0),
        RetryDelaySeconds            INT NOT NULL
            CONSTRAINT DF_IntegrationFlows_RetryDelay DEFAULT (0),
        TimeoutSeconds               INT NULL,
        LastFiredAt                  DATETIME2 NULL,
        CreatedAt                    DATETIME2 NOT NULL
            CONSTRAINT DF_IntegrationFlows_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt                    DATETIME2 NULL,
        CONSTRAINT CK_IntegrationFlows_FailurePolicy
            CHECK (FailurePolicy IN (N'Stop', N'Continue')),
        CONSTRAINT CK_IntegrationFlows_ContinuationCondition
            CHECK (DefaultContinuationCondition IN (N'SuccessOnly', N'SuccessOrPartialSuccess', N'Always')),
        CONSTRAINT CK_IntegrationFlows_RecoveryPolicy
            CHECK (RecoveryPolicy IN (N'None', N'Latest')),
        CONSTRAINT CK_IntegrationFlows_MaxRetries
            CHECK (MaxRetries >= 0),
        CONSTRAINT CK_IntegrationFlows_RetryDelay
            CHECK (RetryDelaySeconds >= 0),
        CONSTRAINT CK_IntegrationFlows_Timeout
            CHECK (TimeoutSeconds IS NULL OR TimeoutSeconds > 0)
    );

    CREATE UNIQUE INDEX UQ_IntegrationFlows_Name
        ON dbo.IntegrationFlows(Name);
END;

-- ---------------------------------------------------------------------------
-- 3. IntegrationFlowSteps
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationFlowSteps', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationFlowSteps
    (
        FlowStepID            INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_IntegrationFlowSteps PRIMARY KEY,
        FlowID                INT NOT NULL,
        EndpointID            INT NOT NULL,
        StepOrder             INT NOT NULL,
        DependsOnStepID       INT NULL,
        DependsOnFlowID       INT NULL,
        IsEnabled             BIT NOT NULL
            CONSTRAINT DF_IntegrationFlowSteps_IsEnabled DEFAULT (1),
        ContinuationCondition NVARCHAR(30) NULL,
        MaxRetries            INT NULL,
        RetryDelaySeconds     INT NULL,
        TimeoutSeconds        INT NULL,
        CreatedAt             DATETIME2 NOT NULL
            CONSTRAINT DF_IntegrationFlowSteps_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt             DATETIME2 NULL,
        CONSTRAINT CK_IntegrationFlowSteps_ContinuationCondition
            CHECK (ContinuationCondition IS NULL
                   OR ContinuationCondition IN (N'SuccessOnly', N'SuccessOrPartialSuccess', N'Always')),
        CONSTRAINT CK_IntegrationFlowSteps_StepOrder
            CHECK (StepOrder > 0),
        CONSTRAINT CK_IntegrationFlowSteps_MaxRetries
            CHECK (MaxRetries IS NULL OR MaxRetries >= 0),
        CONSTRAINT CK_IntegrationFlowSteps_RetryDelay
            CHECK (RetryDelaySeconds IS NULL OR RetryDelaySeconds >= 0),
        CONSTRAINT CK_IntegrationFlowSteps_Timeout
            CHECK (TimeoutSeconds IS NULL OR TimeoutSeconds > 0),
        CONSTRAINT CK_IntegrationFlowSteps_NoSelfDependency
            CHECK (DependsOnStepID IS NULL OR DependsOnStepID <> FlowStepID),
        CONSTRAINT CK_IntegrationFlowSteps_DependsOnFlow
            CHECK (DependsOnFlowID IS NULL OR DependsOnFlowID = FlowID),
        CONSTRAINT CK_IntegrationFlowSteps_DependsOnPair
            CHECK ((DependsOnStepID IS NULL AND DependsOnFlowID IS NULL)
                   OR (DependsOnStepID IS NOT NULL AND DependsOnFlowID IS NOT NULL)),
        CONSTRAINT FK_IntegrationFlowSteps_Flows
            FOREIGN KEY (FlowID) REFERENCES dbo.IntegrationFlows(FlowID) ON DELETE CASCADE,
        CONSTRAINT FK_IntegrationFlowSteps_Endpoints
            FOREIGN KEY (EndpointID) REFERENCES dbo.IntegrationEndpoints(EndpointID)
    );

    CREATE UNIQUE INDEX UQ_IntegrationFlowSteps_Flow_Order
        ON dbo.IntegrationFlowSteps(FlowID, StepOrder);

    CREATE UNIQUE INDEX UQ_IntegrationFlowSteps_Flow_Endpoint
        ON dbo.IntegrationFlowSteps(FlowID, EndpointID);

    -- Clave alterna necesaria para la FK compuesta de la auto-referencia.
    CREATE UNIQUE INDEX UQ_IntegrationFlowSteps_Flow_Step
        ON dbo.IntegrationFlowSteps(FlowID, FlowStepID);

    CREATE INDEX IX_IntegrationFlowSteps_DependsOn
        ON dbo.IntegrationFlowSteps(DependsOnFlowID, DependsOnStepID);

    -- FK compuesta: la dependencia debe pertenecer al mismo flujo.
    ALTER TABLE dbo.IntegrationFlowSteps WITH CHECK
        ADD CONSTRAINT FK_IntegrationFlowSteps_DependsOn
            FOREIGN KEY (DependsOnFlowID, DependsOnStepID)
            REFERENCES dbo.IntegrationFlowSteps(FlowID, FlowStepID);
END;

-- ---------------------------------------------------------------------------
-- 4. IntegrationFlowRuns
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationFlowRuns', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationFlowRuns
    (
        FlowRunID            INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_IntegrationFlowRuns PRIMARY KEY,
        FlowID               INT NOT NULL,
        FlowName             NVARCHAR(150) NOT NULL,
        TriggerType          NVARCHAR(10) NOT NULL,
        TriggeredByUserID    INT NULL,
        Status               NVARCHAR(15) NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Status DEFAULT (N'Running'),
        StartedAt            DATETIME2 NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_StartedAt DEFAULT (SYSUTCDATETIME()),
        FinishedAt           DATETIME2 NULL,
        TotalSteps           INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Total DEFAULT (0),
        SucceededSteps       INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Succeeded DEFAULT (0),
        PartialSuccessSteps  INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Partial DEFAULT (0),
        FailedSteps          INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Failed DEFAULT (0),
        SkippedSteps         INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRuns_Skipped DEFAULT (0),
        ErrorMessage         NVARCHAR(1000) NULL,
        CONSTRAINT CK_IntegrationFlowRuns_Trigger
            CHECK (TriggerType IN (N'Cron', N'Manual', N'Flow')),
        CONSTRAINT CK_IntegrationFlowRuns_Status
            CHECK (Status IN (N'Running', N'Success', N'PartialSuccess', N'Failed', N'Aborted')),
        CONSTRAINT FK_IntegrationFlowRuns_Flows
            FOREIGN KEY (FlowID) REFERENCES dbo.IntegrationFlows(FlowID),
        CONSTRAINT FK_IntegrationFlowRuns_Users
            FOREIGN KEY (TriggeredByUserID) REFERENCES dbo.Users(UserID) ON DELETE SET NULL
    );

    CREATE INDEX IX_IntegrationFlowRuns_Flow_StartedAt
        ON dbo.IntegrationFlowRuns(FlowID, StartedAt DESC);

    -- Una sola ejecución Running por flujo: evita solapamientos entre instancias.
    CREATE UNIQUE INDEX UX_IntegrationFlowRuns_Running
        ON dbo.IntegrationFlowRuns(FlowID)
        WHERE Status = N'Running';
END;

-- ---------------------------------------------------------------------------
-- 5. IntegrationFlowRunSteps (vínculo con IntegrationRuns)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.IntegrationFlowRunSteps', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationFlowRunSteps
    (
        FlowRunStepID       INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_IntegrationFlowRunSteps PRIMARY KEY,
        FlowRunID           INT NOT NULL,
        FlowStepID          INT NULL,
        EndpointID          INT NOT NULL,
        StepOrder           INT NOT NULL,
        EndpointCode        NVARCHAR(50) NOT NULL,
        EndpointDisplayName NVARCHAR(150) NULL,
        Attempt             INT NOT NULL
            CONSTRAINT DF_IntegrationFlowRunSteps_Attempt DEFAULT (1),
        Status              NVARCHAR(20) NOT NULL
            CONSTRAINT DF_IntegrationFlowRunSteps_Status DEFAULT (N'Pending'),
        StartedAt           DATETIME2 NULL,
        FinishedAt          DATETIME2 NULL,
        IntegrationRunID    INT NULL,
        ErrorMessage        NVARCHAR(1000) NULL,
        CONSTRAINT CK_IntegrationFlowRunSteps_Status
            CHECK (Status IN (N'Pending', N'Running', N'Success', N'PartialSuccess',
                              N'Failed', N'TimedOut', N'Skipped', N'Retrying')),
        CONSTRAINT CK_IntegrationFlowRunSteps_StepOrder
            CHECK (StepOrder > 0),
        CONSTRAINT CK_IntegrationFlowRunSteps_Attempt
            CHECK (Attempt >= 1),
        CONSTRAINT FK_IntegrationFlowRunSteps_Runs
            FOREIGN KEY (FlowRunID) REFERENCES dbo.IntegrationFlowRuns(FlowRunID) ON DELETE CASCADE,
        CONSTRAINT FK_IntegrationFlowRunSteps_FlowSteps
            FOREIGN KEY (FlowStepID) REFERENCES dbo.IntegrationFlowSteps(FlowStepID) ON DELETE SET NULL,
        CONSTRAINT FK_IntegrationFlowRunSteps_Endpoints
            FOREIGN KEY (EndpointID) REFERENCES dbo.IntegrationEndpoints(EndpointID),
        CONSTRAINT FK_IntegrationFlowRunSteps_IntegrationRuns
            FOREIGN KEY (IntegrationRunID) REFERENCES dbo.IntegrationRuns(RunID) ON DELETE SET NULL
    );

    CREATE UNIQUE INDEX UQ_IntegrationFlowRunSteps_Run_Order_Attempt
        ON dbo.IntegrationFlowRunSteps(FlowRunID, StepOrder, Attempt);
END;

COMMIT TRANSACTION;

-- Verificación posterior (solo lectura).
SELECT name, type_desc
FROM sys.objects
WHERE name IN (N'IntegrationFlows', N'IntegrationFlowSteps', N'IntegrationFlowRuns', N'IntegrationFlowRunSteps')
ORDER BY name;
