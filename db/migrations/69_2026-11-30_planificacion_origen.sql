-- =============================================================================
-- Script:     69_2026-11-30_planificacion_origen.sql
-- Objetivo:   Identificar explícitamente el origen de cada plan:
--             Aprobador, BukEspejo o BukIncorporado.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (COL_LENGTH / UPDATE condicionado)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- La clasificación histórica se apoya en el texto de Observaciones SOLO como
-- backfill único. Después de este script, el código usa Origen.
-- No reconstruye fechas ni elimina planes.
--
-- ROLLBACK:
--   IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'Origen') IS NOT NULL
--       ALTER TABLE dbo.Planificacion_Vacaciones DROP COLUMN Origen;
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Planificacion_Vacaciones', N'Origen') IS NULL
BEGIN
    ALTER TABLE dbo.Planificacion_Vacaciones
        ADD Origen VARCHAR(30) NOT NULL
            CONSTRAINT DF_Planificacion_Vacaciones_Origen DEFAULT ('Aprobador');
    PRINT 'Planificacion_Vacaciones.Origen creada.';
END
ELSE
BEGIN
    PRINT 'Planificacion_Vacaciones.Origen ya existe: nada que hacer.';
END

-- Backfill único de registros históricos. El código nuevo ya no depende de este texto.
UPDATE dbo.Planificacion_Vacaciones
SET Origen = 'BukEspejo'
WHERE Origen = 'Aprobador'
  AND Observaciones LIKE 'Auto-conciliado desde Buk%';

UPDATE dbo.Planificacion_Vacaciones
SET Origen = 'BukIncorporado'
WHERE Origen = 'Aprobador'
  AND Observaciones LIKE 'Incorporado desde Buk%';

COMMIT TRANSACTION;
GO
