-- =============================================================================
-- Script:     65_2026-11-29_planificacion_connect_id.sql
-- Objetivo:   Agregar Connect_Id a Planificacion_Vacaciones.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-29
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (IF COL_LENGTH)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: ejecutar ANTES del build que necesita este cambio.
-- La app no aplica migraciones en el arranque.
--
-- ROLLBACK (ejecutar a mano solo si hay que revertir):
--   BEGIN TRAN;
--   DECLARE @df sysname =
--       (SELECT name FROM sys.default_constraints
--        WHERE parent_object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones')
--          AND parent_column_id = COLUMNPROPERTY(
--              OBJECT_ID(N'dbo.Planificacion_Vacaciones'), N'Connect_Id', 'ColumnId'));
--   IF @df IS NOT NULL
--       EXEC(N'ALTER TABLE dbo.Planificacion_Vacaciones DROP CONSTRAINT [' + @df + N']');
--   IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'Connect_Id') IS NOT NULL
--       ALTER TABLE dbo.Planificacion_Vacaciones DROP COLUMN Connect_Id;
--   COMMIT;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'Connect_Id') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones
        ADD Connect_Id VARCHAR(100) NULL
            CONSTRAINT DF_Planificacion_Vacaciones_Connect_Id DEFAULT (NULL);
    PRINT 'Planificacion_Vacaciones.Connect_Id creada (NULL por defecto).';
END
ELSE
BEGIN
    PRINT 'Planificacion_Vacaciones.Connect_Id ya existe.';

    IF NOT EXISTS (
        SELECT 1 FROM sys.default_constraints
        WHERE parent_object_id = OBJECT_ID(N'dbo.Planificacion_Vacaciones')
          AND parent_column_id = COLUMNPROPERTY(
              OBJECT_ID(N'dbo.Planificacion_Vacaciones'),
              N'Connect_Id',
              'ColumnId'))
    BEGIN
        ALTER TABLE dbo.Planificacion_Vacaciones
            ADD CONSTRAINT DF_Planificacion_Vacaciones_Connect_Id DEFAULT (NULL) FOR Connect_Id;
        PRINT 'Default NULL agregado a Planificacion_Vacaciones.Connect_Id.';
    END
    ELSE
    BEGIN
        PRINT 'Planificacion_Vacaciones.Connect_Id ya tiene default (NULL): nada que hacer.';
    END
END

COMMIT TRANSACTION;
GO
