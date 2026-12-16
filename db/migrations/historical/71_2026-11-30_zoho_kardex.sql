-- =============================================================================
-- Script:     71_2026-11-30_zoho_kardex.sql
-- Objetivo:   Réplica de solo lectura del KARDEX DE ACTIVOS TECN de Zoho
--             (Sin_t_tulo3), su detalle de equipos (DETALLE_DE_EQUIPOS) y su
--             historial de eventos. Incluye cursor de sincronización en
--             ZohoSyncEstado y documento en ZohoSyncLog.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (OBJECT_ID / COL_LENGTH / sys.check_constraints / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: después del script 70. Antes del 72 (FK de TrasladoActivos).
-- NO ejecutar todavía. No escribe en Zoho.
--
-- ROLLBACK (manual):
--   BEGIN TRAN;
--   IF OBJECT_ID(N'dbo.ZohoKardexHistorial', N'U') IS NOT NULL DROP TABLE dbo.ZohoKardexHistorial;
--   IF OBJECT_ID(N'dbo.ZohoKardexDetalle', N'U') IS NOT NULL DROP TABLE dbo.ZohoKardexDetalle;
--   IF OBJECT_ID(N'dbo.ZohoKardex', N'U') IS NOT NULL DROP TABLE dbo.ZohoKardex;
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

-- -----------------------------------------------------------------------------
-- 1) Cabecera del Kardex (una fila por registro de Zoho; múltiples por documento)
-- -----------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.ZohoKardex', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ZohoKardex
    (
        ZohoKardexID              INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ZohoKardex PRIMARY KEY,
        ZohoRecordId              NVARCHAR(40)  NOT NULL,
        DocumentType              NVARCHAR(10)  NULL,
        DocumentNumber            NVARCHAR(20)  NOT NULL,   -- Zoho Name / NRO DOCUMENTO DE IDENTIDAD
        EmployeeID                INT            NULL,       -- vínculo local resuelto (best-effort)
        NombreCompleto            NVARCHAR(200)  NULL,
        EstatusTrabajador         NVARCHAR(40)   NULL,       -- ESTATUS_DE_TRABAJADOR
        EstatusAtencion           NVARCHAR(40)   NULL,       -- ESTATUS_DE_ATENCION
        EstatusGeneralTrabajador  NVARCHAR(20)   NULL,       -- ESTATUS_DE_GENERAL_DE_TRABAJADOR
        ValidacionFinanzas        NVARCHAR(30)   NULL,       -- VALIDACION_FINANZAS
        AsignadoEn                NVARCHAR(30)   NULL,       -- ASIGNADO_EN
        AsignadoEnSede            BIT            NULL,       -- ASIGNADO_EN_SEDE
        AsignadoEnDomicilio       BIT            NULL,       -- ASIGNADO_EN_DOMICILIO
        Sede                      NVARCHAR(50)   NULL,       -- SEDE
        Linea                     NVARCHAR(50)   NULL,       -- LINEA
        Departamento              NVARCHAR(100)  NULL,       -- DEPARTAMENTO
        DetalleSolicitud          NVARCHAR(80)   NULL,       -- DETALLE_DE_SOLICITUD
        EstadoTI                  NVARCHAR(40)   NULL,       -- ESTADO_DE_TI
        FechaIngreso              DATE           NULL,       -- FECHA_DE_INGRESO
        FechaCese                 DATE           NULL,       -- FECHA_DE_CESE
        FechaLiberacionLiquidacion DATE          NULL,       -- FECHA_DE_LIBERACI_N_DE_LIQUI
        FechaRecepcionDocumento   DATETIME2      NULL,       -- FECHA_DE_RECEPCI_N_DE_DOCUMENTO
        FechaRegistro             DATETIME2      NULL,       -- FECHA_Y_HORA_DE_REGISTRO
        FechaNuevaSolicitud       DATETIME2      NULL,       -- FECHA_Y_HORA_NUEVA_SOLICITUD
        Correlativo               NVARCHAR(50)   NULL,       -- CORRELATIVO_NUEVA_SOLICITUD
        SolicitudReferencia       NVARCHAR(50)   NULL,       -- SOLICITUD_A_FINANZAS
        ValorActivoSoles          DECIMAL(18,2)  NULL,       -- VALOR_DE_ACTIVO_EN_SOLES
        ZohoLastActivityTime      DATETIME2      NULL,       -- Last_Activity_Time
        UltimaConsultaZohoEl      DATETIME2      NULL,
        UltimaConsultaOk          BIT            NULL,
        HashOrigen                CHAR(64)       NULL,
        CreadoEl                  DATETIME2      NOT NULL
            CONSTRAINT DF_ZohoKardex_CreadoEl DEFAULT (SYSUTCDATETIME()),
        ActualizadoEl             DATETIME2      NULL,
        CONSTRAINT FK_ZohoKardex_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
            ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_ZohoKardex_Record
        ON dbo.ZohoKardex (ZohoRecordId);
    CREATE INDEX IX_ZohoKardex_Documento
        ON dbo.ZohoKardex (DocumentType, DocumentNumber);
    CREATE INDEX IX_ZohoKardex_Empleado
        ON dbo.ZohoKardex (EmployeeID);
    CREATE INDEX IX_ZohoKardex_Fechas
        ON dbo.ZohoKardex (FechaCese, FechaIngreso);

    PRINT 'ZohoKardex creada.';
END
ELSE
    PRINT 'ZohoKardex ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 2) Detalle de equipos (una fila por ítem del subformulario DETALLE_DE_EQUIPOS)
-- -----------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.ZohoKardexDetalle', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ZohoKardexDetalle
    (
        ZohoKardexDetalleID   BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ZohoKardexDetalle PRIMARY KEY,
        ZohoKardexID          INT             NOT NULL,
        ZohoDetalleRecordId   NVARCHAR(40)    NOT NULL,   -- id del ítem de subformulario
        TipoActivo            NVARCHAR(40)    NOT NULL,   -- ACTIVO_TECNOLOGICO
        IdentificadorActivo   NVARCHAR(100)   NULL,       -- IDENTIFICADOR_O_SERIE_DE_ACT
        NumeroSerie           NVARCHAR(50)    NULL,       -- LinkingModule30_Serial_Number
        EstatusActivo         NVARCHAR(30)    NOT NULL,   -- ESTATUS_DE_ACTIVO_TECNOLOGICO
        FechaAsignacion       DATE            NULL,       -- FECHA_DE_ASIGNACION
        FechaDesasignacion    DATE            NULL,       -- FECHA_DESASIGNACION
        AsignacionEn          NVARCHAR(30)    NULL,       -- ASIGNACION_EN
        Observaciones         NVARCHAR(500)   NULL,
        CreatedTime           DATETIME2       NULL,
        ModifiedTime          DATETIME2       NULL,
        HashOrigen            CHAR(64)        NULL,
        CreadoEl              DATETIME2       NOT NULL
            CONSTRAINT DF_ZohoKardexDetalle_CreadoEl DEFAULT (SYSUTCDATETIME()),
        ActualizadoEl         DATETIME2       NULL,
        CONSTRAINT FK_ZohoKardexDetalle_Kardex
            FOREIGN KEY (ZohoKardexID) REFERENCES dbo.ZohoKardex (ZohoKardexID)
            ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_ZohoKardexDetalle_Record
        ON dbo.ZohoKardexDetalle (ZohoKardexID, ZohoDetalleRecordId);
    CREATE INDEX IX_ZohoKardexDetalle_Identificador
        ON dbo.ZohoKardexDetalle (IdentificadorActivo);
    CREATE INDEX IX_ZohoKardexDetalle_Estado
        ON dbo.ZohoKardexDetalle (EstatusActivo, FechaDesasignacion);
    CREATE INDEX IX_ZohoKardexDetalle_Fechas
        ON dbo.ZohoKardexDetalle (FechaAsignacion, FechaDesasignacion);

    PRINT 'ZohoKardexDetalle creada.';
END
ELSE
    PRINT 'ZohoKardexDetalle ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 3) Historial de eventos del Kardex y de sus equipos
-- -----------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.ZohoKardexHistorial', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ZohoKardexHistorial
    (
        ZohoKardexHistorialID BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ZohoKardexHistorial PRIMARY KEY,
        ZohoKardexID          INT             NOT NULL,
        ZohoKardexDetalleID   BIGINT          NULL,
        EventoClave           CHAR(64)        NOT NULL,   -- hash determinista (idempotencia)
        TipoEvento            NVARCHAR(30)    NOT NULL,
        Campo                 NVARCHAR(80)    NULL,
        ValorAnterior         NVARCHAR(400)   NULL,
        ValorNuevo            NVARCHAR(400)   NULL,
        FechaEvento           DATETIME2       NOT NULL,
        OrigenFecha           NVARCHAR(15)    NOT NULL,   -- Zoho | Local
        MensajePublico        NVARCHAR(400)   NULL,
        EsPublico             BIT             NOT NULL
            CONSTRAINT DF_ZohoKardexHistorial_EsPublico DEFAULT (0),
        MensajeEditado        BIT             NOT NULL
            CONSTRAINT DF_ZohoKardexHistorial_MensajeEditado DEFAULT (0),
        DetectadoEl           DATETIME2       NOT NULL
            CONSTRAINT DF_ZohoKardexHistorial_DetectadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_ZohoKardexHistorial_Kardex
            FOREIGN KEY (ZohoKardexID) REFERENCES dbo.ZohoKardex (ZohoKardexID)
            ON DELETE NO ACTION,
        CONSTRAINT FK_ZohoKardexHistorial_Detalle
            FOREIGN KEY (ZohoKardexDetalleID) REFERENCES dbo.ZohoKardexDetalle (ZohoKardexDetalleID)
            ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_ZohoKardexHistorial_Evento
        ON dbo.ZohoKardexHistorial (EventoClave);
    CREATE INDEX IX_ZohoKardexHistorial_Kardex_Fecha
        ON dbo.ZohoKardexHistorial (ZohoKardexID, FechaEvento DESC);
    CREATE INDEX IX_ZohoKardexHistorial_Detalle
        ON dbo.ZohoKardexHistorial (ZohoKardexDetalleID);
    CREATE INDEX IX_ZohoKardexHistorial_Publico
        ON dbo.ZohoKardexHistorial (EsPublico, FechaEvento DESC);

    PRINT 'ZohoKardexHistorial creada.';
END
ELSE
    PRINT 'ZohoKardexHistorial ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 4) Catálogos/estados del Kardex
-- -----------------------------------------------------------------------------
IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_ZohoKardexDetalle_EstatusActivo'
      AND parent_object_id = OBJECT_ID(N'dbo.ZohoKardexDetalle'))
BEGIN
    ALTER TABLE dbo.ZohoKardexDetalle ADD CONSTRAINT CK_ZohoKardexDetalle_EstatusActivo
        CHECK (EstatusActivo IN (N'ASIGNADO', N'DESASIGNADO', N'ASIGNADO TEMPORAL', N'DESASIGNADO TEMPORAL', N'BAJA', N'CAMBIO', N'DESCONOCIDO'));
    PRINT 'CK_ZohoKardexDetalle_EstatusActivo creada.';
END
ELSE
    PRINT 'CK_ZohoKardexDetalle_EstatusActivo ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_ZohoKardex_EstatusGeneralTrabajador'
      AND parent_object_id = OBJECT_ID(N'dbo.ZohoKardex'))
BEGIN
    ALTER TABLE dbo.ZohoKardex ADD CONSTRAINT CK_ZohoKardex_EstatusGeneralTrabajador
        CHECK (EstatusGeneralTrabajador IS NULL OR EstatusGeneralTrabajador IN (N'ACTIVO', N'INACTIVO'));
    PRINT 'CK_ZohoKardex_EstatusGeneralTrabajador creada.';
END
ELSE
    PRINT 'CK_ZohoKardex_EstatusGeneralTrabajador ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_ZohoKardex_ValidacionFinanzas'
      AND parent_object_id = OBJECT_ID(N'dbo.ZohoKardex'))
BEGIN
    ALTER TABLE dbo.ZohoKardex ADD CONSTRAINT CK_ZohoKardex_ValidacionFinanzas
        CHECK (ValidacionFinanzas IS NULL OR ValidacionFinanzas IN (N'PENDIENTE LIBERACION', N'LIBERADO'));
    PRINT 'CK_ZohoKardex_ValidacionFinanzas creada.';
END
ELSE
    PRINT 'CK_ZohoKardex_ValidacionFinanzas ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 5) ZohoSyncEstado / ZohoSyncLog: cursor y documento
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.ZohoSyncEstado', N'CursorCampo') IS NULL
BEGIN
    ALTER TABLE dbo.ZohoSyncEstado ADD CursorCampo NVARCHAR(40) NULL;
    PRINT 'ZohoSyncEstado.CursorCampo creada.';
END
ELSE
    PRINT 'ZohoSyncEstado.CursorCampo ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.ZohoSyncEstado', N'CursorValor') IS NULL
BEGIN
    ALTER TABLE dbo.ZohoSyncEstado ADD CursorValor DATETIME2 NULL;
    PRINT 'ZohoSyncEstado.CursorValor creada.';
END
ELSE
    PRINT 'ZohoSyncEstado.CursorValor ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.ZohoSyncEstado', N'UltimoError') IS NULL
BEGIN
    ALTER TABLE dbo.ZohoSyncEstado ADD UltimoError NVARCHAR(1000) NULL;
    PRINT 'ZohoSyncEstado.UltimoError creada.';
END
ELSE
    PRINT 'ZohoSyncEstado.UltimoError ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.ZohoSyncLog', N'Documento') IS NULL
BEGIN
    ALTER TABLE dbo.ZohoSyncLog ADD Documento NVARCHAR(20) NULL;
    PRINT 'ZohoSyncLog.Documento creada.';
END
ELSE
    PRINT 'ZohoSyncLog.Documento ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.ZohoSyncLog', N'CursorCampo') IS NULL
BEGIN
    ALTER TABLE dbo.ZohoSyncLog ADD CursorCampo NVARCHAR(40) NULL;
    PRINT 'ZohoSyncLog.CursorCampo creada.';
END
ELSE
    PRINT 'ZohoSyncLog.CursorCampo ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_ZohoSyncLog_Modulo_Documento'
      AND object_id = OBJECT_ID(N'dbo.ZohoSyncLog'))
BEGIN
    CREATE INDEX IX_ZohoSyncLog_Modulo_Documento
        ON dbo.ZohoSyncLog (Modulo, Documento, IniciadoEl DESC);
    PRINT 'IX_ZohoSyncLog_Modulo_Documento creado.';
END
ELSE
    PRINT 'IX_ZohoSyncLog_Modulo_Documento ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 71 completado.';
