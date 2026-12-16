-- =============================================================================
-- Script:     73_2026-11-30_cesado_proceso_activos_historial.sql
-- Objetivo:   Evidencia de activos por expediente (snapshot histórico) y bitácora
--             de cambios del expediente. Responde a "qué activos tenía, cuáles se
--             devolvieron y con qué evidencia" sin depender de un único DNI/serial.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (OBJECT_ID / sys.check_constraints / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: después de 70, 71 y 72.
-- NO ejecutar todavía.
--
-- ROLLBACK (manual):
--   BEGIN TRAN;
--   IF OBJECT_ID(N'dbo.CesadoProcesoHistorial', N'U') IS NOT NULL DROP TABLE dbo.CesadoProcesoHistorial;
--   IF OBJECT_ID(N'dbo.CesadoProcesoActivos', N'U') IS NOT NULL DROP TABLE dbo.CesadoProcesoActivos;
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

-- -----------------------------------------------------------------------------
-- 1) Evidencia de activos por expediente
-- -----------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.CesadoProcesoActivos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CesadoProcesoActivos
    (
        CesadoProcesoActivoID BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_CesadoProcesoActivos PRIMARY KEY,
        CesadoProcesoID       INT             NOT NULL,
        ZohoKardexID          INT             NULL,
        ZohoKardexDetalleID   BIGINT          NULL,
        TrasladoID            INT             NULL,
        EvidenciaClave        CHAR(64)        NOT NULL,   -- hash determinista de la evidencia
        -- Fotografía del activo al momento de vincularlo (no se recalcula).
        TipoActivo            NVARCHAR(40)    NOT NULL,
        IdentificadorActivo   NVARCHAR(100)   NULL,
        NumeroSerie           NVARCHAR(50)    NULL,
        EstadoActivo          NVARCHAR(30)    NOT NULL,
        FechaAsignacion       DATE            NULL,
        FechaDesasignacion    DATE            NULL,
        OrigenEvidencia       NVARCHAR(20)    NOT NULL,   -- Kardex | Solicitud | Manual | Excel
        EstadoVerificacion    NVARCHAR(30)    NOT NULL,
        RequiereDevolucion    BIT             NULL,
        ObservacionInterna    NVARCHAR(500)   NULL,
        MensajePublico        NVARCHAR(400)   NULL,
        EsPublico             BIT             NOT NULL
            CONSTRAINT DF_CesadoProcesoActivos_EsPublico DEFAULT (0),
        CreadoEl              DATETIME2       NOT NULL
            CONSTRAINT DF_CesadoProcesoActivos_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CreadoPor             NVARCHAR(150)   NULL,
        ActualizadoEl         DATETIME2       NULL,
        ActualizadoPor        NVARCHAR(150)   NULL,
        CONSTRAINT FK_CesadoProcesoActivos_Cesado
            FOREIGN KEY (CesadoProcesoID) REFERENCES dbo.CesadoProceso (CesadoProcesoID)
            ON DELETE NO ACTION,
        CONSTRAINT FK_CesadoProcesoActivos_Kardex
            FOREIGN KEY (ZohoKardexID) REFERENCES dbo.ZohoKardex (ZohoKardexID)
            ON DELETE NO ACTION,
        CONSTRAINT FK_CesadoProcesoActivos_KardexDetalle
            FOREIGN KEY (ZohoKardexDetalleID) REFERENCES dbo.ZohoKardexDetalle (ZohoKardexDetalleID)
            ON DELETE NO ACTION,
        CONSTRAINT FK_CesadoProcesoActivos_Traslado
            FOREIGN KEY (TrasladoID) REFERENCES dbo.TrasladoActivos (TrasladoID)
            ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_CesadoProcesoActivos_Evidencia
        ON dbo.CesadoProcesoActivos (EvidenciaClave);
    CREATE UNIQUE INDEX UX_CesadoProcesoActivos_Detalle
        ON dbo.CesadoProcesoActivos (CesadoProcesoID, ZohoKardexDetalleID)
        WHERE ZohoKardexDetalleID IS NOT NULL;
    CREATE INDEX IX_CesadoProcesoActivos_Cesado_Estado
        ON dbo.CesadoProcesoActivos (CesadoProcesoID, EstadoVerificacion);
    CREATE INDEX IX_CesadoProcesoActivos_Identificador
        ON dbo.CesadoProcesoActivos (IdentificadorActivo);
    CREATE INDEX IX_CesadoProcesoActivos_Traslado
        ON dbo.CesadoProcesoActivos (TrasladoID);

    PRINT 'CesadoProcesoActivos creada.';
END
ELSE
    PRINT 'CesadoProcesoActivos ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProcesoActivos_EstadoActivo'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProcesoActivos'))
BEGIN
    ALTER TABLE dbo.CesadoProcesoActivos ADD CONSTRAINT CK_CesadoProcesoActivos_EstadoActivo
        CHECK (EstadoActivo IN (N'ASIGNADO', N'DESASIGNADO', N'ASIGNADO TEMPORAL', N'DESASIGNADO TEMPORAL', N'BAJA', N'CAMBIO', N'DESCONOCIDO'));
    PRINT 'CK_CesadoProcesoActivos_EstadoActivo creada.';
END
ELSE
    PRINT 'CK_CesadoProcesoActivos_EstadoActivo ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProcesoActivos_EstadoVerificacion'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProcesoActivos'))
BEGIN
    ALTER TABLE dbo.CesadoProcesoActivos ADD CONSTRAINT CK_CesadoProcesoActivos_EstadoVerificacion
        CHECK (EstadoVerificacion IN (N'Sin verificar', N'Con activos', N'Sin activos confirmados', N'Sin evidencia', N'En devolucion', N'Discrepancia', N'Liberado'));
    PRINT 'CK_CesadoProcesoActivos_EstadoVerificacion creada.';
END
ELSE
    PRINT 'CK_CesadoProcesoActivos_EstadoVerificacion ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProcesoActivos_OrigenEvidencia'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProcesoActivos'))
BEGIN
    ALTER TABLE dbo.CesadoProcesoActivos ADD CONSTRAINT CK_CesadoProcesoActivos_OrigenEvidencia
        CHECK (OrigenEvidencia IN (N'Kardex', N'Solicitud', N'Manual', N'Excel'));
    PRINT 'CK_CesadoProcesoActivos_OrigenEvidencia creada.';
END
ELSE
    PRINT 'CK_CesadoProcesoActivos_OrigenEvidencia ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 2) Bitácora del expediente
-- -----------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.CesadoProcesoHistorial', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CesadoProcesoHistorial
    (
        CesadoProcesoHistorialID BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_CesadoProcesoHistorial PRIMARY KEY,
        CesadoProcesoID          INT             NOT NULL,
        EventoClave              CHAR(64)        NOT NULL,   -- hash determinista
        TipoEvento               NVARCHAR(30)    NOT NULL,
        Campo                    NVARCHAR(80)    NULL,
        ValorAnterior            NVARCHAR(1000)  NULL,
        ValorNuevo               NVARCHAR(1000)  NULL,
        EstadoAnterior           NVARCHAR(30)    NULL,
        EstadoNuevo              NVARCHAR(30)    NULL,
        Motivo                   NVARCHAR(300)   NULL,
        Origen                   NVARCHAR(20)    NOT NULL,   -- Manual | BUK | Zoho | Sistema | Excel
        Usuario                  NVARCHAR(150)   NULL,
        FechaEvento              DATETIME2       NOT NULL
            CONSTRAINT DF_CesadoProcesoHistorial_FechaEvento DEFAULT (SYSUTCDATETIME()),
        MensajePublico           NVARCHAR(400)   NULL,
        EsPublico                BIT             NOT NULL
            CONSTRAINT DF_CesadoProcesoHistorial_EsPublico DEFAULT (0),
        CONSTRAINT FK_CesadoProcesoHistorial_Cesado
            FOREIGN KEY (CesadoProcesoID) REFERENCES dbo.CesadoProceso (CesadoProcesoID)
            ON DELETE NO ACTION
    );

    CREATE UNIQUE INDEX UX_CesadoProcesoHistorial_Evento
        ON dbo.CesadoProcesoHistorial (EventoClave);
    CREATE INDEX IX_CesadoProcesoHistorial_Cesado_Fecha
        ON dbo.CesadoProcesoHistorial (CesadoProcesoID, FechaEvento DESC);
    CREATE INDEX IX_CesadoProcesoHistorial_Publico
        ON dbo.CesadoProcesoHistorial (EsPublico, FechaEvento DESC);

    PRINT 'CesadoProcesoHistorial creada.';
END
ELSE
    PRINT 'CesadoProcesoHistorial ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProcesoHistorial_Origen'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProcesoHistorial'))
BEGIN
    ALTER TABLE dbo.CesadoProcesoHistorial ADD CONSTRAINT CK_CesadoProcesoHistorial_Origen
        CHECK (Origen IN (N'Manual', N'BUK', N'Zoho', N'Sistema', N'Excel'));
    PRINT 'CK_CesadoProcesoHistorial_Origen creada.';
END
ELSE
    PRINT 'CK_CesadoProcesoHistorial_Origen ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 73 completado.';
