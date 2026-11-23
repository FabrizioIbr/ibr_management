-- 2026-11-02: configuración y bitácora de integraciones externas (Buk y las que vengan).
--   IntegrationConnections  a dónde apuntar y el NOMBRE de la clave del token (nunca el token).
--   IntegrationEndpoints    recurso + programación cron; Code enlaza la fila con el job en C#.
--   IntegrationRuns         historial de ejecuciones con conteos y error.
-- Fechas en UTC (SYSUTCDATETIME): tablas nuevas, así que siguen la política de auditoría en UTC.
-- Idempotente: se puede volver a ejecutar sin efecto.

IF OBJECT_ID(N'IntegrationConnections', N'U') IS NULL
BEGIN
    CREATE TABLE IntegrationConnections (
        ConnectionID    INT IDENTITY(1,1) CONSTRAINT PK_IntegrationConnections PRIMARY KEY,
        ConnectionName  NVARCHAR(100) NOT NULL,          -- 'Buk Principal'
        Provider        NVARCHAR(50)  NOT NULL,          -- 'Buk'
        BaseUrl         NVARCHAR(300) NOT NULL,
        AuthHeaderName  NVARCHAR(50)  NULL,              -- header donde viaja el token
        SecretKey       NVARCHAR(200) NOT NULL,          -- NOMBRE de la clave, nunca el token
        IsEnabled       BIT NOT NULL CONSTRAINT DF_IntegrationConnections_IsEnabled DEFAULT 1,
        CreatedAt       DATETIME2 NOT NULL CONSTRAINT DF_IntegrationConnections_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt       DATETIME2 NULL,
        CONSTRAINT UQ_IntegrationConnections_Name UNIQUE (ConnectionName)
    );
END
GO

IF OBJECT_ID(N'IntegrationEndpoints', N'U') IS NULL
BEGIN
    CREATE TABLE IntegrationEndpoints (
        EndpointID      INT IDENTITY(1,1) CONSTRAINT PK_IntegrationEndpoints PRIMARY KEY,
        ConnectionID    INT NOT NULL,
        Code            NVARCHAR(50)  NOT NULL,          -- 'employees', 'vacations' (enlaza con el job en C#)
        Path            NVARCHAR(200) NOT NULL,
        CronExpression  NVARCHAR(50)  NULL,              -- NULL = solo manual
        TimeZoneId      NVARCHAR(50)  NOT NULL CONSTRAINT DF_IntegrationEndpoints_TimeZoneId DEFAULT 'America/Lima',
        IsEnabled       BIT NOT NULL CONSTRAINT DF_IntegrationEndpoints_IsEnabled DEFAULT 1,
        AllowManualRun  BIT NOT NULL CONSTRAINT DF_IntegrationEndpoints_AllowManualRun DEFAULT 1,
        PageSize        INT NOT NULL CONSTRAINT DF_IntegrationEndpoints_PageSize DEFAULT 100,
        SettingsJson    NVARCHAR(MAX) NULL,              -- opciones propias del endpoint
        CreatedAt       DATETIME2 NOT NULL CONSTRAINT DF_IntegrationEndpoints_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt       DATETIME2 NULL,
        CONSTRAINT FK_IntegrationEndpoints_Connections
            FOREIGN KEY (ConnectionID) REFERENCES IntegrationConnections(ConnectionID),
        CONSTRAINT UQ_IntegrationEndpoints_ConnCode UNIQUE (ConnectionID, Code)
    );
END
GO

IF OBJECT_ID(N'IntegrationRuns', N'U') IS NULL
BEGIN
    CREATE TABLE IntegrationRuns (
        RunID             INT IDENTITY(1,1) CONSTRAINT PK_IntegrationRuns PRIMARY KEY,
        EndpointID        INT NOT NULL,
        TriggerType       NVARCHAR(10) NOT NULL,         -- 'Cron' | 'Manual'
        TriggeredByUserID INT NULL,                      -- NULL si fue cron
        Status            NVARCHAR(15) NOT NULL,         -- 'Running' | 'Success' | 'Failed'
        StartedAt         DATETIME2 NOT NULL CONSTRAINT DF_IntegrationRuns_StartedAt DEFAULT SYSUTCDATETIME(),
        FinishedAt        DATETIME2 NULL,
        Fetched           INT NOT NULL CONSTRAINT DF_IntegrationRuns_Fetched   DEFAULT 0,
        Inserted          INT NOT NULL CONSTRAINT DF_IntegrationRuns_Inserted  DEFAULT 0,
        Updated           INT NOT NULL CONSTRAINT DF_IntegrationRuns_Updated   DEFAULT 0,
        Unchanged         INT NOT NULL CONSTRAINT DF_IntegrationRuns_Unchanged DEFAULT 0,
        Missing           INT NOT NULL CONSTRAINT DF_IntegrationRuns_Missing   DEFAULT 0,
        ErrorMessage      NVARCHAR(1000) NULL,
        CONSTRAINT FK_IntegrationRuns_Endpoints FOREIGN KEY (EndpointID) REFERENCES IntegrationEndpoints(EndpointID),
        CONSTRAINT FK_IntegrationRuns_Users FOREIGN KEY (TriggeredByUserID) REFERENCES Users(UserID),
        CONSTRAINT CK_IntegrationRuns_Trigger CHECK (TriggerType IN ('Cron','Manual')),
        CONSTRAINT CK_IntegrationRuns_Status  CHECK (Status IN ('Running','Success','Failed'))
    );
END
GO

-- Consulta habitual: las últimas ejecuciones de un endpoint.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_IntegrationRuns_Endpoint_StartedAt' AND object_id = OBJECT_ID(N'IntegrationRuns'))
    CREATE INDEX IX_IntegrationRuns_Endpoint_StartedAt ON IntegrationRuns(EndpointID, StartedAt DESC);
GO
