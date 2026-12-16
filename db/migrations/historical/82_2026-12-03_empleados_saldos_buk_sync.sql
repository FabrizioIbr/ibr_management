-- =============================================================================
-- Script:     82_2026-12-03_empleados_saldos_buk_sync.sql
-- Objetivo:   marca UTC independiente de la última sincronización exitosa de
--             saldos Buk (vacations_available) en Empleados.
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (solo agrega la columna si no existe).
-- Transaccional: sí.
-- -----------------------------------------------------------------------------
-- NO ejecutar en Azure SQL sin autorización. La aplicación no migra el esquema.
-- No toca Ledger, FIFO, asignaciones ni planificación.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Empleados', N'SaldosBukSyncAt') IS NULL
BEGIN
    ALTER TABLE dbo.Empleados ADD SaldosBukSyncAt DATETIME2 NULL;
    PRINT N'Columna Empleados.SaldosBukSyncAt agregada.';
END
ELSE
BEGIN
    PRINT N'Columna Empleados.SaldosBukSyncAt ya existe; sin cambios.';
END;

COMMIT TRANSACTION;
GO
