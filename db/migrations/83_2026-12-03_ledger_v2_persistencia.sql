/* ============================================================================
   Ledger vacacional v2 · Fase 4
   Migración ADITIVA para persistencia, idempotencia, trazabilidad y cierre anual.

   No modifica datos históricos ni ejecuta backfills. Crea Vacaciones_Cierres (no
   existía en producción) y extiende Vacaciones_Movimientos. No crea
   Vacaciones_Periodos. La aplicación no migra sola: este script debe ejecutarse de
   forma controlada y con respaldo previo.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

/* 1. Dimensiones nuevas en Vacaciones_Movimientos. Nullables para no tocar los 904 históricos. */
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD EarningPeriodId NVARCHAR(40) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'PostingKey') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD PostingKey NVARCHAR(200) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'ReversalOfMovementId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD ReversalOfMovementId INT NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceSystem') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD SourceSystem VARCHAR(30) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceRecordKey') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD SourceRecordKey NVARCHAR(200) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceHash') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD SourceHash VARCHAR(64) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'OpeningRunId') IS NULL
    ALTER TABLE dbo.Vacaciones_Movimientos ADD OpeningRunId INT NULL;
GO

/* 2. Adaptar CHECK para admitir contrapartidas exactas sin relajar los asientos normales.
      Goce normal sigue siendo negativo; Devengo normal sigue siendo positivo.
      Solo una contrapartida enlazada puede llevar el signo opuesto. */
IF OBJECT_ID('CK_Mov_Goce_Solicitud', 'C') IS NOT NULL
    ALTER TABLE dbo.Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Goce_Solicitud;
GO
ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Goce_Solicitud CHECK (
    TipoMovimiento <> 'Goce'
    OR (ReferenciaTipo = 'Solicitud' AND ReferenciaID IS NOT NULL
        AND (Dias < 0 OR ReversalOfMovementId IS NOT NULL))
);
GO

IF OBJECT_ID('CK_Mov_Devengo_Positivo', 'C') IS NOT NULL
    ALTER TABLE dbo.Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Devengo_Positivo;
GO
ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Devengo_Positivo CHECK (
    TipoMovimiento <> 'Devengo'
    OR Dias > 0
    OR ReversalOfMovementId IS NOT NULL
);
GO

/* 3. Un movimiento no puede ser su propia contrapartida. */
IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = 'CK_Mov_Reverso_NoSelf'
      AND parent_object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Reverso_NoSelf
        CHECK (ReversalOfMovementId IS NULL OR ReversalOfMovementId <> MovimientoID);
END
GO

/* 3. El índice único legado por referencia impide convivir con reversos y nuevas
      contrapartidas del mismo hecho. Se reemplaza por un índice de consulta; la
      unicidad V2 la garantizan UX_Mov_PostingKey, UX_Mov_Reverso y las validaciones
      de servicio (un único Goce efectivo por solicitud). */
IF EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Mov_Idempotencia'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    DROP INDEX UX_Mov_Idempotencia ON dbo.Vacaciones_Movimientos;
END
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Mov_Referencia'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE INDEX IX_Mov_Referencia
        ON dbo.Vacaciones_Movimientos (ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo);
END
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Mov_Idempotencia_Legacy'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE UNIQUE INDEX UX_Mov_Idempotencia_Legacy
        ON dbo.Vacaciones_Movimientos (ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo)
        WHERE ReferenciaID IS NOT NULL AND Estado = 'Vigente'
          AND PostingKey IS NULL AND ReversalOfMovementId IS NULL;
END
GO

/* 3b. Idempotencia por hecho de negocio. Los históricos sin PostingKey quedan fuera. */
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Mov_PostingKey'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE UNIQUE INDEX UX_Mov_PostingKey
        ON dbo.Vacaciones_Movimientos (PostingKey)
        WHERE PostingKey IS NOT NULL AND Estado = 'Vigente';
END
GO

/* 4. Una sola contrapartida vigente por asiento original. */
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Mov_Reverso'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE UNIQUE INDEX UX_Mov_Reverso
        ON dbo.Vacaciones_Movimientos (ReversalOfMovementId)
        WHERE ReversalOfMovementId IS NOT NULL AND Estado = 'Vigente';
END
GO

/* 5. Índices de consulta por vínculo/período y por origen. */
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Mov_Vinculo_Periodo_Bolsa'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE INDEX IX_Mov_Vinculo_Periodo_Bolsa
        ON dbo.Vacaciones_Movimientos (VinculoLaboralId, Periodo, Bolsa);
END
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Mov_Source'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    CREATE INDEX IX_Mov_Source
        ON dbo.Vacaciones_Movimientos (SourceSystem, SourceRecordKey);
END
GO

/* 6. FK de la contrapartida hacia su asiento original. */
IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys
    WHERE name = 'FK_Mov_Reverso'
      AND parent_object_id = OBJECT_ID('dbo.Vacaciones_Movimientos'))
BEGIN
    ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT FK_Mov_Reverso
        FOREIGN KEY (ReversalOfMovementId)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);
END
GO

/* 7. Tabla de cierres anuales únicos (Vacaciones_Cierres no existía en producción). */
IF OBJECT_ID('dbo.Vacaciones_Cierres', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Cierres
    (
        CierreID INT IDENTITY(1,1) NOT NULL,
        EmployeeID INT NOT NULL,
        EmpleadoPeriodoID INT NULL,
        VinculoLaboralId NVARCHAR(80) NULL,
        EarningPeriodId NVARCHAR(40) NULL,
        Periodo NVARCHAR(20) NULL,
        FechaCorte DATE NOT NULL,
        DiasDevengados DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Devengados DEFAULT (0),
        DiasGozados DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Gozados DEFAULT (0),
        DerechosReconocidos DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Reconocidos DEFAULT (0),
        DiasCompensados DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Compensados DEFAULT (0),
        SaldoCierre DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Saldo DEFAULT (0),
        MovimientoID INT NULL,
        CerradoPor NVARCHAR(150) NULL,
        CerradoEl DATETIME2 NOT NULL CONSTRAINT DF_Cierre_CerradoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Vacaciones_Cierres PRIMARY KEY CLUSTERED (CierreID),
        CONSTRAINT FK_Cierre_Empleados FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID),
        CONSTRAINT FK_Cierre_EmpleadoPeriodo FOREIGN KEY (EmpleadoPeriodoID) REFERENCES dbo.EmpleadoPeriodos (PeriodoID),
        CONSTRAINT FK_Cierre_Movimiento FOREIGN KEY (MovimientoID) REFERENCES dbo.Vacaciones_Movimientos (MovimientoID)
    );
END
GO
IF COL_LENGTH('dbo.Vacaciones_Cierres', 'VinculoLaboralId') IS NULL
    ALTER TABLE dbo.Vacaciones_Cierres ADD VinculoLaboralId NVARCHAR(80) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Cierres', 'EarningPeriodId') IS NULL
    ALTER TABLE dbo.Vacaciones_Cierres ADD EarningPeriodId NVARCHAR(40) NULL;
GO
IF COL_LENGTH('dbo.Vacaciones_Cierres', 'DerechosReconocidos') IS NULL
    ALTER TABLE dbo.Vacaciones_Cierres ADD DerechosReconocidos DECIMAL(10,2) NOT NULL CONSTRAINT DF_Cierre_Reconocidos_Add DEFAULT (0);
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Cierre_Empleado_Vinculo_Periodo'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Cierres'))
BEGIN
    CREATE UNIQUE INDEX UX_Cierre_Empleado_Vinculo_Periodo
        ON dbo.Vacaciones_Cierres (EmployeeID, VinculoLaboralId, Periodo)
        WHERE VinculoLaboralId IS NOT NULL AND Periodo IS NOT NULL;
END
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Cierre_Empleado_Fecha'
      AND object_id = OBJECT_ID('dbo.Vacaciones_Cierres'))
BEGIN
    CREATE INDEX IX_Cierre_Empleado_Fecha
        ON dbo.Vacaciones_Cierres (EmployeeID, FechaCorte);
END
GO

COMMIT TRANSACTION;
GO

/* Verificación de solo lectura posterior. */
SELECT
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'VinculoLaboralId') AS Mov_VinculoLaboralId,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'EarningPeriodId') AS Mov_EarningPeriodId,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'PostingKey') AS Mov_PostingKey,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'ReversalOfMovementId') AS Mov_ReversalOfMovementId,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceSystem') AS Mov_SourceSystem,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceRecordKey') AS Mov_SourceRecordKey,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'SourceHash') AS Mov_SourceHash,
    COL_LENGTH('dbo.Vacaciones_Movimientos', 'OpeningRunId') AS Mov_OpeningRunId;
GO

SELECT
    COL_LENGTH('dbo.Vacaciones_Cierres', 'VinculoLaboralId') AS Cierre_VinculoLaboralId,
    COL_LENGTH('dbo.Vacaciones_Cierres', 'EarningPeriodId') AS Cierre_EarningPeriodId,
    COL_LENGTH('dbo.Vacaciones_Cierres', 'DerechosReconocidos') AS Cierre_DerechosReconocidos,
    COL_LENGTH('dbo.Vacaciones_Cierres', 'DiasCompensados') AS Cierre_DiasCompensados,
    COL_LENGTH('dbo.Vacaciones_Cierres', 'MovimientoID') AS Cierre_MovimientoID;
GO

SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name AS Indice,
    i.is_unique,
    i.has_filter
FROM sys.indexes i
WHERE i.object_id IN (OBJECT_ID('dbo.Vacaciones_Movimientos'), OBJECT_ID('dbo.Vacaciones_Cierres'))
  AND i.name IN ('UX_Mov_PostingKey','UX_Mov_Reverso','IX_Mov_Referencia','UX_Mov_Idempotencia_Legacy',
                 'UX_Mov_Vinculo_Periodo_Bolsa','IX_Mov_Source',
                 'UX_Cierre_Empleado_Vinculo_Periodo','IX_Cierre_Empleado_Fecha')
ORDER BY Tabla, Indice;
GO

SELECT
    OBJECT_NAME(parent_object_id) AS Tabla,
    name AS ForeignKey
FROM sys.foreign_keys
WHERE name IN ('FK_Mov_Reverso','FK_Cierre_Empleados','FK_Cierre_EmpleadoPeriodo','FK_Cierre_Movimiento')
ORDER BY Tabla, ForeignKey;
GO
