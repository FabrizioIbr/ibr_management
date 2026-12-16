-- 2026-11-13: Controles de documento (subido a Buk / firmado) en convenios y acuerdos.
-- Reemplazan en los formularios al campo "N° documento legal" del Excel de Remuneraciones.
-- Idempotente: se puede ejecutar más de una vez.

-- 1. Convenios de acumulación
IF COL_LENGTH('dbo.Convenios_Acumulacion', 'DocumentoSubidoBuk') IS NULL
BEGIN
    ALTER TABLE [dbo].[Convenios_Acumulacion]
        ADD [DocumentoSubidoBuk] BIT NOT NULL
            CONSTRAINT [DF_Convenios_DocumentoSubidoBuk] DEFAULT (0);
END
GO

IF COL_LENGTH('dbo.Convenios_Acumulacion', 'DocumentoFirmado') IS NULL
BEGIN
    ALTER TABLE [dbo].[Convenios_Acumulacion]
        ADD [DocumentoFirmado] BIT NOT NULL
            CONSTRAINT [DF_Convenios_DocumentoFirmado] DEFAULT (0);
END
GO

-- 2. Acuerdos de compra
IF COL_LENGTH('dbo.Acuerdos_Compra', 'DocumentoSubidoBuk') IS NULL
BEGIN
    ALTER TABLE [dbo].[Acuerdos_Compra]
        ADD [DocumentoSubidoBuk] BIT NOT NULL
            CONSTRAINT [DF_Compras_DocumentoSubidoBuk] DEFAULT (0);
END
GO

IF COL_LENGTH('dbo.Acuerdos_Compra', 'DocumentoFirmado') IS NULL
BEGIN
    ALTER TABLE [dbo].[Acuerdos_Compra]
        ADD [DocumentoFirmado] BIT NOT NULL
            CONSTRAINT [DF_Compras_DocumentoFirmado] DEFAULT (0);
END
GO

-- 3. Columna que el formulario ya no usa.
--    La app dejó de mapearla, así que puede quedarse como histórico (nullable) sin romper nada.
--    Ejecuta este bloque SOLO si quieres eliminar el dato físico; es irreversible.
-- IF COL_LENGTH('dbo.Convenios_Acumulacion', 'NumeroDocumentoLegal') IS NOT NULL
--     ALTER TABLE [dbo].[Convenios_Acumulacion] DROP COLUMN [NumeroDocumentoLegal];
-- GO
-- IF COL_LENGTH('dbo.Acuerdos_Compra', 'NumeroDocumentoLegal') IS NOT NULL
--     ALTER TABLE [dbo].[Acuerdos_Compra] DROP COLUMN [NumeroDocumentoLegal];
-- GO
