SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'FechaFotografia') IS NULL
    ALTER TABLE dbo.Indicadores_Snapshot_Mensual ADD FechaFotografia date NULL;
IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'FechaFotografia') IS NULL
    ALTER TABLE dbo.Indicadores_Ciclo_Captura ADD FechaFotografia date NULL;
IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'ObjetivoPlanificacion') IS NULL
    ALTER TABLE dbo.Indicadores_Ciclo_Captura ADD ObjetivoPlanificacion decimal(5,2) NOT NULL CONSTRAINT DF_Indicadores_ObjetivoPlanificacion DEFAULT (100.00);
IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'ObjetivoRegistroBuk') IS NULL
    ALTER TABLE dbo.Indicadores_Ciclo_Captura ADD ObjetivoRegistroBuk decimal(5,2) NOT NULL CONSTRAINT DF_Indicadores_ObjetivoRegistroBuk DEFAULT (95.00);
IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'ObjetivoGoce') IS NULL
    ALTER TABLE dbo.Indicadores_Ciclo_Captura ADD ObjetivoGoce decimal(5,2) NOT NULL CONSTRAINT DF_Indicadores_ObjetivoGoce DEFAULT (50.00);

IF OBJECT_ID('dbo.Indicadores_Objetivos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Indicadores_Objetivos
    (
        VigenteDesde date NOT NULL CONSTRAINT PK_Indicadores_Objetivos PRIMARY KEY,
        ObjetivoPlanificacion decimal(5,2) NOT NULL,
        ObjetivoRegistroBuk decimal(5,2) NOT NULL,
        ObjetivoGoce decimal(5,2) NOT NULL,
        CreadoEl datetime2 NOT NULL CONSTRAINT DF_Indicadores_Objetivos_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CreadoPor nvarchar(256) NOT NULL,
        Nota nvarchar(500) NULL,
        CONSTRAINT CK_Indicadores_Objetivos_Rango CHECK
            (ObjetivoPlanificacion BETWEEN 0 AND 100 AND ObjetivoRegistroBuk BETWEEN 0 AND 100 AND ObjetivoGoce BETWEEN 0 AND 100)
    );
END;

IF NOT EXISTS (SELECT 1 FROM dbo.Indicadores_Objetivos WHERE VigenteDesde = '20261201')
    INSERT dbo.Indicadores_Objetivos (VigenteDesde, ObjetivoPlanificacion, ObjetivoRegistroBuk, ObjetivoGoce, CreadoPor, Nota)
    VALUES ('20261201', 100.00, 95.00, 50.00, N'migración 96', N'Objetivos iniciales de cumplimiento vacacional');

-- Índices que incorporan la nueva columna FechaFotografia. Se recrean con SQL dinámico
-- siguiendo el patrón de la migración 93 y solo cuando la definición vigente aún no la incluye,
-- de modo que la migración sea idempotente y no toque datos históricos.
IF EXISTS (
    SELECT 1
    FROM sys.indexes i
    WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
      AND i.name = 'UX_Indicadores_Ciclo_Empleado'
      AND NOT EXISTS (
          SELECT 1
          FROM sys.index_columns ic
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
            AND c.name = 'FechaFotografia' AND ic.is_included_column = 0))
    DROP INDEX UX_Indicadores_Ciclo_Empleado ON dbo.Indicadores_Snapshot_Mensual;

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
                 AND name = 'UX_Indicadores_Ciclo_Empleado')
    EXEC(N'CREATE UNIQUE INDEX UX_Indicadores_Ciclo_Empleado
        ON dbo.Indicadores_Snapshot_Mensual (Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia)');

IF EXISTS (
    SELECT 1
    FROM sys.indexes i
    WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
      AND i.name = 'UX_Indicadores_Captura_Ciclo_Hito_Version'
      AND NOT EXISTS (
          SELECT 1
          FROM sys.index_columns ic
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
            AND c.name = 'FechaFotografia' AND ic.is_included_column = 0))
    DROP INDEX UX_Indicadores_Captura_Ciclo_Hito_Version ON dbo.Indicadores_Ciclo_Captura;

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
                 AND name = 'UX_Indicadores_Captura_Ciclo_Hito_Version')
    EXEC(N'CREATE UNIQUE INDEX UX_Indicadores_Captura_Ciclo_Hito_Version
        ON dbo.Indicadores_Ciclo_Captura (Anio, Mes, CicloHito, VersionCalculo, FechaFotografia)');

-- Se conservan dos endpoints coordinados: primero sigue/cierra ciclos; después abre el actual.
UPDATE dbo.IntegrationEndpoints
SET DisplayName = N'Seguimiento de cumplimiento vacacional',
    Description = N'Actualiza el avance diario, toma fotografías mensuales de los ciclos activos y los cierra al terminar su horizonte.',
    Category = 'InternalProcess', DisplayOrder = 70,
    CronExpression = '0 5 * * *', TimeZoneId = 'America/Lima', RecoveryPolicy = 'Latest',
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = 'indicators-snapshot';

IF NOT EXISTS (
    SELECT 1 FROM dbo.IntegrationEndpoints e
    JOIN dbo.IntegrationConnections c ON c.ConnectionID = e.ConnectionID
    WHERE c.Provider = 'Internal' AND e.Code = 'indicators-opening')
BEGIN
    INSERT dbo.IntegrationEndpoints
        (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AutoRunEnabled,
         AllowManualRun, RecoveryPolicy, PageSize, Category, DisplayOrder, DisplayName, Description)
    SELECT TOP (1) c.ConnectionID, 'indicators-opening', '/opening', '0 5 * * *', 'America/Lima',
        1, 0, 1, 'Latest', 1, 'InternalProcess', 71,
        N'Apertura de ciclo de cumplimiento',
        N'Congela la necesidad crítica del ciclo mensual después de la fotografía y cierre de ciclos activos.'
    FROM dbo.IntegrationConnections c WHERE c.Provider = 'Internal' ORDER BY c.ConnectionID;
END;

UPDATE dbo.IntegrationEndpoints
SET DisplayName = N'Apertura de ciclo de cumplimiento',
    Description = N'Congela la necesidad crítica del ciclo mensual después de la fotografía y cierre de ciclos activos.',
    Category = 'InternalProcess', DisplayOrder = 71,
    CronExpression = '0 5 * * *', TimeZoneId = 'America/Lima', RecoveryPolicy = 'Latest',
    AutoRunEnabled = 0, AllowManualRun = 1,
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = 'indicators-opening';

COMMIT TRANSACTION;
