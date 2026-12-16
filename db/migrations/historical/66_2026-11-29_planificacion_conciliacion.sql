-- =============================================================================
-- Script:     66_2026-11-29_planificacion_conciliacion.sql
-- Objetivo:   Vínculo plan-solicitud (SolicitudID), índices de conciliación y
--             auditoría de conciliación de planes.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-29
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (COL_LENGTH / OBJECT_ID / sys.foreign_keys / sys.indexes)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- NO ejecutar hasta confirmación. Orden: después del script 65.
--
-- ROLLBACK (ejecutar a mano solo si se requiere revertir):
--   BEGIN TRAN;
--   IF OBJECT_ID(N'dbo.Planificacion_Conciliacion_Log', N'U') IS NOT NULL
--       DROP TABLE dbo.Planificacion_Conciliacion_Log;
--   IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Planificacion_ConnectId'
--              AND object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones'))
--       DROP INDEX IX_Planificacion_ConnectId ON dbo.Planificacion_Vacaciones;
--   IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Planificacion_SolicitudID'
--              AND object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones'))
--       DROP INDEX IX_Planificacion_SolicitudID ON dbo.Planificacion_Vacaciones;
--   IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Planificacion_Solicitud')
--       ALTER TABLE dbo.Planificacion_Vacaciones DROP CONSTRAINT FK_Planificacion_Solicitud;
--   IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'SolicitudID') IS NOT NULL
--       ALTER TABLE dbo.Planificacion_Vacaciones DROP COLUMN SolicitudID;
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- 1) Vínculo plan -> solicitud Buk
IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'SolicitudID') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones ADD SolicitudID INT NULL;
    PRINT 'Planificacion_Vacaciones.SolicitudID creada.';
END
ELSE
BEGIN
    PRINT 'Planificacion_Vacaciones.SolicitudID ya existe: nada que hacer.';
END

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_Planificacion_Solicitud'
      AND parent_object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones'))
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones
        ADD CONSTRAINT FK_Planificacion_Solicitud
        FOREIGN KEY (SolicitudID) REFERENCES dbo.Solicitudes_Vacaciones (VacationID)
        ON DELETE NO ACTION;
    PRINT 'FK_Planificacion_Solicitud creada.';
END
ELSE
BEGIN
    PRINT 'FK_Planificacion_Solicitud ya existe: nada que hacer.';
END

-- 2) Índices no únicos
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Planificacion_SolicitudID'
      AND object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones'))
BEGIN
    CREATE INDEX IX_Planificacion_SolicitudID
        ON dbo.Planificacion_Vacaciones (SolicitudID);
    PRINT 'IX_Planificacion_SolicitudID creado.';
END
ELSE
BEGIN
    PRINT 'IX_Planificacion_SolicitudID ya existe: nada que hacer.';
END

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Planificacion_ConnectId'
      AND object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones'))
BEGIN
    CREATE INDEX IX_Planificacion_ConnectId
        ON dbo.Planificacion_Vacaciones (Connect_Id);
    PRINT 'IX_Planificacion_ConnectId creado.';
END
ELSE
BEGIN
    PRINT 'IX_Planificacion_ConnectId ya existe: nada que hacer.';
END

-- 3) Auditoría de conciliación de planes
IF OBJECT_ID(N'dbo.Planificacion_Conciliacion_Log', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Planificacion_Conciliacion_Log
    (
        Id                INT IDENTITY(1,1) NOT NULL,
        EmployeeID        INT              NOT NULL,
        Accion            VARCHAR(30)      NOT NULL,
        PlanIds           VARCHAR(500)     NULL,
        SolicitudIds      VARCHAR(500)     NULL,
        Connect_Id        VARCHAR(100)     NULL,
        Justificacion     VARCHAR(1000)    NULL,
        UsuarioEmployeeID INT              NOT NULL,
        Fecha             DATETIME2(3)     NOT NULL CONSTRAINT DF_Planificacion_Conciliacion_Log_Fecha DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Planificacion_Conciliacion_Log PRIMARY KEY (Id),
        CONSTRAINT FK_Planificacion_Conciliacion_Log_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID) ON DELETE NO ACTION,
        CONSTRAINT FK_Planificacion_Conciliacion_Log_Usuario
            FOREIGN KEY (UsuarioEmployeeID) REFERENCES dbo.Empleados (EmployeeID) ON DELETE NO ACTION
    );
    PRINT 'Planificacion_Conciliacion_Log creada.';
END
ELSE
BEGIN
    PRINT 'Planificacion_Conciliacion_Log ya existe: nada que hacer.';
END

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_Planificacion_Conciliacion_Log_Empleado_Fecha'
      AND object_id = OBJECT_ID(N'dbo.Planificacion_Conciliacion_Log'))
BEGIN
    CREATE INDEX IX_Planificacion_Conciliacion_Log_Empleado_Fecha
        ON dbo.Planificacion_Conciliacion_Log (EmployeeID, Fecha);
    PRINT 'IX_Planificacion_Conciliacion_Log_Empleado_Fecha creado.';
END
ELSE
BEGIN
    PRINT 'IX_Planificacion_Conciliacion_Log_Empleado_Fecha ya existe: nada que hacer.';
END

COMMIT TRANSACTION;
GO
