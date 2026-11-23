-- 31: Staging del asistente de importación de Remuneraciones (paso 1: carga y diff).
--
--   Vacaciones_StgLote             cabecera del lote temporal (Borrador/Publicado).
--   Vacaciones_StgReporteExcel     filas crudas del Excel subido (mismas columnas que C1).
--   Vacaciones_StgMapeoSolicitudes relación entre SolicitudID de Buk y Empleado/Periodo del staging.
--
-- Las tablas son temporales de trabajo del stepper: NO reemplazan a Vacaciones_ReporteExcel ni a
-- Vacaciones_LedgerFinal. La publicación (paso final) es la que promueve el staging.
-- Idempotente: se puede volver a ejecutar. Transaccional: o se crean todas las tablas o ninguna.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- ---------------------------------------------------------------------------
-- 1. Vacaciones_StgLote — cabecera del lote de importación
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.Vacaciones_StgLote', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_StgLote
    (
        LoteID        INT            IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Vacaciones_StgLote PRIMARY KEY,
        FechaCorte    DATE           NOT NULL,
        NombreArchivo NVARCHAR(520)  NOT NULL,
        HashArchivo   VARCHAR(64)    NOT NULL,
        ImportadoPor  NVARCHAR(200)  NOT NULL,
        Estado        VARCHAR(20)    NOT NULL
            CONSTRAINT DF_StgLote_Estado DEFAULT ('Borrador'),
        ImportadoEl   DATETIME2      NOT NULL
            CONSTRAINT DF_StgLote_ImportadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_StgLote_Estado CHECK (Estado IN ('Borrador', 'Publicado'))
    );
END;

-- ---------------------------------------------------------------------------
-- 2. Vacaciones_StgReporteExcel — filas crudas del Excel (espejo de C1 + lote/fila)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.Vacaciones_StgReporteExcel', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_StgReporteExcel
    (
        StgID           INT            IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Vacaciones_StgReporteExcel PRIMARY KEY,
        LoteID          INT            NOT NULL,
        FilaExcel       INT            NOT NULL,
        EmployeeID      INT            NULL,
        DniCanonica     VARCHAR(40)    NOT NULL,
        TipoDocumento   NVARCHAR(40)   NULL,
        Documento       NVARCHAR(40)   NOT NULL,
        CodigoFicha     NVARCHAR(40)   NULL,
        Estado          NVARCHAR(40)   NULL,
        Nombre          NVARCHAR(200)  NULL,
        Cargo           NVARCHAR(200)  NULL,
        Area            NVARCHAR(300)  NULL,
        CentroCosto     NVARCHAR(500)  NULL,
        FechaIngreso    DATE           NULL,
        FechaTermino    DATE           NULL,
        Periodo         NVARCHAR(20)   NOT NULL,
        InicioPeriodo   DATE           NULL,
        FinPeriodo      DATE           NULL,
        MaximoGoce      DATE           NULL,
        Tipo            NVARCHAR(40)   NOT NULL,
        Ganadas         DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Ganadas        DEFAULT (0),
        Tomadas         DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Tomadas        DEFAULT (0),
        Compensadas     DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Compensadas    DEFAULT (0),
        Adelantadas     DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Adelantadas    DEFAULT (0),
        Vencidas        DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Vencidas       DEFAULT (0),
        Truncas         DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_Truncas        DEFAULT (0),
        SaldoPendiente  DECIMAL(10, 2) NOT NULL CONSTRAINT DF_StgReporteExcel_SaldoPendiente DEFAULT (0),
        CONSTRAINT FK_StgReporteExcel_Lote
            FOREIGN KEY (LoteID) REFERENCES dbo.Vacaciones_StgLote (LoteID),
        CONSTRAINT FK_StgReporteExcel_Empleados
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_StgReporteExcel_Lote_Dni_Periodo_Tipo'
               AND object_id = OBJECT_ID(N'dbo.Vacaciones_StgReporteExcel'))
    CREATE NONCLUSTERED INDEX IX_StgReporteExcel_Lote_Dni_Periodo_Tipo
        ON dbo.Vacaciones_StgReporteExcel (LoteID, DniCanonica, Periodo, Tipo);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_StgReporteExcel_EmployeeID'
               AND object_id = OBJECT_ID(N'dbo.Vacaciones_StgReporteExcel'))
    CREATE NONCLUSTERED INDEX IX_StgReporteExcel_EmployeeID
        ON dbo.Vacaciones_StgReporteExcel (EmployeeID);

-- ---------------------------------------------------------------------------
-- 3. Vacaciones_StgMapeoSolicitudes — relación SolicitudID (Buk) ↔ Empleado/Periodo
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.Vacaciones_StgMapeoSolicitudes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_StgMapeoSolicitudes
    (
        MapeoID     INT           IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Vacaciones_StgMapeoSolicitudes PRIMARY KEY,
        LoteID      INT           NOT NULL,
        SolicitudID INT           NOT NULL,
        EmployeeID  INT           NULL,
        Periodo     NVARCHAR(20)  NULL,
        FilaExcel   INT           NULL,
        CreadoEl    DATETIME2     NOT NULL
            CONSTRAINT DF_StgMapeoSolicitudes_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_StgMapeo_Lote
            FOREIGN KEY (LoteID) REFERENCES dbo.Vacaciones_StgLote (LoteID),
        CONSTRAINT FK_StgMapeo_Empleados
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_StgMapeo_Lote_Solicitud'
               AND object_id = OBJECT_ID(N'dbo.Vacaciones_StgMapeoSolicitudes'))
    CREATE UNIQUE NONCLUSTERED INDEX UX_StgMapeo_Lote_Solicitud
        ON dbo.Vacaciones_StgMapeoSolicitudes (LoteID, SolicitudID);

COMMIT TRANSACTION;
