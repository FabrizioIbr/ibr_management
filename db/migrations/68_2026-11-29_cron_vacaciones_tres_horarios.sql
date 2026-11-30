-- =============================================================================
-- Script:     68_2026-11-29_cron_vacaciones_tres_horarios.sql
-- Objetivo:   Sincronizar vacaciones a las 03:00, 12:00 y 17:00 de America/Lima.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-29
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (UPDATE condicionado)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- No modifica indicators-snapshot ni IntegrationSchedulerService.
-- La última ejecución exitosa se consulta desde IntegrationRuns.
--
-- ROLLBACK:
--   UPDATE dbo.IntegrationEndpoints
--   SET CronExpression = '0 3 * * *', UpdatedAt = SYSUTCDATETIME()
--   WHERE Code = 'vacations';
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

UPDATE dbo.IntegrationEndpoints
SET CronExpression = '0 3,12,17 * * *',
    TimeZoneId = 'America/Lima',
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = 'vacations'
  AND (CronExpression <> '0 3,12,17 * * *'
       OR TimeZoneId <> 'America/Lima'
       OR CronExpression IS NULL
       OR TimeZoneId IS NULL);

PRINT CONCAT('Endpoints vacations actualizados: ', @@ROWCOUNT);

COMMIT TRANSACTION;
GO
