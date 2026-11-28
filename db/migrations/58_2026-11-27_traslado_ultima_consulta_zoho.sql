-- 2026-11-27: Marcas de última consulta a Zoho en TrasladoActivos.
-- Idempotente: solo agrega columnas que no existan.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.TrasladoActivos', 'UltimaConsultaZohoEl') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD UltimaConsultaZohoEl DATETIME2 NULL;
    PRINT 'TrasladoActivos.UltimaConsultaZohoEl creada.';
END
ELSE
    PRINT 'TrasladoActivos.UltimaConsultaZohoEl ya existe: nada que hacer.';

IF COL_LENGTH('dbo.TrasladoActivos', 'UltimaConsultaOk') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD UltimaConsultaOk BIT NULL;
    PRINT 'TrasladoActivos.UltimaConsultaOk creada.';
END
ELSE
    PRINT 'TrasladoActivos.UltimaConsultaOk ya existe: nada que hacer.';

COMMIT TRANSACTION;
