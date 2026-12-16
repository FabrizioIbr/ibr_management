-- 2026-11-27: Proceso de cesados, traslados de activos (Zoho) y acceso al portal externo.
-- Idempotente: solo crea lo que no exista.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF OBJECT_ID('dbo.CesadoProceso', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CesadoProceso
    (
        CesadoProcesoID           INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_CesadoProceso PRIMARY KEY,
        EmployeeID                INT NOT NULL
            CONSTRAINT FK_CesadoProceso_Empleado REFERENCES dbo.Empleados(EmployeeID),
        Periodo                   NVARCHAR(20) NULL,
        Liquidacion               DECIMAL(18,2) NULL,
        NetoLbs                   DECIMAL(18,2) NULL,
        ComentariosRemuneraciones NVARCHAR(1000) NULL,
        FechaEnvioListaFinanzas   DATE NULL,
        AdministracionPunto       NVARCHAR(100) NULL,
        FechaLiberacionAdmin      DATE NULL,
        MacrosEnviadasFinanzas    BIT NOT NULL
            CONSTRAINT DF_CesadoProceso_MacrosEnviadasFinanzas DEFAULT (0),
        FechaPago                 DATE NULL,
        EnviadoPorPlataforma      BIT NOT NULL
            CONSTRAINT DF_CesadoProceso_EnviadoPorPlataforma DEFAULT (0),
        TieneActivoEmpresa        BIT NOT NULL
            CONSTRAINT DF_CesadoProceso_TieneActivoEmpresa DEFAULT (0),
        TieneDescuentoEquipo      BIT NOT NULL
            CONSTRAINT DF_CesadoProceso_TieneDescuentoEquipo DEFAULT (0),
        ActualizadoEl             DATETIME2 NULL,
        ActualizadoPor            NVARCHAR(150) NULL
    );

    PRINT 'CesadoProceso creada.';
END
ELSE
    PRINT 'CesadoProceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_CesadoProceso_Emp'
      AND object_id = OBJECT_ID('dbo.CesadoProceso'))
BEGIN
    CREATE UNIQUE INDEX UX_CesadoProceso_Emp
        ON dbo.CesadoProceso (EmployeeID);
END;

IF OBJECT_ID('dbo.TrasladoActivos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.TrasladoActivos
    (
        TrasladoID              INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_TrasladoActivos PRIMARY KEY,
        ZohoRecordId            NVARCHAR(40) NOT NULL,
        Ticket                  NVARCHAR(50) NULL,
        NroSolicitud            NVARCHAR(50) NULL,
        Correlativo             NVARCHAR(50) NULL,
        TipoSolicitud           NVARCHAR(100) NULL,
        DetalleSolicitud        NVARCHAR(MAX) NULL,
        FechaHoraSolicitud      DATETIME2 NULL,
        FechaEstimadaAtencion   DATE NULL,
        SolicitanteNombre       NVARCHAR(200) NULL,
        SolicitanteCorreo       NVARCHAR(200) NULL,
        TipoDocumento           NVARCHAR(10) NULL,
        NumeroDocumento         NVARCHAR(20) NULL,
        NombreCompleto          NVARCHAR(200) NULL,
        Campania                NVARCHAR(150) NULL,
        UnidadNegocio           NVARCHAR(150) NULL,
        Telefono                NVARCHAR(30) NULL,
        ContactoEmergencia      NVARCHAR(30) NULL,
        Distrito                NVARCHAR(100) NULL,
        Direccion               NVARCHAR(300) NULL,
        Referencias             NVARCHAR(500) NULL,
        EstadoGeneral           NVARCHAR(60) NOT NULL,
        EstadoFecha             DATETIME2 NULL,
        ZohoModifiedTime        DATETIME2 NULL,
        CesadoID                INT NULL
            CONSTRAINT FK_TrasladoActivos_Cesado REFERENCES dbo.CesadoProceso(CesadoProcesoID),
        CreadoEl                DATETIME2 NOT NULL
            CONSTRAINT DF_TrasladoActivos_CreadoEl DEFAULT (SYSUTCDATETIME()),
        ActualizadoEl           DATETIME2 NULL
    );

    PRINT 'TrasladoActivos creada.';
END
ELSE
    PRINT 'TrasladoActivos ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_TrasladoActivos_Zoho'
      AND object_id = OBJECT_ID('dbo.TrasladoActivos'))
BEGIN
    CREATE UNIQUE INDEX UX_TrasladoActivos_Zoho
        ON dbo.TrasladoActivos (ZohoRecordId);
END;

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_TrasladoActivos_Doc'
      AND object_id = OBJECT_ID('dbo.TrasladoActivos'))
BEGIN
    CREATE INDEX IX_TrasladoActivos_Doc
        ON dbo.TrasladoActivos (TipoDocumento, NumeroDocumento);
END;

IF OBJECT_ID('dbo.TrasladoActivosHistorial', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.TrasladoActivosHistorial
    (
        HistorialID     BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_TrasladoActivosHistorial PRIMARY KEY,
        TrasladoID      INT NOT NULL
            CONSTRAINT FK_TrasladoActivosHistorial_Traslado REFERENCES dbo.TrasladoActivos(TrasladoID),
        Estado          NVARCHAR(60) NOT NULL,
        FechaEstado     DATETIME2 NOT NULL,
        OrigenFecha     NVARCHAR(15) NOT NULL,
        MensajePublico  NVARCHAR(300) NULL,
        EsPublico       BIT NOT NULL
            CONSTRAINT DF_TrasladoActivosHistorial_EsPublico DEFAULT (1),
        MensajeEditado  BIT NOT NULL
            CONSTRAINT DF_TrasladoActivosHistorial_MensajeEditado DEFAULT (0),
        DetectadoEl     DATETIME2 NOT NULL
            CONSTRAINT DF_TrasladoActivosHistorial_DetectadoEl DEFAULT (SYSUTCDATETIME())
    );

    PRINT 'TrasladoActivosHistorial creada.';
END
ELSE
    PRINT 'TrasladoActivosHistorial ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_TrasladoHist'
      AND object_id = OBJECT_ID('dbo.TrasladoActivosHistorial'))
BEGIN
    CREATE UNIQUE INDEX UX_TrasladoHist
        ON dbo.TrasladoActivosHistorial (TrasladoID, Estado, FechaEstado);
END;

IF OBJECT_ID('dbo.ZohoSyncEstado', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ZohoSyncEstado
    (
        Modulo             NVARCHAR(80) NOT NULL
            CONSTRAINT PK_ZohoSyncEstado PRIMARY KEY,
        UltimoModifiedTime DATETIME2 NULL,
        UltimaCorridaOkEl  DATETIME2 NULL,
        SyncCompletoEl     DATETIME2 NULL
    );

    PRINT 'ZohoSyncEstado creada.';
END
ELSE
    PRINT 'ZohoSyncEstado ya existe: nada que hacer.';

IF OBJECT_ID('dbo.ZohoSyncLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ZohoSyncLog
    (
        SyncID            BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ZohoSyncLog PRIMARY KEY,
        IntegrationRunID  INT NULL,
        Modulo            NVARCHAR(80) NOT NULL,
        Modo              NVARCHAR(15) NOT NULL,
        IniciadoEl        DATETIME2 NOT NULL,
        FinalizadoEl      DATETIME2 NULL,
        DesdeModifiedTime DATETIME2 NULL,
        HastaModifiedTime DATETIME2 NULL,
        Leidos            INT NOT NULL
            CONSTRAINT DF_ZohoSyncLog_Leidos DEFAULT (0),
        Insertados        INT NOT NULL
            CONSTRAINT DF_ZohoSyncLog_Insertados DEFAULT (0),
        Actualizados      INT NOT NULL
            CONSTRAINT DF_ZohoSyncLog_Actualizados DEFAULT (0),
        Omitidos          INT NOT NULL
            CONSTRAINT DF_ZohoSyncLog_Omitidos DEFAULT (0),
        Exito             BIT NOT NULL
            CONSTRAINT DF_ZohoSyncLog_Exito DEFAULT (0),
        Error             NVARCHAR(1000) NULL,
        Detalle           NVARCHAR(MAX) NULL
    );

    PRINT 'ZohoSyncLog creada.';
END
ELSE
    PRINT 'ZohoSyncLog ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_ZohoSyncLog_Modulo'
      AND object_id = OBJECT_ID('dbo.ZohoSyncLog'))
BEGIN
    CREATE INDEX IX_ZohoSyncLog_Modulo
        ON dbo.ZohoSyncLog (Modulo, IniciadoEl DESC);
END;

IF OBJECT_ID('dbo.PortalExternoAcceso', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PortalExternoAcceso
    (
        AccesoID          BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_PortalExternoAcceso PRIMARY KEY,
        Portal            NVARCHAR(40) NOT NULL,
        EmployeeID        INT NOT NULL
            CONSTRAINT FK_PortalExternoAcceso_Empleado REFERENCES dbo.Empleados(EmployeeID),
        TokenHash         VARBINARY(32) NOT NULL,
        CodigoHash        VARBINARY(32) NOT NULL,
        CodigoSalt        VARBINARY(16) NOT NULL,
        CorreoEnmascarado NVARCHAR(100) NULL,
        ExpiraEl          DATETIME2 NOT NULL,
        Intentos          TINYINT NOT NULL
            CONSTRAINT DF_PortalExternoAcceso_Intentos DEFAULT (0),
        VerificadoEl      DATETIME2 NULL,
        CreadoEl          DATETIME2 NOT NULL
            CONSTRAINT DF_PortalExternoAcceso_CreadoEl DEFAULT (SYSUTCDATETIME()),
        IpSolicitud       NVARCHAR(45) NULL
    );

    PRINT 'PortalExternoAcceso creada.';
END
ELSE
    PRINT 'PortalExternoAcceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_PortalAcceso_Token'
      AND object_id = OBJECT_ID('dbo.PortalExternoAcceso'))
BEGIN
    CREATE UNIQUE INDEX UX_PortalAcceso_Token
        ON dbo.PortalExternoAcceso (TokenHash);
END;

IF OBJECT_ID('dbo.PortalExternoConsultaLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PortalExternoConsultaLog
    (
        ConsultaID     BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_PortalExternoConsultaLog PRIMARY KEY,
        FechaHora      DATETIME2 NOT NULL
            CONSTRAINT DF_PortalExternoConsultaLog_FechaHora DEFAULT (SYSUTCDATETIME()),
        Portal         NVARCHAR(40) NOT NULL,
        Ip             NVARCHAR(45) NOT NULL,
        DocumentoHash  VARBINARY(32) NULL,
        Resultado      NVARCHAR(20) NOT NULL,
        UserAgent      NVARCHAR(300) NULL
    );

    PRINT 'PortalExternoConsultaLog creada.';
END
ELSE
    PRINT 'PortalExternoConsultaLog ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_PortalLog_Ip'
      AND object_id = OBJECT_ID('dbo.PortalExternoConsultaLog'))
BEGIN
    CREATE INDEX IX_PortalLog_Ip
        ON dbo.PortalExternoConsultaLog (Ip, FechaHora);
END;

COMMIT TRANSACTION;
