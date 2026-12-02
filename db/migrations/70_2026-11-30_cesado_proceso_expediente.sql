-- =============================================================================
-- Script:     70_2026-11-30_cesado_proceso_expediente.sql
-- Objetivo:   Convertir CesadoProceso en un expediente histórico por relación
--             laboral: fotografía laboral, estados de verificación, auditoría y
--             vínculo con EmpleadoPeriodos. No elimina ni renombra nada.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (COL_LENGTH / OBJECT_ID / sys.check_constraints / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: ejecutar ANTES del build que usa estas entidades.
-- NO ejecutar todavía. Revisar con el negocio antes de aplicar.
--
-- ROLLBACK (ejecutar a mano solo si se requiere revertir):
--   BEGIN TRAN;
--   IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EmpleadoPeriodos_CesadoProceso')
--       ALTER TABLE dbo.EmpleadoPeriodos DROP CONSTRAINT FK_EmpleadoPeriodos_CesadoProceso;
--   IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_EmpleadoPeriodos_CesadoProceso'
--              AND object_id = OBJECT_ID(N'dbo.EmpleadoPeriodos'))
--       DROP INDEX UX_EmpleadoPeriodos_CesadoProceso ON dbo.EmpleadoPeriodos;
--   IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CreadoEl') IS NOT NULL
--       ALTER TABLE dbo.EmpleadoPeriodos DROP COLUMN CreadoEl;
--   IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'MotivoCese') IS NOT NULL
--       ALTER TABLE dbo.EmpleadoPeriodos DROP COLUMN MotivoCese;
--   IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'VinculoLaboralId') IS NOT NULL
--       ALTER TABLE dbo.EmpleadoPeriodos DROP COLUMN VinculoLaboralId;
--   IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CesadoProcesoID') IS NOT NULL
--       ALTER TABLE dbo.EmpleadoPeriodos DROP COLUMN CesadoProcesoID;
--   IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CompanyID') IS NOT NULL
--       ALTER TABLE dbo.EmpleadoPeriodos DROP COLUMN CompanyID;
--   -- CesadoProceso: retirar índices/constraints y luego columnas (omitido por brevedad).
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

-- -----------------------------------------------------------------------------
-- 1) CesadoProceso: fotografía laboral del expediente
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaIngreso') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD FechaIngreso DATE NULL;
    PRINT 'CesadoProceso.FechaIngreso creada.';
END
ELSE
    PRINT 'CesadoProceso.FechaIngreso ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaCese') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD FechaCese DATE NULL;
    PRINT 'CesadoProceso.FechaCese creada.';
END
ELSE
    PRINT 'CesadoProceso.FechaCese ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'CompanyID') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CompanyID INT NULL;
    PRINT 'CesadoProceso.CompanyID creada.';
END
ELSE
    PRINT 'CesadoProceso.CompanyID ya existe: nada que hacer.';

-- Clave compuesta del vínculo laboral (no se usa EmployeeID solo porque Buk
-- puede re-crear el vínculo en un reingreso). Ej.: BUK:1234:2024-05-01
IF COL_LENGTH(N'dbo.CesadoProceso', N'VinculoLaboralId') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD VinculoLaboralId NVARCHAR(80) NULL;
    PRINT 'CesadoProceso.VinculoLaboralId creada.';
END
ELSE
    PRINT 'CesadoProceso.VinculoLaboralId ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'MotivoCese') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD MotivoCese NVARCHAR(100) NULL;
    PRINT 'CesadoProceso.MotivoCese creada.';
END
ELSE
    PRINT 'CesadoProceso.MotivoCese ya existe: nada que hacer.';

-- Hash determinista del expediente (EmployeeID + fecha ingreso + fecha cese +
-- vínculo) para evitar duplicados sin depender del DNI ni de un ID secuencial.
IF COL_LENGTH(N'dbo.CesadoProceso', N'ExpedienteClave') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD ExpedienteClave CHAR(64) NULL;
    PRINT 'CesadoProceso.ExpedienteClave creada.';
END
ELSE
    PRINT 'CesadoProceso.ExpedienteClave ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'DatosOrigenJson') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD DatosOrigenJson NVARCHAR(MAX) NULL;
    PRINT 'CesadoProceso.DatosOrigenJson creada.';
END
ELSE
    PRINT 'CesadoProceso.DatosOrigenJson ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'HashOrigen') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD HashOrigen CHAR(64) NULL;
    PRINT 'CesadoProceso.HashOrigen creada.';
END
ELSE
    PRINT 'CesadoProceso.HashOrigen ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 2) CesadoProceso: estados de verificación
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.CesadoProceso', N'EstadoGeneral') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD EstadoGeneral NVARCHAR(30) NOT NULL
        CONSTRAINT DF_CesadoProceso_EstadoGeneral DEFAULT (N'Abierto');
    PRINT 'CesadoProceso.EstadoGeneral creada.';
END
ELSE
    PRINT 'CesadoProceso.EstadoGeneral ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'EstadoVerificacionBUK') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD EstadoVerificacionBUK NVARCHAR(30) NOT NULL
        CONSTRAINT DF_CesadoProceso_EstadoVerificacionBUK DEFAULT (N'Sin verificar');
    PRINT 'CesadoProceso.EstadoVerificacionBUK creada.';
END
ELSE
    PRINT 'CesadoProceso.EstadoVerificacionBUK ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'EstadoVerificacionActivos') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD EstadoVerificacionActivos NVARCHAR(30) NOT NULL
        CONSTRAINT DF_CesadoProceso_EstadoVerificacionActivos DEFAULT (N'Sin verificar');
    PRINT 'CesadoProceso.EstadoVerificacionActivos creada.';
END
ELSE
    PRINT 'CesadoProceso.EstadoVerificacionActivos ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'TieneActivoVerificado') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD TieneActivoVerificado BIT NULL;
    PRINT 'CesadoProceso.TieneActivoVerificado creada.';
END
ELSE
    PRINT 'CesadoProceso.TieneActivoVerificado ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaVerificacionBUK') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD FechaVerificacionBUK DATETIME2 NULL;
    PRINT 'CesadoProceso.FechaVerificacionBUK creada.';
END
ELSE
    PRINT 'CesadoProceso.FechaVerificacionBUK ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaVerificacionActivos') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD FechaVerificacionActivos DATETIME2 NULL;
    PRINT 'CesadoProceso.FechaVerificacionActivos creada.';
END
ELSE
    PRINT 'CesadoProceso.FechaVerificacionActivos ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'VerificadoBUKPor') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD VerificadoBUKPor NVARCHAR(150) NULL;
    PRINT 'CesadoProceso.VerificadoBUKPor creada.';
END
ELSE
    PRINT 'CesadoProceso.VerificadoBUKPor ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'VerificadoActivosPor') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD VerificadoActivosPor NVARCHAR(150) NULL;
    PRINT 'CesadoProceso.VerificadoActivosPor creada.';
END
ELSE
    PRINT 'CesadoProceso.VerificadoActivosPor ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'ObservacionVerificacion') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD ObservacionVerificacion NVARCHAR(1000) NULL;
    PRINT 'CesadoProceso.ObservacionVerificacion creada.';
END
ELSE
    PRINT 'CesadoProceso.ObservacionVerificacion ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 3) CesadoProceso: auditoría
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.CesadoProceso', N'CreadoEl') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CreadoEl DATETIME2 NOT NULL
        CONSTRAINT DF_CesadoProceso_CreadoEl DEFAULT (SYSUTCDATETIME());
    PRINT 'CesadoProceso.CreadoEl creada.';
END
ELSE
    PRINT 'CesadoProceso.CreadoEl ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.CesadoProceso', N'CreadoPor') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CreadoPor NVARCHAR(150) NULL;
    PRINT 'CesadoProceso.CreadoPor creada.';
END
ELSE
    PRINT 'CesadoProceso.CreadoPor ya existe: nada que hacer.';

-- Concurrencia optimista para la edición del expediente.
IF COL_LENGTH(N'dbo.CesadoProceso', N'RowVersion') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD RowVersion ROWVERSION;
    PRINT 'CesadoProceso.RowVersion creada.';
END
ELSE
    PRINT 'CesadoProceso.RowVersion ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 4) CesadoProceso: restricciones de estado
-- -----------------------------------------------------------------------------
IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProceso_EstadoGeneral'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CONSTRAINT CK_CesadoProceso_EstadoGeneral
        CHECK (EstadoGeneral IN (N'Abierto', N'EnVerificacion', N'Verificado', N'Observado', N'Cerrado', N'Anulado'));
    PRINT 'CK_CesadoProceso_EstadoGeneral creada.';
END
ELSE
    PRINT 'CK_CesadoProceso_EstadoGeneral ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProceso_EstadoVerificacionBUK'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CONSTRAINT CK_CesadoProceso_EstadoVerificacionBUK
        CHECK (EstadoVerificacionBUK IN (N'Sin verificar', N'Confirmado', N'Discrepancia', N'No encontrado'));
    PRINT 'CK_CesadoProceso_EstadoVerificacionBUK creada.';
END
ELSE
    PRINT 'CK_CesadoProceso_EstadoVerificacionBUK ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_CesadoProceso_EstadoVerificacionActivos'
      AND parent_object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD CONSTRAINT CK_CesadoProceso_EstadoVerificacionActivos
        CHECK (EstadoVerificacionActivos IN (N'Sin verificar', N'Con activos', N'Sin activos confirmados', N'Sin evidencia', N'En devolucion', N'Discrepancia', N'Liberado'));
    PRINT 'CK_CesadoProceso_EstadoVerificacionActivos creada.';
END
ELSE
    PRINT 'CK_CesadoProceso_EstadoVerificacionActivos ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 5) CesadoProceso: índices
-- -----------------------------------------------------------------------------
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_CesadoProceso_Expediente'
      AND object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    CREATE UNIQUE INDEX UX_CesadoProceso_Expediente
        ON dbo.CesadoProceso (ExpedienteClave)
        WHERE ExpedienteClave IS NOT NULL;
    PRINT 'UX_CesadoProceso_Expediente creado.';
END
ELSE
    PRINT 'UX_CesadoProceso_Expediente ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CesadoProceso_Empleado_Fechas'
      AND object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    CREATE INDEX IX_CesadoProceso_Empleado_Fechas
        ON dbo.CesadoProceso (EmployeeID, FechaIngreso, FechaCese);
    PRINT 'IX_CesadoProceso_Empleado_Fechas creado.';
END
ELSE
    PRINT 'IX_CesadoProceso_Empleado_Fechas ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CesadoProceso_Estado'
      AND object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    CREATE INDEX IX_CesadoProceso_Estado
        ON dbo.CesadoProceso (EstadoGeneral, EstadoVerificacionActivos, SeguimientoActivo);
    PRINT 'IX_CesadoProceso_Estado creado.';
END
ELSE
    PRINT 'IX_CesadoProceso_Estado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CesadoProceso_Vinculo'
      AND object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    CREATE INDEX IX_CesadoProceso_Vinculo
        ON dbo.CesadoProceso (VinculoLaboralId);
    PRINT 'IX_CesadoProceso_Vinculo creado.';
END
ELSE
    PRINT 'IX_CesadoProceso_Vinculo ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_CesadoProceso_Company'
      AND object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    CREATE INDEX IX_CesadoProceso_Company
        ON dbo.CesadoProceso (CompanyID);
    PRINT 'IX_CesadoProceso_Company creado.';
END
ELSE
    PRINT 'IX_CesadoProceso_Company ya existe: nada que hacer.';

-- FK a Companies solo si la tabla existe en el entorno destino.
IF OBJECT_ID(N'dbo.Companies', N'U') IS NOT NULL
   AND NOT EXISTS (
        SELECT 1 FROM sys.foreign_keys
        WHERE name = N'FK_CesadoProceso_Company'
          AND parent_object_id = OBJECT_ID(N'dbo.CesadoProceso'))
BEGIN
    ALTER TABLE dbo.CesadoProceso
        ADD CONSTRAINT FK_CesadoProceso_Company
        FOREIGN KEY (CompanyID) REFERENCES dbo.Companies (CompanyID)
        ON DELETE NO ACTION;
    PRINT 'FK_CesadoProceso_Company creada.';
END
ELSE
    PRINT 'FK_CesadoProceso_Company ya existe o Companies no está disponible.';

-- -----------------------------------------------------------------------------
-- 6) EmpleadoPeriodos: enlace al expediente y snapshot mínimo
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CompanyID') IS NULL
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos ADD CompanyID INT NULL;
    PRINT 'EmpleadoPeriodos.CompanyID creada.';
END
ELSE
    PRINT 'EmpleadoPeriodos.CompanyID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CesadoProcesoID') IS NULL
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos ADD CesadoProcesoID INT NULL;
    PRINT 'EmpleadoPeriodos.CesadoProcesoID creada.';
END
ELSE
    PRINT 'EmpleadoPeriodos.CesadoProcesoID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'VinculoLaboralId') IS NULL
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos ADD VinculoLaboralId NVARCHAR(80) NULL;
    PRINT 'EmpleadoPeriodos.VinculoLaboralId creada.';
END
ELSE
    PRINT 'EmpleadoPeriodos.VinculoLaboralId ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'MotivoCese') IS NULL
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos ADD MotivoCese NVARCHAR(100) NULL;
    PRINT 'EmpleadoPeriodos.MotivoCese creada.';
END
ELSE
    PRINT 'EmpleadoPeriodos.MotivoCese ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CreadoEl') IS NULL
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos ADD CreadoEl DATETIME2 NOT NULL
        CONSTRAINT DF_EmpleadoPeriodos_CreadoEl DEFAULT (SYSUTCDATETIME());
    PRINT 'EmpleadoPeriodos.CreadoEl creada.';
END
ELSE
    PRINT 'EmpleadoPeriodos.CreadoEl ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_EmpleadoPeriodos_CesadoProceso'
      AND parent_object_id = OBJECT_ID(N'dbo.EmpleadoPeriodos'))
BEGIN
    ALTER TABLE dbo.EmpleadoPeriodos
        ADD CONSTRAINT FK_EmpleadoPeriodos_CesadoProceso
        FOREIGN KEY (CesadoProcesoID) REFERENCES dbo.CesadoProceso (CesadoProcesoID)
        ON DELETE NO ACTION;
    PRINT 'FK_EmpleadoPeriodos_CesadoProceso creada.';
END
ELSE
    PRINT 'FK_EmpleadoPeriodos_CesadoProceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'UX_EmpleadoPeriodos_CesadoProceso'
      AND object_id = OBJECT_ID(N'dbo.EmpleadoPeriodos'))
BEGIN
    CREATE UNIQUE INDEX UX_EmpleadoPeriodos_CesadoProceso
        ON dbo.EmpleadoPeriodos (CesadoProcesoID)
        WHERE CesadoProcesoID IS NOT NULL;
    PRINT 'UX_EmpleadoPeriodos_CesadoProceso creado.';
END
ELSE
    PRINT 'UX_EmpleadoPeriodos_CesadoProceso ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_EmpleadoPeriodos_Empleado_Fechas'
      AND object_id = OBJECT_ID(N'dbo.EmpleadoPeriodos'))
BEGIN
    CREATE INDEX IX_EmpleadoPeriodos_Empleado_Fechas
        ON dbo.EmpleadoPeriodos (EmployeeID, FechaCese);
    PRINT 'IX_EmpleadoPeriodos_Empleado_Fechas creado.';
END
ELSE
    PRINT 'IX_EmpleadoPeriodos_Empleado_Fechas ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 70 completado.';
