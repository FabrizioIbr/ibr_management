-- =============================================================================
-- Script:     67_2026-11-29_planificacion_envios.sql
-- Objetivo:   Registro independiente de envíos de planificación al colaborador,
--             snapshot por plan y evidencia antes/después de conciliaciones.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-29
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (OBJECT_ID / COL_LENGTH / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: ejecutar ANTES del build que usa estas entidades.
-- No toca las tablas del motor ni los estados oficiales de Buk.
--
-- ROLLBACK (ejecutar a mano solo si hay que revertir):
--   BEGIN TRAN;
--   IF OBJECT_ID(N'dbo.Planificacion_Envios_Detalle', N'U') IS NOT NULL
--       DROP TABLE dbo.Planificacion_Envios_Detalle;
--   IF OBJECT_ID(N'dbo.Planificacion_Envios', N'U') IS NOT NULL
--       DROP TABLE dbo.Planificacion_Envios;
--   IF COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'AntesJson') IS NOT NULL
--       ALTER TABLE dbo.Planificacion_Conciliacion_Log DROP COLUMN AntesJson;
--   IF COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'DespuesJson') IS NOT NULL
--       ALTER TABLE dbo.Planificacion_Conciliacion_Log DROP COLUMN DespuesJson;
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- 1) Evidencia antes/después de las decisiones de conciliación.
IF COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'AntesJson') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Conciliacion_Log ADD AntesJson NVARCHAR(MAX) NULL;
    PRINT 'Planificacion_Conciliacion_Log.AntesJson creada.';
END
ELSE
    PRINT 'Planificacion_Conciliacion_Log.AntesJson ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.Planificacion_Conciliacion_Log', N'DespuesJson') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Conciliacion_Log ADD DespuesJson NVARCHAR(MAX) NULL;
    PRINT 'Planificacion_Conciliacion_Log.DespuesJson creada.';
END
ELSE
    PRINT 'Planificacion_Conciliacion_Log.DespuesJson ya existe: nada que hacer.';

-- 2) Cabecera de envíos de planificación.
IF OBJECT_ID(N'dbo.Planificacion_Envios', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Planificacion_Envios
    (
        Id                   INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Planificacion_Envios PRIMARY KEY,
        EmployeeID           INT              NOT NULL,
        EnviadoPorEmployeeID INT              NOT NULL,
        Tipo                 VARCHAR(20)      NOT NULL
            CONSTRAINT DF_Planificacion_Envios_Tipo DEFAULT ('Inicial'),
        Destinatario         VARCHAR(150)     NOT NULL,
        CC                   VARCHAR(1000)    NULL,
        FechaEnvio           DATETIME2(3)     NOT NULL,
        Asunto               NVARCHAR(250)    NOT NULL,
        CuerpoHtml           NVARCHAR(MAX)    NOT NULL,
        SnapshotJson         NVARCHAR(MAX)    NOT NULL,
        Resultado            VARCHAR(20)      NOT NULL
            CONSTRAINT DF_Planificacion_Envios_Resultado DEFAULT ('Enviando'),
        Error                NVARCHAR(1000)   NULL,
        Intentos             INT              NOT NULL
            CONSTRAINT DF_Planificacion_Envios_Intentos DEFAULT (0),
        ClaveIdempotencia    VARCHAR(200)     NOT NULL,
        CreatedAt            DATETIME2(3)     NOT NULL
            CONSTRAINT DF_Planificacion_Envios_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Planificacion_Envios_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID) ON DELETE NO ACTION,
        CONSTRAINT FK_Planificacion_Envios_Usuario
            FOREIGN KEY (EnviadoPorEmployeeID) REFERENCES dbo.Empleados (EmployeeID) ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_Planificacion_Envios_Idempotencia
        ON dbo.Planificacion_Envios (ClaveIdempotencia);
    CREATE INDEX IX_Planificacion_Envios_Empleado_Fecha
        ON dbo.Planificacion_Envios (EmployeeID, FechaEnvio);
    CREATE INDEX IX_Planificacion_Envios_Estado
        ON dbo.Planificacion_Envios (EmployeeID, Resultado, FechaEnvio);
    PRINT 'Planificacion_Envios creada.';
END
ELSE
    PRINT 'Planificacion_Envios ya existe: nada que hacer.';

-- 3) Detalle y snapshot exacto por plan comunicado.
IF OBJECT_ID(N'dbo.Planificacion_Envios_Detalle', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Planificacion_Envios_Detalle
    (
        Id             INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Planificacion_Envios_Detalle PRIMARY KEY,
        EnvioID        INT              NOT NULL,
        PlanID         INT              NOT NULL,
        Connect_Id     VARCHAR(100)     NULL,
        FechaInicio    DATE             NOT NULL,
        FechaFin       DATE             NOT NULL,
        Dias           DECIMAL(10,2)    NOT NULL,
        Periodo        VARCHAR(50)      NOT NULL,
        TipoVacaciones VARCHAR(30)      NOT NULL,
        PlanUpdatedAt  DATETIME2(3)     NULL,
        SnapshotJson   NVARCHAR(MAX)    NOT NULL,
        CONSTRAINT FK_Planificacion_Envios_Detalle_Envio
            FOREIGN KEY (EnvioID) REFERENCES dbo.Planificacion_Envios (Id) ON DELETE CASCADE,
        CONSTRAINT FK_Planificacion_Envios_Detalle_Plan
            FOREIGN KEY (PlanID) REFERENCES dbo.Planificacion_Vacaciones (Id) ON DELETE NO ACTION
    );

    CREATE INDEX IX_Planificacion_Envios_Detalle_Envio
        ON dbo.Planificacion_Envios_Detalle (EnvioID);
    CREATE INDEX IX_Planificacion_Envios_Detalle_Plan
        ON dbo.Planificacion_Envios_Detalle (PlanID);
    PRINT 'Planificacion_Envios_Detalle creada.';
END
ELSE
    PRINT 'Planificacion_Envios_Detalle ya existe: nada que hacer.';

COMMIT TRANSACTION;
GO
