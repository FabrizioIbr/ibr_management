-- =============================================================================
-- Script:     76_2026-11-30_cesado_proceso_fecha_envio_macros.sql
-- Objetivo:   Agregar CesadoProceso.FechaEnvioMacrosFinanzas DATE NULL.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí
-- Transaccional: sí
-- -----------------------------------------------------------------------------
-- ORDEN DE APLICACIÓN:
--   1. Revisar y aprobar este script.
--   2. Ejecutarlo en el entorno destino.
--   3. Verificar la columna y desplegar el código que la utiliza.
--   No desplegar el código con la nueva columna antes de aplicar el script.
--
-- COMPATIBILIDAD HISTÓRICA:
--   - MacrosEnviadasFinanzas se conserva sin cambios.
--   - No se hace backfill.
--   - BIT=true + fecha NULL = envío histórico sin fecha conocida.
--
-- ROLLBACK:
--   IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaEnvioMacrosFinanzas') IS NOT NULL
--       ALTER TABLE dbo.CesadoProceso DROP COLUMN FechaEnvioMacrosFinanzas;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.CesadoProceso', N'U') IS NULL
BEGIN
    PRINT 'No existe dbo.CesadoProceso: no se agrega la columna.';
    COMMIT TRANSACTION;
    RETURN;
END

IF COL_LENGTH(N'dbo.CesadoProceso', N'FechaEnvioMacrosFinanzas') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso
        ADD FechaEnvioMacrosFinanzas DATE NULL;
    PRINT 'Columna CesadoProceso.FechaEnvioMacrosFinanzas creada.';
END
ELSE
    PRINT 'Columna CesadoProceso.FechaEnvioMacrosFinanzas ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 76 completado.';