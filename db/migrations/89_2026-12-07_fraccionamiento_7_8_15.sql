-- 89 - Fraccionamiento vacacional 7-8-15: política estable por vínculo/período y atribución
-- auditable por bloque. Aplicada en Azure SQL (sqldb-ibrmanagement). Este script refleja el
-- esquema productivo y es idempotente: si las tablas ya existen no vuelve a crearlas.
-- No crea movimientos contables ni modifica el Ledger.

IF OBJECT_ID(N'dbo.Vacaciones_Fraccionamiento_Politica_Historial', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Fraccionamiento_Politica_Historial
    (
        EmployeeID              INT             NOT NULL,
        VinculoLaboralId        NVARCHAR(160)   NOT NULL,
        EarningPeriodId         NVARCHAR(80)    NOT NULL,
        Politica                NVARCHAR(60)    NOT NULL,
        PoliticaVersion         NVARCHAR(40)    NOT NULL,
        DerechoEspecial         DECIMAL(10,4)   NULL,
        AdoptadaEl              DATETIME2(0)    NOT NULL,
        Motivo                  NVARCHAR(1000)  NOT NULL,
        Origen                  NVARCHAR(60)    NOT NULL,
        ResponsableEmployeeID   INT             NULL,
        ResponsableEmail        NVARCHAR(300)   NULL,
        CreadoEl                DATETIME2(0)    NOT NULL,
        ModificadoEl            DATETIME2(0)    NULL,
        ModificadoPorEmployeeID INT             NULL,
        ModificadoPorEmail      NVARCHAR(300)   NULL,
        RowVersion              ROWVERSION      NOT NULL,
        SysStartTime            DATETIME2(7)    NOT NULL,
        SysEndTime              DATETIME2(7)    NOT NULL
    );

    CREATE CLUSTERED INDEX ix_Vacaciones_Fraccionamiento_Politica_Historial
        ON dbo.Vacaciones_Fraccionamiento_Politica_Historial (SysEndTime, SysStartTime);
END;

IF OBJECT_ID(N'dbo.Vacaciones_Fraccionamiento_Politica', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Fraccionamiento_Politica
    (
        EmployeeID              INT             NOT NULL,
        VinculoLaboralId        NVARCHAR(160)   NOT NULL,
        EarningPeriodId         NVARCHAR(80)    NOT NULL,
        Politica                NVARCHAR(60)    NOT NULL,
        PoliticaVersion         NVARCHAR(40)    NOT NULL,
        DerechoEspecial         DECIMAL(10,4)   NULL,
        AdoptadaEl              DATETIME2(0)    NOT NULL,
        Motivo                  NVARCHAR(1000)  NOT NULL,
        Origen                  NVARCHAR(60)    NOT NULL,
        ResponsableEmployeeID   INT             NULL,
        ResponsableEmail        NVARCHAR(300)   NULL,
        CreadoEl                DATETIME2(0)    NOT NULL
            CONSTRAINT [DF__Vacacione__Cread__03DB89B3] DEFAULT (sysutcdatetime()),
        ModificadoEl            DATETIME2(0)    NULL,
        ModificadoPorEmployeeID INT             NULL,
        ModificadoPorEmail      NVARCHAR(300)   NULL,
        RowVersion              ROWVERSION      NOT NULL,
        SysStartTime            DATETIME2(7)    GENERATED ALWAYS AS ROW START NOT NULL
            CONSTRAINT [DF__Vacacione__SysSt__04CFADEC] DEFAULT (sysutcdatetime()),
        SysEndTime              DATETIME2(7)    GENERATED ALWAYS AS ROW END NOT NULL
            CONSTRAINT [DF__Vacacione__SysEn__05C3D225] DEFAULT ('9999-12-31 23:59:59.9999999'),
        PERIOD FOR SYSTEM_TIME (SysStartTime, SysEndTime),
        CONSTRAINT PK_VacFraccPolitica
            PRIMARY KEY CLUSTERED (EmployeeID, VinculoLaboralId, EarningPeriodId),
        CONSTRAINT CK_VacFraccPolitica_Derecho
            CHECK ([Politica]='CustomEntitlement' AND [DerechoEspecial] IS NOT NULL AND [DerechoEspecial]>(0)
                   OR [Politica]<>'CustomEntitlement' AND [DerechoEspecial] IS NULL),
        CONSTRAINT CK_VacFraccPolitica_Identidad
            CHECK (len(Trim([VinculoLaboralId]))>(0) AND len(Trim([EarningPeriodId]))>(0)
                   AND len(Trim([PoliticaVersion]))>(0) AND len(Trim([Motivo]))>(0)),
        CONSTRAINT CK_VacFraccPolitica_Origen
            CHECK ([Origen]='Excepcion' OR [Origen]='Transicion' OR [Origen]='Confirmada' OR [Origen]='Inferida'),
        CONSTRAINT CK_VacFraccPolitica_Politica
            CHECK ([Politica]='CustomEntitlement' OR [Politica]='LegacyFlexible' OR [Politica]='FixedFlexible7815'),
        CONSTRAINT FK_VacFraccPolitica_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
    ) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.Vacaciones_Fraccionamiento_Politica_Historial));
END;

IF OBJECT_ID(N'dbo.Vacaciones_Fraccionamiento_Atribucion_Historial', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Fraccionamiento_Atribucion_Historial
    (
        AtribucionID            BIGINT          NOT NULL,
        EmployeeID              INT             NOT NULL,
        VinculoLaboralId        NVARCHAR(160)   NOT NULL,
        EarningPeriodId         NVARCHAR(80)    NOT NULL,
        OrigenTipo              NVARCHAR(40)    NOT NULL,
        OrigenID                INT             NOT NULL,
        Bloque                  NVARCHAR(40)    NOT NULL,
        Dias                    DECIMAL(10,4)   NOT NULL,
        Atribucion              NVARCHAR(40)    NOT NULL,
        EvidenciaJson           NVARCHAR(MAX)   NULL,
        CreadoEl                DATETIME2(0)    NOT NULL,
        CreadoPorEmployeeID     INT             NULL,
        CreadoPorEmail          NVARCHAR(300)   NULL,
        ModificadoEl            DATETIME2(0)    NULL,
        ModificadoPorEmployeeID INT             NULL,
        ModificadoPorEmail      NVARCHAR(300)   NULL,
        RowVersion              ROWVERSION      NOT NULL,
        SysStartTime            DATETIME2(7)    NOT NULL,
        SysEndTime              DATETIME2(7)    NOT NULL
    );

    CREATE CLUSTERED INDEX ix_Vacaciones_Fraccionamiento_Atribucion_Historial
        ON dbo.Vacaciones_Fraccionamiento_Atribucion_Historial (SysEndTime, SysStartTime);
END;

IF OBJECT_ID(N'dbo.Vacaciones_Fraccionamiento_Atribucion', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Fraccionamiento_Atribucion
    (
        AtribucionID            BIGINT IDENTITY(1,1) NOT NULL,
        EmployeeID              INT             NOT NULL,
        VinculoLaboralId        NVARCHAR(160)   NOT NULL,
        EarningPeriodId         NVARCHAR(80)    NOT NULL,
        OrigenTipo              NVARCHAR(40)    NOT NULL,
        OrigenID                INT             NOT NULL,
        Bloque                  NVARCHAR(40)    NOT NULL,
        Dias                    DECIMAL(10,4)   NOT NULL,
        Atribucion              NVARCHAR(40)    NOT NULL,
        EvidenciaJson           NVARCHAR(MAX)   NULL,
        CreadoEl                DATETIME2(0)    NOT NULL
            CONSTRAINT [DF__Vacacione__Cread__0E591826] DEFAULT (sysutcdatetime()),
        CreadoPorEmployeeID     INT             NULL,
        CreadoPorEmail          NVARCHAR(300)   NULL,
        ModificadoEl            DATETIME2(0)    NULL,
        ModificadoPorEmployeeID INT             NULL,
        ModificadoPorEmail      NVARCHAR(300)   NULL,
        RowVersion              ROWVERSION      NOT NULL,
        SysStartTime            DATETIME2(7)    GENERATED ALWAYS AS ROW START NOT NULL
            CONSTRAINT [DF__Vacacione__SysSt__0F4D3C5F] DEFAULT (sysutcdatetime()),
        SysEndTime              DATETIME2(7)    GENERATED ALWAYS AS ROW END NOT NULL
            CONSTRAINT [DF__Vacacione__SysEn__10416098] DEFAULT ('9999-12-31 23:59:59.9999999'),
        PERIOD FOR SYSTEM_TIME (SysStartTime, SysEndTime),
        CONSTRAINT PK_VacFraccAtribucion
            PRIMARY KEY CLUSTERED (AtribucionID),
        CONSTRAINT CK_VacFraccAtribucion_Atribucion
            CHECK ([Atribucion]='NoResuelta' OR [Atribucion]='Confirmada' OR [Atribucion]='Inferida'),
        CONSTRAINT CK_VacFraccAtribucion_Bloque
            CHECK ([Bloque]='NoResuelta' OR [Bloque]='Flexible' OR [Bloque]='Fijo8' OR [Bloque]='Fijo7'),
        CONSTRAINT CK_VacFraccAtribucion_Compra
            CHECK ([OrigenTipo]<>'Compra' OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible')),
        CONSTRAINT CK_VacFraccAtribucion_Confirmada
            CHECK ([Atribucion]<>'Confirmada'
                   OR ([CreadoPorEmployeeID] IS NOT NULL OR nullif(Trim([CreadoPorEmail]),'') IS NOT NULL
                       OR [ModificadoPorEmployeeID] IS NOT NULL OR nullif(Trim([ModificadoPorEmail]),'') IS NOT NULL)),
        CONSTRAINT CK_VacFraccAtribucion_Dias
            CHECK ([Dias]>(0) AND ([Bloque]='Fijo7' AND [Dias]=(7)
                   OR [Bloque]='Fijo8' AND [Dias]=(8)
                   OR ([Bloque]='NoResuelta' OR [Bloque]='Flexible'))),
        CONSTRAINT CK_VacFraccAtribucion_Json
            CHECK ([EvidenciaJson] IS NULL OR isjson([EvidenciaJson])=(1)),
        CONSTRAINT CK_VacFraccAtribucion_OrigenTipo
            CHECK (([OrigenTipo]='Compra' OR [OrigenTipo]='Planificacion' OR [OrigenTipo]='Solicitud')
                   AND [OrigenID]>(0)),
        CONSTRAINT CK_VacFraccAtribucion_Resolucion
            CHECK ([Bloque]='NoResuelta' AND [Atribucion]='NoResuelta'
                   OR [Bloque]<>'NoResuelta' AND ([Atribucion]='Confirmada' OR [Atribucion]='Inferida')),
        CONSTRAINT FK_VacFraccAtribucion_Politica
            FOREIGN KEY (EmployeeID, VinculoLaboralId, EarningPeriodId)
            REFERENCES dbo.Vacaciones_Fraccionamiento_Politica (EmployeeID, VinculoLaboralId, EarningPeriodId)
    ) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.Vacaciones_Fraccionamiento_Atribucion_Historial));

    CREATE UNIQUE INDEX UX_VacFraccAtribucion_OrigenBloque
        ON dbo.Vacaciones_Fraccionamiento_Atribucion
            (EmployeeID, VinculoLaboralId, EarningPeriodId, OrigenTipo, OrigenID, Bloque);

    CREATE INDEX IX_VacFraccAtribucion_Periodo
        ON dbo.Vacaciones_Fraccionamiento_Atribucion
            (EmployeeID, VinculoLaboralId, EarningPeriodId, Atribucion);
END;

-- ReviewRequired no es una política persistible. Las atribuciones no resueltas se conservan
-- como tales y no se convierten automáticamente en una política.
