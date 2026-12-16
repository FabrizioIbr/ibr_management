-- 2026-11-07: Indicadores de planificación — snapshot mensual del embudo.
--   Indicadores_Snapshot_Mensual  una fila por colaborador y MES DE REPORTE (no de vencimiento):
--                                 responde "cómo estaba el riesgo al cerrar ese mes".
--   El embudo son cuatro etapas disjuntas que suman el riesgo total:
--     DiasNecesarios   riesgo remanente (lo que sigue sin cubrir)  <- baja cuando se planifica/goza
--     DiasPlanificados plan local sin solicitud en Buk
--     DiasRegistrados  solicitud en Buk conciliada exacta
--     DiasEjecutados   solicitud aprobada y ya terminada
-- Idempotente: se puede volver a ejecutar sin efecto.
-- Requiere haber ejecutado antes 2026-11-02_integraciones.sql y 2026-11-02_integraciones_authtype.sql.

IF OBJECT_ID(N'Indicadores_Snapshot_Mensual', N'U') IS NULL
BEGIN
    CREATE TABLE Indicadores_Snapshot_Mensual (
        SnapshotID  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Indicadores_Snapshot PRIMARY KEY,
        Anio        SMALLINT         NOT NULL,
        Mes         TINYINT          NOT NULL,
        EmployeeID  INT              NOT NULL,

        -- Foto organizacional: el área o el jefe cambian con el tiempo y el histórico debe seguir filtrándose.
        AreaID          INT NULL,
        CargoID         INT NULL,
        BossEmployeeID  INT NULL,

        -- Embudo (días calendario, porque las vacaciones incluyen sábados, domingos y feriados)
        DiasNecesarios   DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Necesarios   DEFAULT (0),
        DiasPlanificados DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Planificados DEFAULT (0),
        DiasRegistrados  DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Registrados  DEFAULT (0),
        DiasEjecutados   DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Ejecutados   DEFAULT (0),

        -- Gestión general (pasivo laboral): todos los días, con o sin vencimiento
        DiasPlanificadosTotal DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_PlanTotal DEFAULT (0),
        DiasRegistradosTotal  DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_RegTotal  DEFAULT (0),
        DiasEjecutadosTotal   DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_EjeTotal  DEFAULT (0),

        -- Trazabilidad del cálculo (para auditar por qué un número no cuadra)
        DiasCortadosPorVencimiento DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Cortados DEFAULT (0),
        DiasRegistradosSinPlan     DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_SinPlan  DEFAULT (0),
        DiasSinVencimiento         DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_SinVenc  DEFAULT (0),
        SaldoDisponible            DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Saldo    DEFAULT (0),

        -- Conteos de conciliación con la matriz
        PlanesTotal            INT NOT NULL CONSTRAINT DF_Ind_PlanesTotal      DEFAULT (0),
        PlanesExactos          INT NOT NULL CONSTRAINT DF_Ind_PlanesExactos    DEFAULT (0),
        PlanesParciales        INT NOT NULL CONSTRAINT DF_Ind_PlanesParciales  DEFAULT (0),
        PlanesPendientes       INT NOT NULL CONSTRAINT DF_Ind_PlanesPendientes DEFAULT (0),
        SolicitudesRegistradas INT NOT NULL CONSTRAINT DF_Ind_Solicitudes      DEFAULT (0),

        -- Caso 2: sin días por vencer pero con descanso -> va a "Goce Normal", fuera del embudo de riesgo.
        EsGoceNormal BIT NOT NULL CONSTRAINT DF_Ind_GoceNormal DEFAULT (0),

        -- Estado de la foto
        Cerrado       BIT          NOT NULL CONSTRAINT DF_Ind_Cerrado DEFAULT (0),
        FechaCierre   DATETIME2(0) NULL,
        OrigenCalculo VARCHAR(20)  NOT NULL CONSTRAINT DF_Ind_Origen     DEFAULT ('cron'), -- cron | manual
        ActualizadoEn DATETIME2(0) NOT NULL CONSTRAINT DF_Ind_Actualizado DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT FK_Indicadores_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Indicadores_Mes  CHECK (Mes  BETWEEN 1 AND 12),
        CONSTRAINT CK_Indicadores_Anio CHECK (Anio BETWEEN 2000 AND 2100)
    );

    CREATE UNIQUE INDEX UX_Indicadores_Periodo_Empleado
        ON Indicadores_Snapshot_Mensual (Anio, Mes, EmployeeID);
    CREATE INDEX IX_Indicadores_Empleado
        ON Indicadores_Snapshot_Mensual (EmployeeID, Anio, Mes);
END
GO

-- ---------------------------------------------------------------------------
-- Columnas agregadas después de la primera versión de la tabla.
-- La tabla pudo crearse con un script previo: el IF OBJECT_ID de arriba no la
-- vuelve a crear, así que cada columna nueva se completa aquí (idempotente).
-- ---------------------------------------------------------------------------
IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'EsGoceNormal') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD EsGoceNormal BIT NOT NULL CONSTRAINT DF_Ind_GoceNormal DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasCortadosPorVencimiento') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasCortadosPorVencimiento DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Cortados DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasRegistradosSinPlan') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasRegistradosSinPlan DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_SinPlan DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasSinVencimiento') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasSinVencimiento DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_SinVenc DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'SaldoDisponible') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD SaldoDisponible DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_Saldo DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'SolicitudesRegistradas') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD SolicitudesRegistradas INT NOT NULL CONSTRAINT DF_Ind_Solicitudes DEFAULT (0);
GO

-- Gestión general (pasivo laboral): todos los días, con o sin vencimiento.
IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasPlanificadosTotal') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasPlanificadosTotal DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_PlanTotal DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasRegistradosTotal') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasRegistradosTotal DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_RegTotal DEFAULT (0);
GO

IF COL_LENGTH('Indicadores_Snapshot_Mensual', 'DiasEjecutadosTotal') IS NULL
    ALTER TABLE Indicadores_Snapshot_Mensual
        ADD DiasEjecutadosTotal DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ind_EjeTotal DEFAULT (0);
GO

-- ---------------------------------------------------------------------------
-- Endpoint interno del barrido de snapshots.
-- Provider 'Internal' con AuthType 'None': no hay API externa ni secreto que resolver.
-- El cron diario de 23:45 decide si cierra el mes; ver IIndicatorSnapshotService.CapturePendingAsync.
-- ---------------------------------------------------------------------------
IF NOT EXISTS (SELECT 1 FROM IntegrationConnections WHERE Provider = 'Internal')
BEGIN
    INSERT INTO IntegrationConnections (ConnectionName, Provider, BaseUrl, AuthType, SecretKey, IsEnabled)
    VALUES ('Sistema (interno)', 'Internal', 'internal://indicadores', 'None', '', 1);
END
GO

IF NOT EXISTS (SELECT 1
               FROM IntegrationEndpoints endpoint
               JOIN IntegrationConnections connection ON connection.ConnectionID = endpoint.ConnectionID
               WHERE connection.Provider = 'Internal' AND endpoint.Code = 'indicators-snapshot')
BEGIN
    INSERT INTO IntegrationEndpoints (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AllowManualRun, PageSize)
    SELECT ConnectionID, 'indicators-snapshot', '/snapshots', '45 23 * * *', 'America/Lima', 1, 1, 1
    FROM IntegrationConnections
    WHERE Provider = 'Internal';
END
GO
