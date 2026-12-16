-- 33: soporte de validaciones (compras) y conversión a acumuladas en el staging del asistente.
--
--   Vacaciones_StgReporteExcel
--     + EstadoValidacion     VARCHAR(30) NOT NULL DEFAULT 'Ok'   (Ok | Error_Compra | Error_Solicitud)
--     + DetalleValidacion    NVARCHAR(1000) NULL
--     + ConvertidaAcumulada  BIT NOT NULL DEFAULT 0
--     + Acumuladas           DECIMAL(10,2) NOT NULL DEFAULT 0
--
--   Vacaciones_Conciliacion
--     + EvidenciaJSON        NVARCHAR(MAX) NULL   (lote, valor anterior y nuevo)
--
-- Idempotente y transaccional. La app no migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

-- 1. Estado de validación por fila de staging.
IF COL_LENGTH('dbo.Vacaciones_StgReporteExcel', 'EstadoValidacion') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_StgReporteExcel
        ADD EstadoValidacion VARCHAR(30) NOT NULL
            CONSTRAINT DF_StgReporteExcel_EstadoValidacion DEFAULT ('Ok');
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_StgReporteExcel_EstadoValidacion'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_StgReporteExcel'))
BEGIN
    EXEC sys.sp_executesql N'
        ALTER TABLE dbo.Vacaciones_StgReporteExcel
            ADD CONSTRAINT CK_StgReporteExcel_EstadoValidacion
                CHECK (EstadoValidacion IN (''Ok'', ''Error_Compra'', ''Error_Solicitud''));';
END;

IF COL_LENGTH('dbo.Vacaciones_StgReporteExcel', 'DetalleValidacion') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_StgReporteExcel ADD DetalleValidacion NVARCHAR(1000) NULL;
END;

-- 2. Conversión manual de "Legales vencidas" a "Legales_Acumuladas".
IF COL_LENGTH('dbo.Vacaciones_StgReporteExcel', 'ConvertidaAcumulada') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_StgReporteExcel
        ADD ConvertidaAcumulada BIT NOT NULL
            CONSTRAINT DF_StgReporteExcel_ConvertidaAcumulada DEFAULT (0);
END;

IF COL_LENGTH('dbo.Vacaciones_StgReporteExcel', 'Acumuladas') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_StgReporteExcel
        ADD Acumuladas DECIMAL(10,2) NOT NULL
            CONSTRAINT DF_StgReporteExcel_Acumuladas DEFAULT (0);
END;

-- 3. Evidencia de auditoría de la conciliación.
IF COL_LENGTH('dbo.Vacaciones_Conciliacion', 'EvidenciaJSON') IS NULL
BEGIN
    ALTER TABLE dbo.Vacaciones_Conciliacion ADD EvidenciaJSON NVARCHAR(MAX) NULL;
END;

COMMIT TRANSACTION;
