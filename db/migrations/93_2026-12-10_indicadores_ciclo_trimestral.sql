SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'CicloHito') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD CicloHito varchar(20) NOT NULL CONSTRAINT DF_Indicadores_CicloHito DEFAULT ('operativo');

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'VersionCalculo') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD VersionCalculo smallint NOT NULL CONSTRAINT DF_Indicadores_VersionCalculo DEFAULT (1);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'FechaReferencia') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual ADD FechaReferencia date NULL;

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasNecesariosVencidos') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasNecesariosVencidos decimal(10,2) NOT NULL CONSTRAINT DF_Indicadores_NecesariosVencidos DEFAULT (0);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasNecesariosPorVencer') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasNecesariosPorVencer decimal(10,2) NOT NULL CONSTRAINT DF_Indicadores_NecesariosPorVencer DEFAULT (0);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasCubiertosVencidos') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasCubiertosVencidos decimal(10,2) NOT NULL CONSTRAINT DF_Indicadores_CubiertosVencidos DEFAULT (0);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasNecesariosTransicion') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasNecesariosTransicion decimal(12,4) NOT NULL CONSTRAINT DF_Indicadores_NecesariosTransicion DEFAULT (0);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasNecesariosOperativoCarry') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasNecesariosOperativoCarry decimal(12,4) NOT NULL CONSTRAINT DF_Indicadores_NecesariosOperativoCarry DEFAULT (0);

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'DiasCubiertosPorVencer') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual
        ADD DiasCubiertosPorVencer decimal(10,2) NOT NULL CONSTRAINT DF_Indicadores_CubiertosPorVencer DEFAULT (0);

-- Ledger V2 carries fractional allocations. Widen existing persisted metrics without changing values.
DECLARE @column sysname, @sql nvarchar(max);
DECLARE metric_columns CURSOR LOCAL FAST_FORWARD FOR
    SELECT name FROM sys.columns
    WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
      AND name IN ('DiasNecesarios','DiasNecesariosVencidos','DiasNecesariosPorVencer','DiasNecesariosOperativoCarry',
        'DiasCubiertosVencidos','DiasCubiertosPorVencer','DiasNecesariosDevengo','DiasSaldoRiesgo',
        'DiasSaldoDevengo','DiasPlanificados','DiasRegistrados','DiasEjecutados','DiasPlanificadosTotal',
        'DiasRegistradosTotal','DiasEjecutadosTotal','DiasCortadosPorVencimiento','DiasRegistradosSinPlan',
        'DiasSinVencimiento','SaldoDisponible','DiasExcluidosPolitica','DiasTruncosExcluidos');
OPEN metric_columns;
FETCH NEXT FROM metric_columns INTO @column;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'ALTER TABLE dbo.Indicadores_Snapshot_Mensual ALTER COLUMN ' + QUOTENAME(@column) + N' decimal(12,4) NOT NULL';
    EXEC sys.sp_executesql @sql;
    FETCH NEXT FROM metric_columns INTO @column;
END;
CLOSE metric_columns;
DEALLOCATE metric_columns;

IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
           AND key_index_id = (SELECT index_id FROM sys.indexes
             WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND name = 'UX_Indicadores_Periodo_Empleado'))
BEGIN
    ;THROW 51093, 'UX_Indicadores_Periodo_Empleado es clave referenciada por una FK; revisar dependencias antes de migrar.', 1;
END;

IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
           AND name = 'UX_Indicadores_Periodo_Empleado')
    DROP INDEX UX_Indicadores_Periodo_Empleado ON dbo.Indicadores_Snapshot_Mensual;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
               AND name = 'UX_Indicadores_Ciclo_Empleado')
    EXEC(N'CREATE UNIQUE INDEX UX_Indicadores_Ciclo_Empleado
        ON dbo.Indicadores_Snapshot_Mensual (Anio, Mes, EmployeeID, CicloHito, VersionCalculo)');

IF OBJECT_ID('dbo.Indicadores_Ciclo_Captura', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Indicadores_Ciclo_Captura
    (
        CaptureID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Indicadores_Ciclo_Captura PRIMARY KEY,
        Anio smallint NOT NULL,
        Mes tinyint NOT NULL,
        CicloHito varchar(20) NOT NULL,
        VersionCalculo smallint NOT NULL,
        InicioHorizonte date NOT NULL,
        FinHorizonte date NOT NULL,
        FechaProgramada date NOT NULL,
        FechaReferencia date NOT NULL,
        FechaCapturaUtc datetime2 NULL,
        Estado varchar(20) NOT NULL,
        UniversoEsperado int NOT NULL,
        FilasCapturadas int NOT NULL,
        Finalizada bit NOT NULL,
        CONSTRAINT CK_Indicadores_Ciclo_Captura_Conteos CHECK
            (UniversoEsperado >= 0 AND FilasCapturadas >= 0 AND FilasCapturadas <= UniversoEsperado),
        CONSTRAINT CK_Indicadores_Ciclo_Captura_Horizonte CHECK (FinHorizonte >= InicioHorizonte)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
               AND name = 'UX_Indicadores_Captura_Ciclo_Hito_Version')
    CREATE UNIQUE INDEX UX_Indicadores_Captura_Ciclo_Hito_Version
        ON dbo.Indicadores_Ciclo_Captura (Anio, Mes, CicloHito, VersionCalculo);

IF OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Indicadores_Ciclo_Necesidad_Detalle
    (
        DetailID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Indicadores_Ciclo_Necesidad PRIMARY KEY,
        SnapshotID int NOT NULL,
        EmployeeID int NOT NULL,
        LedgerID int NOT NULL,
        Periodo varchar(20) NOT NULL,
        VinculoLaboralId nvarchar(80) NULL,
        EarningPeriodId nvarchar(40) NULL,
        Bolsa varchar(30) NOT NULL,
        FechaVencimiento date NOT NULL,
        Clasificacion varchar(15) NOT NULL,
        DiasNecesarios decimal(12,4) NOT NULL,
        InicioHorizonte date NOT NULL,
        FinHorizonte date NOT NULL,
        CONSTRAINT FK_Indicadores_Necesidad_Snapshot FOREIGN KEY (SnapshotID)
            REFERENCES dbo.Indicadores_Snapshot_Mensual(SnapshotID),
        CONSTRAINT FK_Indicadores_Necesidad_Empleado FOREIGN KEY (EmployeeID)
            REFERENCES dbo.Empleados(EmployeeID),
        CONSTRAINT FK_Indicadores_Necesidad_Ledger FOREIGN KEY (LedgerID)
            REFERENCES dbo.Vacaciones_LedgerFinal(LedgerID),
        CONSTRAINT CK_Indicadores_Necesidad_Clasificacion CHECK (Clasificacion IN ('vencido','por-vencer')),
        CONSTRAINT CK_Indicadores_Necesidad_Dias CHECK (DiasNecesarios > 0),
        CONSTRAINT CK_Indicadores_Necesidad_Horizonte CHECK (FinHorizonte >= InicioHorizonte)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle')
               AND name = 'UX_Indicadores_Necesidad_Snapshot_Ledger_Clase')
    CREATE UNIQUE INDEX UX_Indicadores_Necesidad_Snapshot_Ledger_Clase
        ON dbo.Indicadores_Ciclo_Necesidad_Detalle (SnapshotID, LedgerID, Clasificacion);

COMMIT TRANSACTION;
