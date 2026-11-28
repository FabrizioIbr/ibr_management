-- 2026-11-27: Origen y desactivación del seguimiento en CesadoProceso.
-- Idempotente: solo agrega columnas/defaults que no existan.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF COL_LENGTH('dbo.CesadoProceso', 'Origen') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso
        ADD Origen NVARCHAR(10) NOT NULL
            CONSTRAINT DF_CesadoProceso_Origen DEFAULT ('Auto');

    PRINT 'CesadoProceso.Origen creada.';
END
ELSE
    PRINT 'CesadoProceso.Origen ya existe: nada que hacer.';

IF COL_LENGTH('dbo.CesadoProceso', 'SeguimientoActivo') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso
        ADD SeguimientoActivo BIT NOT NULL
            CONSTRAINT DF_CesadoProceso_SeguimientoActivo DEFAULT (1);

    PRINT 'CesadoProceso.SeguimientoActivo creada.';
END
ELSE
    PRINT 'CesadoProceso.SeguimientoActivo ya existe: nada que hacer.';

IF COL_LENGTH('dbo.CesadoProceso', 'DesactivadoPor') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD DesactivadoPor NVARCHAR(150) NULL;
    PRINT 'CesadoProceso.DesactivadoPor creada.';
END
ELSE
    PRINT 'CesadoProceso.DesactivadoPor ya existe: nada que hacer.';

IF COL_LENGTH('dbo.CesadoProceso', 'DesactivadoEl') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD DesactivadoEl DATETIME2 NULL;
    PRINT 'CesadoProceso.DesactivadoEl creada.';
END
ELSE
    PRINT 'CesadoProceso.DesactivadoEl ya existe: nada que hacer.';

IF COL_LENGTH('dbo.CesadoProceso', 'MotivoDesactivacion') IS NULL
BEGIN
    ALTER TABLE dbo.CesadoProceso ADD MotivoDesactivacion NVARCHAR(300) NULL;
    PRINT 'CesadoProceso.MotivoDesactivacion creada.';
END
ELSE
    PRINT 'CesadoProceso.MotivoDesactivacion ya existe: nada que hacer.';

COMMIT TRANSACTION;
