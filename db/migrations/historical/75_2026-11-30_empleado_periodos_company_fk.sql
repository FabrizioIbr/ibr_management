-- =============================================================================
-- Script:     75_2026-11-30_empleado_periodos_company_fk.sql
-- Objetivo:   Completar la integridad referencial de EmpleadoPeriodos.CompanyID
--             (columna creada en el script 70; la FK no se creó entonces).
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (OBJECT_ID / COL_LENGTH / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- NO ejecutar sin aprobación. La app funciona sin esta FK; se agrega para
-- mantener la integridad referencial del modelo.
--
-- ROLLBACK:
--   IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_EmpleadoPeriodos_Company')
--       ALTER TABLE dbo.EmpleadoPeriodos DROP CONSTRAINT FK_EmpleadoPeriodos_Company;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.Companies', N'U') IS NULL
   OR COL_LENGTH(N'dbo.EmpleadoPeriodos', N'CompanyID') IS NULL
BEGIN
    PRINT 'Falta dbo.Companies o dbo.EmpleadoPeriodos.CompanyID: no se crea la FK.';
    COMMIT TRANSACTION;
    RETURN;
END

IF EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_EmpleadoPeriodos_Company'
      AND parent_object_id = OBJECT_ID(N'dbo.EmpleadoPeriodos'))
BEGIN
    PRINT 'FK_EmpleadoPeriodos_Company ya existe: nada que hacer.';
    COMMIT TRANSACTION;
    RETURN;
END

DECLARE @huerfanos int = (
    SELECT COUNT(*)
    FROM dbo.EmpleadoPeriodos p
    WHERE p.CompanyID IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.Companies c WHERE c.CompanyID = p.CompanyID));

IF @huerfanos > 0
BEGIN
    PRINT CONCAT('No se crea la FK: hay ', @huerfanos, ' registro(s) huérfano(s) en EmpleadoPeriodos.CompanyID.');
    THROW 50001, 'EmpleadoPeriodos.CompanyID tiene valores sin correspondencia en Companies.', 1;
END

ALTER TABLE dbo.EmpleadoPeriodos
    ADD CONSTRAINT FK_EmpleadoPeriodos_Company
    FOREIGN KEY (CompanyID) REFERENCES dbo.Companies (CompanyID)
    ON DELETE NO ACTION;
PRINT 'FK_EmpleadoPeriodos_Company creada.';

COMMIT TRANSACTION;
PRINT 'Script 75 completado.';
