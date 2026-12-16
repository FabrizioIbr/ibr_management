-- 2026-11-27: MPAV (Modelo de Planificación Adaptativa de Vacaciones).
-- Bloques con orden/estado persistido, periodo con decimal consumido y adelanto A,
-- configuración en BD y auditoría before/after de replan.
-- Idempotente.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.MPAV_Config', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MPAV_Config
    (
        Id                         INT           NOT NULL CONSTRAINT PK_MPAV_Config PRIMARY KEY,
        BloqueA                    INT           NOT NULL CONSTRAINT DF_MPAV_Config_BloqueA DEFAULT (7),
        BloqueB                    INT           NOT NULL CONSTRAINT DF_MPAV_Config_BloqueB DEFAULT (8),
        UmbralLibre                INT           NOT NULL CONSTRAINT DF_MPAV_Config_UmbralLibre DEFAULT (15),
        UmbralFlex                 INT           NOT NULL CONSTRAINT DF_MPAV_Config_UmbralFlex DEFAULT (10),
        MesesUrgAlta               INT           NOT NULL CONSTRAINT DF_MPAV_Config_MesesUrgAlta DEFAULT (3),
        MesesUrgMedia              INT           NOT NULL CONSTRAINT DF_MPAV_Config_MesesUrgMedia DEFAULT (6),
        MaxAdelanto                INT           NOT NULL CONSTRAINT DF_MPAV_Config_MaxAdelanto DEFAULT (0),
        PermiteAdelanto            BIT           NOT NULL CONSTRAINT DF_MPAV_Config_PermiteAdelanto DEFAULT (1),
        PermiteCancelarObligatorio BIT           NOT NULL CONSTRAINT DF_MPAV_Config_PermiteCancelarObligatorio DEFAULT (0),
        PermiteCancelarAprobado    BIT           NOT NULL CONSTRAINT DF_MPAV_Config_PermiteCancelarAprobado DEFAULT (1),
        UpdatedAt                  DATETIME2(3)  NOT NULL CONSTRAINT DF_MPAV_Config_UpdatedAt DEFAULT (SYSUTCDATETIME())
    );

    INSERT INTO dbo.MPAV_Config (Id) VALUES (1);
END
ELSE
    PRINT 'MPAV_Config ya existe: nada que hacer.';
GO

IF OBJECT_ID(N'dbo.MPAV_Periodos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MPAV_Periodos
    (
        Id                INT          IDENTITY(1,1) NOT NULL CONSTRAINT PK_MPAV_Periodos PRIMARY KEY,
        EmployeeID        INT          NOT NULL,
        PeriodLabel       VARCHAR(50)  NOT NULL,
        TotalCents        INT          NOT NULL,
        UsedCents         INT          NOT NULL CONSTRAINT DF_MPAV_Periodos_UsedCents DEFAULT (0),
        ReservedCents     INT          NOT NULL CONSTRAINT DF_MPAV_Periodos_ReservedCents DEFAULT (0),
        AccruedTodayCents INT          NOT NULL CONSTRAINT DF_MPAV_Periodos_AccruedTodayCents DEFAULT (0),
        AdvanceCents      INT          NOT NULL CONSTRAINT DF_MPAV_Periodos_AdvanceCents DEFAULT (0),
        DecimalConsumed   BIT          NOT NULL CONSTRAINT DF_MPAV_Periodos_DecimalConsumed DEFAULT (0),
        PeriodStartDate   DATE         NOT NULL,
        MaxGoceDate       DATE         NOT NULL,
        Mode              VARCHAR(30)  NOT NULL CONSTRAINT DF_MPAV_Periodos_Mode DEFAULT ('FRACCIONAMIENTO'),
        Version           INT          NOT NULL CONSTRAINT DF_MPAV_Periodos_Version DEFAULT (0),
        CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_MPAV_Periodos_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_MPAV_Periodos_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_MPAV_Periodos_Empleados FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
    );

    CREATE UNIQUE INDEX UX_MPAV_Periodos_Empleado_Periodo ON dbo.MPAV_Periodos (EmployeeID, PeriodLabel);
END
ELSE
    PRINT 'MPAV_Periodos ya existe: nada que hacer.';
GO

IF OBJECT_ID(N'dbo.MPAV_Bloques', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MPAV_Bloques
    (
        Id               INT          IDENTITY(1,1) NOT NULL CONSTRAINT PK_MPAV_Bloques PRIMARY KEY,
        PeriodId         INT          NOT NULL,
        [Order]          INT          NOT NULL,
        DaysCents        INT          NOT NULL,
        State            VARCHAR(30)  NOT NULL CONSTRAINT DF_MPAV_Bloques_State DEFAULT ('PLANNED'),
        IncludesDecimal  BIT          NOT NULL CONSTRAINT DF_MPAV_Bloques_IncludesDecimal DEFAULT (0),
        Mandatory        BIT          NOT NULL CONSTRAINT DF_MPAV_Bloques_Mandatory DEFAULT (0),
        StartDate        DATE         NOT NULL,
        EndDate          DATE         NOT NULL,
        CancelledAt      DATETIME2(3) NULL,
        CancelReason     VARCHAR(300) NULL,
        CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_MPAV_Bloques_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_MPAV_Bloques_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_MPAV_Bloques_Periodos FOREIGN KEY (PeriodId) REFERENCES dbo.MPAV_Periodos (Id) ON DELETE CASCADE
    );

    CREATE UNIQUE INDEX UX_MPAV_Bloques_Periodo_Orden ON dbo.MPAV_Bloques (PeriodId, [Order]);
END
ELSE
    PRINT 'MPAV_Bloques ya existe: nada que hacer.';
GO

IF OBJECT_ID(N'dbo.MPAV_Auditoria', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MPAV_Auditoria
    (
        Id         BIGINT       IDENTITY(1,1) NOT NULL CONSTRAINT PK_MPAV_Auditoria PRIMARY KEY,
        PeriodId   INT          NOT NULL,
        Action     VARCHAR(40)  NOT NULL,
        Reason     VARCHAR(500) NOT NULL,
        Actor      VARCHAR(150) NOT NULL,
        BeforeJSON NVARCHAR(MAX) NOT NULL,
        AfterJSON  NVARCHAR(MAX) NOT NULL,
        CreatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_MPAV_Auditoria_CreatedAt DEFAULT (SYSUTCDATETIME())
    );

    CREATE INDEX IX_MPAV_Auditoria_Periodo_Fecha ON dbo.MPAV_Auditoria (PeriodId, CreatedAt);
END
ELSE
    PRINT 'MPAV_Auditoria ya existe: nada que hacer.';

COMMIT TRANSACTION;
GO
