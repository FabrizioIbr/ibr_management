-- =============================================================================
-- Script:     77_2026-11-30_portal_externo_correo_otp.sql
-- Objetivo:   Completar PortalExternoAcceso para el flujo OTP del portal externo.
--             - CorreoDestino: correo personal autorizado (dato de contacto).
--             - CodigoExpiraEl / CodigoEnviadoEl: vigencia y control de reenvío OTP.
-- No almacena tokens ni códigos en texto plano.
-- Idempotente, transaccional. NO EJECUTAR sin aprobación.
-- Orden: aprobar -> ejecutar -> desplegar el código que usa estas columnas.
-- =============================================================================
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.PortalExternoAcceso', N'U') IS NULL
BEGIN
    PRINT 'No existe dbo.PortalExternoAcceso: no se modifican columnas.';
    COMMIT TRANSACTION;
    RETURN;
END

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'CorreoDestino') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD CorreoDestino NVARCHAR(254) NULL;
    PRINT 'PortalExternoAcceso.CorreoDestino creada.';
END

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'CodigoExpiraEl') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD CodigoExpiraEl DATETIME2 NULL;
    PRINT 'PortalExternoAcceso.CodigoExpiraEl creada.';
END

IF COL_LENGTH(N'dbo.PortalExternoAcceso', N'CodigoEnviadoEl') IS NULL
BEGIN
    ALTER TABLE dbo.PortalExternoAcceso ADD CodigoEnviadoEl DATETIME2 NULL;
    PRINT 'PortalExternoAcceso.CodigoEnviadoEl creada.';
END

COMMIT TRANSACTION;
PRINT 'Script 77 completado.';