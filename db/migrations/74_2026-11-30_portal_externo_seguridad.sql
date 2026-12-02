-- =============================================================================
-- Script:     74_2026-11-30_portal_externo_seguridad.sql
-- Objetivo:   Endurecer el acceso del portal externo y vincularlo al expediente:
--             estado explícito, revocación, consumo, último acceso y auditoría
--             por acceso/expediente. Nunca expone por DNI ni ID secuencial.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (COL_LENGTH / sys.check_constraints / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: después del script 70 (FK a CesadoProceso).
-- NO ejecutar todavía.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

-- -----------------------------------------------------------------------------
-- 1) PortalExternoAcceso: estado, revocación y vínculo al expediente
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'CesadoProcesoID') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD CesadoProcesoID INT NULL;
    PRINT 'PortalExternoAcceso.CesadoProcesoID creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.CesadoProcesoID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'Estado') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD Estado NVARCHAR(20) NOT NULL
        CONSTRAINT DF_PortalExternoAcceso_Estado DEFAULT (N'Pendiente');
    PRINT 'PortalExternoAcceso.Estado creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.Estado ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'RevocadoEl') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD RevocadoEl DATETIME2 NULL;
    PRINT 'PortalExternoAcceso.RevocadoEl creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.RevocadoEl ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'RevocadoPor') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD RevocadoPor NVARCHAR(150) NULL;
    PRINT 'PortalExternoAcceso.RevocadoPor creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.RevocadoPor ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'MotivoRevocacion') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD MotivoRevocacion NVARCHAR(300) NULL;
    PRINT 'PortalExternoAcceso.MotivoRevocacion creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.MotivoRevocacion ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'UltimoAccesoEl') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD UltimoAccesoEl DATETIME2 NULL;
    PRINT 'PortalExternoAcceso.UltimoAccesoEl creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.UltimoAccesoEl ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'ConsumidoEl') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD ConsumidoEl DATETIME2 NULL;
    PRINT 'PortalExternoAcceso.ConsumidoEl creada.';
END
ELSE
    PRINT 'PortalExternoAcceso.ConsumidoEl ya existe: nada que hacer.';

-- Sincroniza el estado de las filas existentes una sola vez (idempotente).
UPDATE dbo.PortalExternoAcceso
SET Estado = CASE
        WHEN RevocadoEl IS NOT NULL THEN N'Revocado'
        WHEN VerificadoEl IS NOT NULL THEN N'Verificado'
        WHEN ExpiraEl < SYSUTCDATETIME() THEN N'Expirado'
        ELSE N'Pendiente'
    END
WHERE Estado = N'Pendiente';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_PortalExternoAcceso_Estado'
      AND parent_object_id = OBJECT_ID(N'dbo.PortalExternoAcceso'))
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD CONSTRAINT CK_PortalExternoAcceso_Estado
        CHECK (Estado IN (N'Pendiente', N'Verificado', N'Expirado', N'Revocado', N'Consumido'));
    PRINT 'CK_PortalExternoAcceso_Estado creada.';
END
ELSE
    PRINT 'CK_PortalExternoAcceso_Estado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_PortalExternoAcceso_CesadoProceso'
      AND parent_object_id = OBJECT_ID(N'dbo.PortalExternoAcceso'))
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso
        ADD CONSTRAINT FK_PortalExternoAcceso_CesadoProceso
        FOREIGN KEY (CesadoProcesoID) REFERENCES dbo.CesadoProceso (CesadoProcesoID)
        ON DELETE NO ACTION;
    PRINT 'FK_PortalExternoAcceso_CesadoProceso creada.';
END
ELSE
    PRINT 'FK_PortalExternoAcceso_CesadoProceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_PortalExternoAcceso_Empleado'
      AND object_id = OBJECT_ID(N'dbo.PortalExternoAcceso'))
BEGIN
    CREATE INDEX IX_PortalExternoAcceso_Empleado
        ON dbo.PortalExternoAcceso (EmployeeID, Portal, Estado);
    PRINT 'IX_PortalExternoAcceso_Empleado creado.';
END
ELSE
    PRINT 'IX_PortalExternoAcceso_Empleado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_PortalExternoAcceso_Cesado'
      AND object_id = OBJECT_ID(N'dbo.PortalExternoAcceso'))
BEGIN
    CREATE INDEX IX_PortalExternoAcceso_Cesado
        ON dbo.PortalExternoAcceso (CesadoProcesoID);
    PRINT 'IX_PortalExternoAcceso_Cesado creado.';
END
ELSE
    PRINT 'IX_PortalExternoAcceso_Cesado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_PortalExternoAcceso_Expira'
      AND object_id = OBJECT_ID(N'dbo.PortalExternoAcceso'))
BEGIN
    CREATE INDEX IX_PortalExternoAcceso_Expira
        ON dbo.PortalExternoAcceso (Estado, ExpiraEl);
    PRINT 'IX_PortalExternoAcceso_Expira creado.';
END
ELSE
    PRINT 'IX_PortalExternoAcceso_Expira ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 2) PortalExternoConsultaLog: auditoría por acceso y expediente
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.PortalExternoConsultaLog', N'AccesoID') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoConsultaLog ADD AccesoID BIGINT NULL;
    PRINT 'PortalExternoConsultaLog.AccesoID creada.';
END
ELSE
    PRINT 'PortalExternoConsultaLog.AccesoID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoConsultaLog', N'CesadoProcesoID') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoConsultaLog ADD CesadoProcesoID INT NULL;
    PRINT 'PortalExternoConsultaLog.CesadoProcesoID creada.';
END
ELSE
    PRINT 'PortalExternoConsultaLog.CesadoProcesoID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.PortalExternoConsultaLog', N'Ruta') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoConsultaLog ADD Ruta NVARCHAR(200) NULL;
    PRINT 'PortalExternoConsultaLog.Ruta creada.';
END
ELSE
    PRINT 'PortalExternoConsultaLog.Ruta ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_PortalExternoConsultaLog_Acceso'
      AND parent_object_id = OBJECT_ID(N'dbo.PortalExternoConsultaLog'))
BEGIN
    ALTER TABLE dbo.PortalExternoConsultaLog
        ADD CONSTRAINT FK_PortalExternoConsultaLog_Acceso
        FOREIGN KEY (AccesoID) REFERENCES dbo.PortalExternoAcceso (AccesoID)
        ON DELETE NO ACTION;
    PRINT 'FK_PortalExternoConsultaLog_Acceso creada.';
END
ELSE
    PRINT 'FK_PortalExternoConsultaLog_Acceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_PortalExternoConsultaLog_Cesado'
      AND parent_object_id = OBJECT_ID(N'dbo.PortalExternoConsultaLog'))
BEGIN
    ALTER TABLE dbo.PortalExternoConsultaLog
        ADD CONSTRAINT FK_PortalExternoConsultaLog_Cesado
        FOREIGN KEY (CesadoProcesoID) REFERENCES dbo.CesadoProceso (CesadoProcesoID)
        ON DELETE NO ACTION;
    PRINT 'FK_PortalExternoConsultaLog_Cesado creada.';
END
ELSE
    PRINT 'FK_PortalExternoConsultaLog_Cesado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_PortalExternoConsultaLog_Acceso'
      AND object_id = OBJECT_ID(N'dbo.PortalExternoConsultaLog'))
BEGIN
    CREATE INDEX IX_PortalExternoConsultaLog_Acceso
        ON dbo.PortalExternoConsultaLog (AccesoID, FechaHora DESC);
    PRINT 'IX_PortalExternoConsultaLog_Acceso creado.';
END
ELSE
    PRINT 'IX_PortalExternoConsultaLog_Acceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_PortalExternoConsultaLog_Cesado'
      AND object_id = OBJECT_ID(N'dbo.PortalExternoConsultaLog'))
BEGIN
    CREATE INDEX IX_PortalExternoConsultaLog_Cesado
        ON dbo.PortalExternoConsultaLog (CesadoProcesoID, FechaHora DESC);
    PRINT 'IX_PortalExternoConsultaLog_Cesado creado.';
END
ELSE
    PRINT 'IX_PortalExternoConsultaLog_Cesado ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 74 completado.';
