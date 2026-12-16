SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

-- Alertas mensuales de vacaciones (2 tipos) con su detalle por colaborador y el outbox
-- de notificaciones. No reemplaza Solicitudes_Vacaciones ni Planificacion_Vacaciones:
-- son la foto del caso que debe gestionar cada aprobador.

BEGIN TRANSACTION;

IF OBJECT_ID('Vacaciones_Alertas', 'U') IS NULL
BEGIN
    CREATE TABLE Vacaciones_Alertas
    (
        AlertID INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Vacaciones_Alertas PRIMARY KEY,
        Periodo DATE NOT NULL,
        Tipo VARCHAR(20) NOT NULL,
        AprobadorEmployeeID INT NOT NULL,
        AprobadorEmail VARCHAR(150) NULL,
        AprobadorOriginalEmployeeID INT NULL,
        AprobadorDesdeEl DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_AprobadorDesdeEl DEFAULT (SYSUTCDATETIME()),
        ReasignadaEl DATETIME2 NULL,
        GerenteEmployeeID INT NULL,
        Etapa VARCHAR(20) NOT NULL,
        Estado VARCHAR(20) NOT NULL,
        DiasRiesgoTotal DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_DiasRiesgoTotal DEFAULT (0),
        DiasPlanificados DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_DiasPlanificados DEFAULT (0),
        DiasEjecutados DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_DiasEjecutados DEFAULT (0),
        DiasDevengoTotal DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_DiasDevengoTotal DEFAULT (0),
        FechaInicio DATE NOT NULL,
        FechaVencePlan DATE NULL,
        FechaVenceEjecucion DATE NULL,
        CerradaEl DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Vacaciones_Alertas_Aprobador
            FOREIGN KEY (AprobadorEmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT FK_Vacaciones_Alertas_AprobadorOriginal
            FOREIGN KEY (AprobadorOriginalEmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT FK_Vacaciones_Alertas_Gerente
            FOREIGN KEY (GerenteEmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Vacaciones_Alertas_Tipo
            CHECK (Tipo IN ('Riesgo', 'Devengo')),
        CONSTRAINT CK_Vacaciones_Alertas_Etapa
            CHECK (Etapa IN ('Planificacion', 'Ejecucion', 'Cerrada')),
        CONSTRAINT CK_Vacaciones_Alertas_Dias
            CHECK (DiasRiesgoTotal >= 0 AND DiasPlanificados >= 0
                   AND DiasEjecutados >= 0 AND DiasDevengoTotal >= 0)
    );

    CREATE UNIQUE INDEX UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador
        ON Vacaciones_Alertas(Periodo, Tipo, AprobadorEmployeeID);

    CREATE INDEX IX_Vacaciones_Alertas_Estado_Vencimiento
        ON Vacaciones_Alertas(Estado, FechaVencePlan, FechaVenceEjecucion);
END;

IF OBJECT_ID('Vacaciones_Alertas_Detalle', 'U') IS NULL
BEGIN
    CREATE TABLE Vacaciones_Alertas_Detalle
    (
        DetalleID INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Vacaciones_Alertas_Detalle PRIMARY KEY,
        AlertID INT NOT NULL,
        EmployeeID INT NOT NULL,
        BossEmployeeIDActual INT NULL,
        Clasificacion VARCHAR(20) NULL,
        DiasRiesgo DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_DiasRiesgo DEFAULT (0),
        DiasDevengo DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_DiasDevengo DEFAULT (0),
        DiasPlanificados DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_DiasPlanificados DEFAULT (0),
        DiasEjecutados DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_DiasEjecutados DEFAULT (0),
        Estado VARCHAR(20) NOT NULL,
        CreatedAt DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Alertas_Detalle_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Vacaciones_Alertas_Detalle_Alerta
            FOREIGN KEY (AlertID) REFERENCES Vacaciones_Alertas(AlertID) ON DELETE CASCADE,
        CONSTRAINT FK_Vacaciones_Alertas_Detalle_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT FK_Vacaciones_Alertas_Detalle_Boss
            FOREIGN KEY (BossEmployeeIDActual) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Vacaciones_Alertas_Detalle_Dias
            CHECK (DiasRiesgo >= 0 AND DiasDevengo >= 0
                   AND DiasPlanificados >= 0 AND DiasEjecutados >= 0)
    );

    CREATE UNIQUE INDEX UX_Vacaciones_Alertas_Detalle_Alerta_Empleado
        ON Vacaciones_Alertas_Detalle(AlertID, EmployeeID);

    CREATE INDEX IX_Vacaciones_Alertas_Detalle_Empleado
        ON Vacaciones_Alertas_Detalle(EmployeeID);
END;

IF OBJECT_ID('Vacaciones_Notificaciones', 'U') IS NULL
BEGIN
    CREATE TABLE Vacaciones_Notificaciones
    (
        NotificacionID INT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_Vacaciones_Notificaciones PRIMARY KEY,
        AlertID INT NOT NULL,
        TipoEvento VARCHAR(30) NOT NULL,
        Destinatario VARCHAR(150) NOT NULL,
        CC VARCHAR(500) NULL,
        Asunto NVARCHAR(250) NOT NULL,
        CuerpoHtml NVARCHAR(MAX) NOT NULL,
        Estado VARCHAR(20) NOT NULL,
        ProgramadaEl DATETIME2 NOT NULL,
        EnviadaEl DATETIME2 NULL,
        Intentos INT NOT NULL
            CONSTRAINT DF_Vacaciones_Notificaciones_Intentos DEFAULT (0),
        ProximoIntentoEl DATETIME2 NULL,
        Error NVARCHAR(1000) NULL,
        ClaveIdempotencia VARCHAR(200) NOT NULL,
        CreatedAt DATETIME2 NOT NULL
            CONSTRAINT DF_Vacaciones_Notificaciones_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Vacaciones_Notificaciones_Alerta
            FOREIGN KEY (AlertID) REFERENCES Vacaciones_Alertas(AlertID) ON DELETE CASCADE,
        CONSTRAINT CK_Vacaciones_Notificaciones_Intentos
            CHECK (Intentos >= 0)
    );

    CREATE UNIQUE INDEX UX_Vacaciones_Notificaciones_Idempotencia
        ON Vacaciones_Notificaciones(ClaveIdempotencia);

    CREATE INDEX IX_Vacaciones_Notificaciones_Outbox
        ON Vacaciones_Notificaciones(Estado, ProgramadaEl, ProximoIntentoEl);

    CREATE INDEX IX_Vacaciones_Notificaciones_Alerta
        ON Vacaciones_Notificaciones(AlertID, CreatedAt);
END;

COMMIT TRANSACTION;
