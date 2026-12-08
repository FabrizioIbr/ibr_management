-- 88_2026-12-06_historico_compras_convenios.sql
-- Ampliación mínima para la incorporación documental histórica de compras y acumulaciones.
-- Versión corregida: índices y restricciones que dependen de columnas nuevas se ejecutan con
-- sp_executesql para evitar errores 207 (nombre de columna no válido) en la compilación del lote.
-- NO ejecutar automáticamente. Revisar y ejecutar manualmente.
-- Requiere que MovimientoID y NumeroDocumentoLegal ya existan (confirmado en SQL Server).

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH('dbo.Acuerdos_Compra', 'MovimientoID') IS NULL
        THROW 50001, 'Falta Acuerdos_Compra.MovimientoID; no se aplica el script.', 1;
    IF COL_LENGTH('dbo.Acuerdos_Compra', 'NumeroDocumentoLegal') IS NULL
        THROW 50002, 'Falta Acuerdos_Compra.NumeroDocumentoLegal; no se aplica el script.', 1;
    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'MovimientoID') IS NULL
        THROW 50003, 'Falta Convenios_Acumulacion.MovimientoID; no se aplica el script.', 1;
    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'NumeroDocumentoLegal') IS NULL
        THROW 50004, 'Falta Convenios_Acumulacion.NumeroDocumentoLegal; no se aplica el script.', 1;

    -- -------------------- Acuerdos_Compra --------------------
    IF COL_LENGTH('dbo.Acuerdos_Compra', 'EsHistorico') IS NULL
        ALTER TABLE dbo.Acuerdos_Compra
            ADD EsHistorico BIT NOT NULL
                CONSTRAINT DF_Compras_EsHistorico DEFAULT (0);

    IF COL_LENGTH('dbo.Acuerdos_Compra', 'EstadoContable') IS NULL
        ALTER TABLE dbo.Acuerdos_Compra
            ADD EstadoContable VARCHAR(30) NULL;

    IF COL_LENGTH('dbo.Acuerdos_Compra', 'SourceRecordKey') IS NULL
        ALTER TABLE dbo.Acuerdos_Compra
            ADD SourceRecordKey NVARCHAR(200) NULL;

    IF COL_LENGTH('dbo.Acuerdos_Compra', 'VinculoLaboralId') IS NULL
        ALTER TABLE dbo.Acuerdos_Compra
            ADD VinculoLaboralId NVARCHAR(80) NULL;

    IF COL_LENGTH('dbo.Acuerdos_Compra', 'EarningPeriodId') IS NULL
        ALTER TABLE dbo.Acuerdos_Compra
            ADD EarningPeriodId NVARCHAR(40) NULL;

    IF EXISTS (
        SELECT 1
        FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.Acuerdos_Compra')
          AND name = N'FechaDocumento'
          AND is_nullable = 0)
        ALTER TABLE dbo.Acuerdos_Compra ALTER COLUMN FechaDocumento DATE NULL;

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'UX_Compras_SourceRecordKey'
          AND object_id = OBJECT_ID(N'dbo.Acuerdos_Compra'))
        EXEC sp_executesql N'
            CREATE UNIQUE INDEX UX_Compras_SourceRecordKey
                ON dbo.Acuerdos_Compra (SourceRecordKey)
                WHERE SourceRecordKey IS NOT NULL;';

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'IX_Compras_Empleado_Periodo_Historico'
          AND object_id = OBJECT_ID(N'dbo.Acuerdos_Compra'))
        EXEC sp_executesql N'
            CREATE INDEX IX_Compras_Empleado_Periodo_Historico
                ON dbo.Acuerdos_Compra (EmployeeID, PeriodoComprado, EsHistorico);';

    -- -------------------- Convenios_Acumulacion --------------------
    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'EsHistorico') IS NULL
        ALTER TABLE dbo.Convenios_Acumulacion
            ADD EsHistorico BIT NOT NULL
                CONSTRAINT DF_Convenios_EsHistorico DEFAULT (0);

    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'EstadoContable') IS NULL
        ALTER TABLE dbo.Convenios_Acumulacion
            ADD EstadoContable VARCHAR(30) NULL;

    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'SourceRecordKey') IS NULL
        ALTER TABLE dbo.Convenios_Acumulacion
            ADD SourceRecordKey NVARCHAR(200) NULL;

    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'VinculoLaboralId') IS NULL
        ALTER TABLE dbo.Convenios_Acumulacion
            ADD VinculoLaboralId NVARCHAR(80) NULL;

    IF COL_LENGTH('dbo.Convenios_Acumulacion', 'EarningPeriodId') IS NULL
        ALTER TABLE dbo.Convenios_Acumulacion
            ADD EarningPeriodId NVARCHAR(40) NULL;

    IF EXISTS (
        SELECT 1
        FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion')
          AND name = N'FechaDocumento'
          AND is_nullable = 0)
        ALTER TABLE dbo.Convenios_Acumulacion ALTER COLUMN FechaDocumento DATE NULL;

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'UX_Convenios_SourceRecordKey'
          AND object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion'))
        EXEC sp_executesql N'
            CREATE UNIQUE INDEX UX_Convenios_SourceRecordKey
                ON dbo.Convenios_Acumulacion (SourceRecordKey)
                WHERE SourceRecordKey IS NOT NULL;';

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'IX_Convenios_Empleado_Periodo_Historico'
          AND object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion'))
        EXEC sp_executesql N'
            CREATE INDEX IX_Convenios_Empleado_Periodo_Historico
                ON dbo.Convenios_Acumulacion (EmployeeID, PeriodoAcumulado, EsHistorico);';

    -- -------------------- Restricciones de estado contable --------------------
    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE name = N'CK_Compras_EstadoContable'
          AND parent_object_id = OBJECT_ID(N'dbo.Acuerdos_Compra'))
        EXEC sp_executesql N'
            ALTER TABLE dbo.Acuerdos_Compra WITH CHECK
                ADD CONSTRAINT CK_Compras_EstadoContable
                CHECK (EstadoContable IS NULL
                       OR EstadoContable IN (''PendienteAplicacion'',''YaContabilizado'',''SinImpacto'',''Revertido''));';

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE name = N'CK_Convenios_EstadoContable'
          AND parent_object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion'))
        EXEC sp_executesql N'
            ALTER TABLE dbo.Convenios_Acumulacion WITH CHECK
                ADD CONSTRAINT CK_Convenios_EstadoContable
                CHECK (EstadoContable IS NULL
                       OR EstadoContable IN (''PendienteAplicacion'',''YaContabilizado'',''SinImpacto'',''Revertido''));';

    -- -------------------- Integridad de históricos --------------------
    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE name = N'CK_Compras_Historico_Integridad'
          AND parent_object_id = OBJECT_ID(N'dbo.Acuerdos_Compra'))
        EXEC sp_executesql N'
            ALTER TABLE dbo.Acuerdos_Compra WITH CHECK
                ADD CONSTRAINT CK_Compras_Historico_Integridad CHECK (
                    EsHistorico = 0
                    OR (
                        SourceRecordKey IS NOT NULL
                        AND LEN(LTRIM(RTRIM(SourceRecordKey))) > 0
                        AND VinculoLaboralId IS NOT NULL
                        AND LEN(LTRIM(RTRIM(VinculoLaboralId))) > 0
                        AND EarningPeriodId IS NOT NULL
                        AND LEN(LTRIM(RTRIM(EarningPeriodId))) > 0
                        AND EstadoContable IS NOT NULL
                        AND EstadoContable = ''YaContabilizado''
                    )
                );';

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE name = N'CK_Convenios_Historico_Integridad'
          AND parent_object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion'))
        EXEC sp_executesql N'
            ALTER TABLE dbo.Convenios_Acumulacion WITH CHECK
                ADD CONSTRAINT CK_Convenios_Historico_Integridad CHECK (
                    EsHistorico = 0
                    OR (
                        SourceRecordKey IS NOT NULL
                        AND LEN(LTRIM(RTRIM(SourceRecordKey))) > 0
                        AND VinculoLaboralId IS NOT NULL
                        AND LEN(LTRIM(RTRIM(VinculoLaboralId))) > 0
                        AND EarningPeriodId IS NOT NULL
                        AND LEN(LTRIM(RTRIM(EarningPeriodId))) > 0
                        AND EstadoContable IS NOT NULL
                        AND EstadoContable = ''SinImpacto''
                    )
                );';

    -- -------------------- Auditoría de incorporación --------------------
    IF OBJECT_ID(N'dbo.Remuneraciones_Historico_Auditoria', N'U') IS NULL
        EXEC sp_executesql N'
            CREATE TABLE dbo.Remuneraciones_Historico_Auditoria
            (
                Id INT IDENTITY(1,1) NOT NULL
                    CONSTRAINT PK_Remuneraciones_Historico_Auditoria PRIMARY KEY,
                Accion VARCHAR(40) NOT NULL,
                Actor VARCHAR(150) NOT NULL,
                Tipo VARCHAR(20) NOT NULL,
                SourceRecordKey NVARCHAR(200) NOT NULL,
                EmployeeID INT NOT NULL,
                Periodo VARCHAR(20) NOT NULL,
                Dias DECIMAL(10,2) NOT NULL,
                MovimientoID INT NULL,
                Detalle VARCHAR(2000) NULL,
                Fecha DATETIME2 NOT NULL,
                CONSTRAINT FK_Hist_Audit_Empleado
                    FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados(EmployeeID)
            );';

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'IX_Hist_Audit_SourceRecordKey'
          AND object_id = OBJECT_ID(N'dbo.Remuneraciones_Historico_Auditoria'))
        EXEC sp_executesql N'
            CREATE INDEX IX_Hist_Audit_SourceRecordKey
                ON dbo.Remuneraciones_Historico_Auditoria (SourceRecordKey);';

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = N'IX_Hist_Audit_Tipo_Fecha'
          AND object_id = OBJECT_ID(N'dbo.Remuneraciones_Historico_Auditoria'))
        EXEC sp_executesql N'
            CREATE INDEX IX_Hist_Audit_Tipo_Fecha
                ON dbo.Remuneraciones_Historico_Auditoria (Tipo, Fecha);';

    COMMIT TRANSACTION;
    PRINT 'Migración 88 aplicada: histórico de compras y convenios habilitado.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
GO
