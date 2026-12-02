-- =============================================================================
-- Script:     72_2026-11-30_traslado_activos_zoho.sql
-- Objetivo:   Ampliar TrasladoActivos con los campos reales descubiertos en
--             Zoho CRM (SOLICITUD_FINANZAS), sin duplicar los ya existentes.
--             Añade el vínculo al Kardex y el hash de idempotencia.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- Idempotente: sí (COL_LENGTH / sys.indexes / sys.foreign_keys)
-- Transaccional: sí (SET XACT_ABORT ON + BEGIN TRAN / COMMIT)
-- -----------------------------------------------------------------------------
-- Orden de despliegue: después del script 71 (crea ZohoKardex).
-- NO ejecutar todavía.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

-- -----------------------------------------------------------------------------
-- 1) Campos de clasificación y flujo que no existían
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TrasladoActivos', N'SubtipoSolicitud') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD SubtipoSolicitud NVARCHAR(30) NULL;
    PRINT 'TrasladoActivos.SubtipoSolicitud creada.';
END
ELSE
    PRINT 'TrasladoActivos.SubtipoSolicitud ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'TipoSolicitudSede') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD TipoSolicitudSede NVARCHAR(80) NULL;
    PRINT 'TrasladoActivos.TipoSolicitudSede creada.';
END
ELSE
    PRINT 'TrasladoActivos.TipoSolicitudSede ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'EstadoRevision') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD EstadoRevision NVARCHAR(40) NULL;
    PRINT 'TrasladoActivos.EstadoRevision creada.';
END
ELSE
    PRINT 'TrasladoActivos.EstadoRevision ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'EstadoTI') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD EstadoTI NVARCHAR(40) NULL;
    PRINT 'TrasladoActivos.EstadoTI creada.';
END
ELSE
    PRINT 'TrasladoActivos.EstadoTI ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'ConfirmacionTI') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ConfirmacionTI NVARCHAR(10) NULL;
    PRINT 'TrasladoActivos.ConfirmacionTI creada.';
END
ELSE
    PRINT 'TrasladoActivos.ConfirmacionTI ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'CasoResuelto') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD CasoResuelto NVARCHAR(10) NULL;
    PRINT 'TrasladoActivos.CasoResuelto creada.';
END
ELSE
    PRINT 'TrasladoActivos.CasoResuelto ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'MotivoCambio') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD MotivoCambio NVARCHAR(150) NULL;
    PRINT 'TrasladoActivos.MotivoCambio creada.';
END
ELSE
    PRINT 'TrasladoActivos.MotivoCambio ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'MotivoDesestimiento') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD MotivoDesestimiento NVARCHAR(300) NULL;
    PRINT 'TrasladoActivos.MotivoDesestimiento creada.';
END
ELSE
    PRINT 'TrasladoActivos.MotivoDesestimiento ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'SedeAsignacion') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD SedeAsignacion NVARCHAR(50) NULL;
    PRINT 'TrasladoActivos.SedeAsignacion creada.';
END
ELSE
    PRINT 'TrasladoActivos.SedeAsignacion ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'ParaSerAsignadoEn') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ParaSerAsignadoEn NVARCHAR(20) NULL;
    PRINT 'TrasladoActivos.ParaSerAsignadoEn creada.';
END
ELSE
    PRINT 'TrasladoActivos.ParaSerAsignadoEn ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'CondicionActivo') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD CondicionActivo NVARCHAR(20) NULL;
    PRINT 'TrasladoActivos.CondicionActivo creada.';
END
ELSE
    PRINT 'TrasladoActivos.CondicionActivo ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'EquipoAEntregarORecoger') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD EquipoAEntregarORecoger NVARCHAR(500) NULL;
    PRINT 'TrasladoActivos.EquipoAEntregarORecoger creada.';
END
ELSE
    PRINT 'TrasladoActivos.EquipoAEntregarORecoger ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'OrigenTraslado') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD OrigenTraslado NVARCHAR(150) NULL;
    PRINT 'TrasladoActivos.OrigenTraslado creada.';
END
ELSE
    PRINT 'TrasladoActivos.OrigenTraslado ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'DestinoTraslado') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD DestinoTraslado NVARCHAR(150) NULL;
    PRINT 'TrasladoActivos.DestinoTraslado creada.';
END
ELSE
    PRINT 'TrasladoActivos.DestinoTraslado ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'BienATrasladar') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD BienATrasladar NVARCHAR(150) NULL;
    PRINT 'TrasladoActivos.BienATrasladar creada.';
END
ELSE
    PRINT 'TrasladoActivos.BienATrasladar ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'Cantidad') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD Cantidad INT NULL;
    PRINT 'TrasladoActivos.Cantidad creada.';
END
ELSE
    PRINT 'TrasladoActivos.Cantidad ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 2) Vínculos a registros de Zoho (lookups)
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TrasladoActivos', N'ZohoKardexRecordId') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ZohoKardexRecordId NVARCHAR(40) NULL;
    PRINT 'TrasladoActivos.ZohoKardexRecordId creada.';
END
ELSE
    PRINT 'TrasladoActivos.ZohoKardexRecordId ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'ZohoKardexID') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ZohoKardexID INT NULL;
    PRINT 'TrasladoActivos.ZohoKardexID creada.';
END
ELSE
    PRINT 'TrasladoActivos.ZohoKardexID ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'ZohoNumeroSolicitudRecordId') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ZohoNumeroSolicitudRecordId NVARCHAR(40) NULL;
    PRINT 'TrasladoActivos.ZohoNumeroSolicitudRecordId creada.';
END
ELSE
    PRINT 'TrasladoActivos.ZohoNumeroSolicitudRecordId ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'ZohoControlActivoRecordId') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ZohoControlActivoRecordId NVARCHAR(40) NULL;
    PRINT 'TrasladoActivos.ZohoControlActivoRecordId creada.';
END
ELSE
    PRINT 'TrasladoActivos.ZohoControlActivoRecordId ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 3) Fechas del flujo
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaHoraAtencion') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaHoraAtencion DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaHoraDesestimiento') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaHoraDesestimiento DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaRechazo') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaRechazo DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaCargosATI') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaCargosATI DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaCargosAFinanzas') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaCargosAFinanzas DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaLiberacionFinanzas') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaLiberacionFinanzas DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaCese') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaCese DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaIngreso') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaIngreso DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaReporteRemuneraciones') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaReporteRemuneraciones DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaEnvioMacroRemuneraciones') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaEnvioMacroRemuneraciones DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaPagoLiquidacion') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaPagoLiquidacion DATE NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaVerificacionInventario') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaVerificacionInventario DATETIME2 NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'FechaInicialVerificacionKardex') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD FechaInicialVerificacionKardex DATETIME2 NULL;

-- -----------------------------------------------------------------------------
-- 4) Banderas del flujo
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TrasladoActivos', N'VerificacionInicialKardex') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD VerificacionInicialKardex BIT NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'VerificacionInventario') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD VerificacionInventario BIT NULL;
IF COL_LENGTH(N'dbo.TrasladoActivos', N'CoordinacionColaborador') IS NULL
    ALTER TABLE dbo.TrasladoActivos ADD CoordinacionColaborador BIT NULL;

-- -----------------------------------------------------------------------------
-- 5) Cursor y hash de idempotencia
-- -----------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.TrasladoActivos', N'ZohoLastActivityTime') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD ZohoLastActivityTime DATETIME2 NULL;
    PRINT 'TrasladoActivos.ZohoLastActivityTime creada.';
END
ELSE
    PRINT 'TrasladoActivos.ZohoLastActivityTime ya existe: nada que hacer.';

IF COL_LENGTH(N'dbo.TrasladoActivos', N'HashOrigen') IS NULL
BEGIN
    ALTER TABLE dbo.TrasladoActivos ADD HashOrigen CHAR(64) NULL;
    PRINT 'TrasladoActivos.HashOrigen creada.';
END
ELSE
    PRINT 'TrasladoActivos.HashOrigen ya existe: nada que hacer.';

-- -----------------------------------------------------------------------------
-- 6) FK e índices
-- -----------------------------------------------------------------------------
IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = N'FK_TrasladoActivos_ZohoKardex'
      AND parent_object_id = OBJECT_ID(N'dbo.TrasladoActivos'))
BEGIN
    ALTER TABLE dbo.TrasladoActivos
        ADD CONSTRAINT FK_TrasladoActivos_ZohoKardex
        FOREIGN KEY (ZohoKardexID) REFERENCES dbo.ZohoKardex (ZohoKardexID)
        ON DELETE NO ACTION;
    PRINT 'FK_TrasladoActivos_ZohoKardex creada.';
END
ELSE
    PRINT 'FK_TrasladoActivos_ZohoKardex ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TrasladoActivos_Cesado'
      AND object_id = OBJECT_ID(N'dbo.TrasladoActivos'))
BEGIN
    CREATE INDEX IX_TrasladoActivos_Cesado
        ON dbo.TrasladoActivos (CesadoID);
    PRINT 'IX_TrasladoActivos_Cesado creado.';
END
ELSE
    PRINT 'IX_TrasladoActivos_Cesado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TrasladoActivos_Solicitud'
      AND object_id = OBJECT_ID(N'dbo.TrasladoActivos'))
BEGIN
    CREATE INDEX IX_TrasladoActivos_Solicitud
        ON dbo.TrasladoActivos (FechaHoraSolicitud DESC);
    PRINT 'IX_TrasladoActivos_Solicitud creado.';
END
ELSE
    PRINT 'IX_TrasladoActivos_Solicitud ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TrasladoActivos_Estado'
      AND object_id = OBJECT_ID(N'dbo.TrasladoActivos'))
BEGIN
    CREATE INDEX IX_TrasladoActivos_Estado
        ON dbo.TrasladoActivos (EstadoGeneral, EstadoFecha DESC);
    PRINT 'IX_TrasladoActivos_Estado creado.';
END
ELSE
    PRINT 'IX_TrasladoActivos_Estado ya existe: nada que hacer.';

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_TrasladoActivos_Kardex'
      AND object_id = OBJECT_ID(N'dbo.TrasladoActivos'))
BEGIN
    CREATE INDEX IX_TrasladoActivos_Kardex
        ON dbo.TrasladoActivos (ZohoKardexID);
    PRINT 'IX_TrasladoActivos_Kardex creado.';
END
ELSE
    PRINT 'IX_TrasladoActivos_Kardex ya existe: nada que hacer.';

COMMIT TRANSACTION;
PRINT 'Script 72 completado.';
