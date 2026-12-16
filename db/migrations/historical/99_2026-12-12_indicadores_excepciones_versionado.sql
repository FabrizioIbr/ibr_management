-- 2026-12-12: Indicadores provisionales, versionado de capturas y excepciones por colaborador.
-- Aditivo, transaccional e idempotente. No crea Indicadores_Necesidad ni modifica Ledger V2/FIFO/reglas.
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'UniversoEsperado') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Captura
            ADD UniversoEsperado int NOT NULL CONSTRAINT DF_Indicadores_Captura_Esperado DEFAULT (0);
    IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'UniversoEvaluado') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Captura
            ADD UniversoEvaluado int NOT NULL CONSTRAINT DF_Indicadores_Captura_Evaluado DEFAULT (0);
    IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'UniversoIndeterminado') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Captura
            ADD UniversoIndeterminado int NOT NULL CONSTRAINT DF_Indicadores_Captura_Indeterminado DEFAULT (0);
    IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'UniversoExcluidoJustificado') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Captura
            ADD UniversoExcluidoJustificado int NOT NULL CONSTRAINT DF_Indicadores_Captura_Excluido DEFAULT (0);
    IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'CapturaVersion') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Captura
            ADD CapturaVersion smallint NOT NULL CONSTRAINT DF_Indicadores_Captura_Version DEFAULT (1);

    IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'CapturaVersion') IS NULL
        ALTER TABLE dbo.Indicadores_Snapshot_Mensual
            ADD CapturaVersion smallint NOT NULL CONSTRAINT DF_Indicadores_Snapshot_Version DEFAULT (1);
    IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'EsProvisional') IS NULL
        ALTER TABLE dbo.Indicadores_Snapshot_Mensual
            ADD EsProvisional bit NOT NULL CONSTRAINT DF_Indicadores_Snapshot_Provisional DEFAULT (0);

    IF COL_LENGTH('dbo.Indicadores_Ciclo_Necesidad_Detalle', 'NeedKey') IS NULL
        ALTER TABLE dbo.Indicadores_Ciclo_Necesidad_Detalle
            ADD NeedKey varchar(64) NULL;

    -- Contadores históricos: una foto finalizada sin los nuevos contadores se interpreta como
    -- completamente evaluada, nunca como cero evaluado. No se tocan métricas ni snapshots.
    EXEC sys.sp_executesql N'
        UPDATE dbo.Indicadores_Ciclo_Captura
        SET UniversoEvaluado = CASE WHEN UniversoEvaluado = 0 THEN FilasCapturadas ELSE UniversoEvaluado END,
            UniversoEsperado = CASE WHEN UniversoEsperado = 0 AND FilasCapturadas > 0 THEN FilasCapturadas ELSE UniversoEsperado END,
            UniversoIndeterminado = CASE WHEN UniversoIndeterminado < 0 THEN 0 ELSE UniversoIndeterminado END,
            UniversoExcluidoJustificado = CASE WHEN UniversoExcluidoJustificado < 0 THEN 0 ELSE UniversoExcluidoJustificado END
        WHERE Finalizada = 1;';

    DECLARE @definition nvarchar(max);

    SELECT @definition = (
        SELECT STRING_AGG(c.name, N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
        FROM sys.indexes i
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
          AND i.name = 'UX_Indicadores_Ciclo_Empleado' AND i.is_unique = 1);
    IF ISNULL(@definition, N'') <> N'Anio,Mes,EmployeeID,CicloHito,VersionCalculo,FechaFotografia,CapturaVersion'
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
                   AND name = 'UX_Indicadores_Ciclo_Empleado')
            DROP INDEX UX_Indicadores_Ciclo_Empleado ON dbo.Indicadores_Snapshot_Mensual;
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_Indicadores_Ciclo_Empleado
            ON dbo.Indicadores_Snapshot_Mensual (Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia, CapturaVersion);';
    END

    SET @definition = NULL;
    SELECT @definition = (
        SELECT STRING_AGG(c.name, N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
        FROM sys.indexes i
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
          AND i.name = 'UX_Indicadores_Captura_Ciclo_Hito_Version' AND i.is_unique = 1);
    IF ISNULL(@definition, N'') <> N'Anio,Mes,CicloHito,VersionCalculo,FechaFotografia,CapturaVersion'
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
                   AND name = 'UX_Indicadores_Captura_Ciclo_Hito_Version')
            DROP INDEX UX_Indicadores_Captura_Ciclo_Hito_Version ON dbo.Indicadores_Ciclo_Captura;
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_Indicadores_Captura_Ciclo_Hito_Version
            ON dbo.Indicadores_Ciclo_Captura (Anio, Mes, CicloHito, VersionCalculo, FechaFotografia, CapturaVersion);';
    END

    -- Índice antiguo de la versión inicial de 99: se retira solo si existe con el nombre anterior.
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle')
               AND name = 'IX_Indicadores_Necesidad_Snapshot_NeedKey')
        DROP INDEX IX_Indicadores_Necesidad_Snapshot_NeedKey ON dbo.Indicadores_Ciclo_Necesidad_Detalle;

    SET @definition = NULL;
    SELECT @definition = (
        SELECT STRING_AGG(c.name, N',') WITHIN GROUP (ORDER BY ic.key_ordinal)
        FROM sys.indexes i
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle')
          AND i.name = 'UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase' AND i.is_unique = 1);
    IF ISNULL(@definition, N'') <> N'SnapshotID,NeedKey,Clasificacion'
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle')
                   AND name = 'UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase')
            DROP INDEX UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase ON dbo.Indicadores_Ciclo_Necesidad_Detalle;
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase
            ON dbo.Indicadores_Ciclo_Necesidad_Detalle (SnapshotID, NeedKey, Clasificacion)
            WHERE NeedKey IS NOT NULL;';
    END

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle')
                   AND name = 'IX_Indicadores_Necesidad_NeedKey')
        EXEC sys.sp_executesql N'CREATE INDEX IX_Indicadores_Necesidad_NeedKey
            ON dbo.Indicadores_Ciclo_Necesidad_Detalle (NeedKey);';

    IF OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion', 'U') IS NULL
    BEGIN
        CREATE TABLE dbo.Indicadores_Ciclo_Excepcion
        (
            ExceptionID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Indicadores_Excepcion PRIMARY KEY,
            CaptureID int NULL,
            Anio smallint NOT NULL,
            Mes tinyint NOT NULL,
            CicloHito varchar(20) NOT NULL,
            VersionCalculo smallint NOT NULL,
            CapturaVersion smallint NOT NULL CONSTRAINT DF_Indicadores_Excepcion_Version DEFAULT (1),
            FechaFotografia date NULL,
            EmployeeID int NOT NULL,
            TipoExcepcion varchar(40) NOT NULL,
            Estado varchar(30) NOT NULL,
            Motivo varchar(500) NOT NULL,
            VinculoLaboralId nvarchar(80) NULL,
            EarningPeriodId nvarchar(40) NULL,
            Periodo varchar(20) NULL,
            Bolsa varchar(30) NULL,
            FechaVencimiento date NULL,
            NeedKey varchar(64) NULL,
            DiasConocidos decimal(12,4) NULL,
            DiasIndeterminados bit NOT NULL CONSTRAINT DF_Indicadores_Excepcion_Indeterminado DEFAULT (1),
            Evidencia nvarchar(2000) NULL,
            DetectadoEnUtc datetime2 NOT NULL,
            ResueltoEnUtc datetime2 NULL,
            ResueltoPor nvarchar(150) NULL,
            EvaluacionOrigenId bigint NULL,
            EvaluacionResolucionId bigint NULL,
            CONSTRAINT CK_Indicadores_Excepcion_Mes CHECK (Mes BETWEEN 1 AND 12),
            CONSTRAINT CK_Indicadores_Excepcion_Anio CHECK (Anio BETWEEN 2000 AND 2100),
            CONSTRAINT FK_Indicadores_Excepcion_Captura FOREIGN KEY (CaptureID)
                REFERENCES dbo.Indicadores_Ciclo_Captura(CaptureID),
            CONSTRAINT FK_Indicadores_Excepcion_Empleado FOREIGN KEY (EmployeeID)
                REFERENCES dbo.Empleados(EmployeeID)
        );
    END

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion')
                   AND name = 'IX_Indicadores_Excepcion_Captura_Empleado')
        EXEC sys.sp_executesql N'CREATE INDEX IX_Indicadores_Excepcion_Captura_Empleado
            ON dbo.Indicadores_Ciclo_Excepcion (Anio, Mes, CicloHito, CapturaVersion, EmployeeID);';
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion')
                   AND name = 'IX_Indicadores_Excepcion_Empleado_Estado')
        EXEC sys.sp_executesql N'CREATE INDEX IX_Indicadores_Excepcion_Empleado_Estado
            ON dbo.Indicadores_Ciclo_Excepcion (EmployeeID, Estado);';
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Excepcion')
                   AND name = 'IX_Indicadores_Excepcion_NeedKey')
        EXEC sys.sp_executesql N'CREATE INDEX IX_Indicadores_Excepcion_NeedKey
            ON dbo.Indicadores_Ciclo_Excepcion (NeedKey);';

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;


