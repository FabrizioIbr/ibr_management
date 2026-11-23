-- 2026-11-18: RESET ARQUITECTÓNICO — esquema limpio de 4 capas para vacaciones.
--
--   Capa 1 (Excel)     Vacaciones_ReporteExcel   filas CRUDAS del Excel de Buk por DNI × Periodo × Tipo.
--   Capa 2 (Local)     Convenios_Acumulacion / Acuerdos_Compra  SE MANTIENEN (el rename a
--                      Vacaciones_Convenios / Vacaciones_Compras se coordina con el portal de
--                      Remuneraciones en una fase aparte; hoy solo se referencia, no se toca).
--   Capa 3 (API)       Vacaciones_ApiBuk         espejo de earned_vacations (devengos de Buk).
--                      Solicitudes_Vacaciones    NO SE TOCA (requests, ya correcto).
--   Capa 4 (Final)     Vacaciones_LedgerFinal    consolidado Legales / Legales_Vencidas / Acumuladas.
--   Auditoría          Vacaciones_Conciliacion   cruza C1 vs C3 vs C2 y marca deltas por concepto.
--
--   Se ELIMINA el subsystem que mezclaba capas en una sola tabla:
--     Vacaciones_Periodos, Vacaciones_MasterSnapshot, Vacaciones_MasterState, Auditoria_Discrepancias.
--
-- ESCUDO: el borrado solo ocurre si existe el backup Verificado (Vacaciones_Periodos_Bak_20261114).
--   Si falta, el script aborta sin tocar nada.
-- Idempotente: se puede volver a ejecutar. La app NO aplica este script: se corre a mano.

SET NOCOUNT ON;
GO

-- ---------------------------------------------------------------------------
-- 0. Escudo de respaldo obligatorio
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_Periodos_Bak_20261114', N'U') IS NULL
BEGIN
    THROW 50001, 'Reset abortado: no existe el backup Vacaciones_Periodos_Bak_20261114. Generar respaldo antes de continuar.', 1;
END
GO

-- ---------------------------------------------------------------------------
-- 1. DROP de las tablas legadas (hijos antes que padres por la FK MasterState->Snapshot)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_MasterState', N'U') IS NOT NULL
    DROP TABLE [Vacaciones_MasterState];
GO
IF OBJECT_ID(N'Vacaciones_MasterSnapshot', N'U') IS NOT NULL
    DROP TABLE [Vacaciones_MasterSnapshot];
GO
IF OBJECT_ID(N'Auditoria_Discrepancias', N'U') IS NOT NULL
    DROP TABLE [Auditoria_Discrepancias];
GO
IF OBJECT_ID(N'Vacaciones_Periodos', N'U') IS NOT NULL
    DROP TABLE [Vacaciones_Periodos];
GO

-- ---------------------------------------------------------------------------
-- 2. CAPA 1 — Vacaciones_ReporteExcel (crudo del Excel, una fila por DNI × Periodo × Tipo)
--    Espejo fiel de las 22 columnas + metadatos de lote + EmployeeID resuelto (nullable).
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_ReporteExcel', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_ReporteExcel] (
        [ReporteID]      INT            IDENTITY(1,1) NOT NULL,
        -- Trazabilidad del lote de importación
        [LoteID]         INT            NOT NULL,
        [FechaCorte]     DATE           NOT NULL,
        [NombreArchivo]  NVARCHAR(520)  NOT NULL,
        [ImportadoEl]    DATETIME2      NOT NULL CONSTRAINT [DF_ReporteExcel_ImportadoEl] DEFAULT (SYSUTCDATETIME()),
        [FilaExcel]      INT            NOT NULL,
        -- Resolución del DNI contra Empleados (null si el documento no matchea ningún activo)
        [EmployeeID]     INT            NULL,
        [DniCanonica]    VARCHAR(40)    NOT NULL,
        -- Columnas crudas del Excel (en orden)
        [TipoDocumento]  NVARCHAR(40)   NULL,
        [Documento]      NVARCHAR(40)   NOT NULL,
        [CodigoFicha]    NVARCHAR(40)   NULL,
        [Estado]         NVARCHAR(40)   NULL,
        [Nombre]         NVARCHAR(200)  NULL,
        [Cargo]          NVARCHAR(200)  NULL,
        [Area]           NVARCHAR(300)  NULL,
        [CentroCosto]    NVARCHAR(500)  NULL,
        [FechaIngreso]   DATE           NULL,
        [FechaTermino]   DATE           NULL,
        [Periodo]        NVARCHAR(20)   NOT NULL,
        [InicioPeriodo]  DATE           NULL,
        [FinPeriodo]     DATE           NULL,
        [MaximoGoce]     DATE           NULL,
        [Tipo]           NVARCHAR(40)   NOT NULL,
        [Ganadas]        DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Ganadas]        DEFAULT (0),
        [Tomadas]        DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Tomadas]        DEFAULT (0),
        [Compensadas]    DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Compensadas]    DEFAULT (0),
        [Adelantadas]    DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Adelantadas]    DEFAULT (0),
        [Vencidas]       DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Vencidas]       DEFAULT (0),
        [Truncas]        DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_Truncas]        DEFAULT (0),
        [SaldoPendiente] DECIMAL(10,2)  NOT NULL CONSTRAINT [DF_ReporteExcel_SaldoPendiente] DEFAULT (0),
        CONSTRAINT [PK_Vacaciones_ReporteExcel] PRIMARY KEY CLUSTERED ([ReporteID]),
        CONSTRAINT [FK_ReporteExcel_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID])
    );
END
GO

-- Índice de consulta por lote + DNI + periodo + tipo. NO único: C1 es espejo crudo del Excel y
-- debe aceptar cualquier fila que el archivo traiga, incluidas repeticiones.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReporteExcel_Lote_Dni_Periodo_Tipo'
               AND object_id = OBJECT_ID(N'Vacaciones_ReporteExcel'))
    CREATE NONCLUSTERED INDEX [IX_ReporteExcel_Lote_Dni_Periodo_Tipo]
        ON [Vacaciones_ReporteExcel] ([LoteID], [DniCanonica], [Periodo], [Tipo]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReporteExcel_EmployeeID'
               AND object_id = OBJECT_ID(N'Vacaciones_ReporteExcel'))
    CREATE NONCLUSTERED INDEX [IX_ReporteExcel_EmployeeID]
        ON [Vacaciones_ReporteExcel] ([EmployeeID]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ReporteExcel_Dni'
               AND object_id = OBJECT_ID(N'Vacaciones_ReporteExcel'))
    CREATE NONCLUSTERED INDEX [IX_ReporteExcel_Dni]
        ON [Vacaciones_ReporteExcel] ([DniCanonica], [Periodo]);
GO

-- Ensanche de columnas de texto libre (CentroCosto trae listas de centros >200 chars).
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'Vacaciones_ReporteExcel')
           AND name = N'Area' AND max_length < 600)
    ALTER TABLE [Vacaciones_ReporteExcel] ALTER COLUMN [Area] NVARCHAR(300) NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'Vacaciones_ReporteExcel')
           AND name = N'CentroCosto' AND max_length < 1000)
    ALTER TABLE [Vacaciones_ReporteExcel] ALTER COLUMN [CentroCosto] NVARCHAR(500) NULL;
GO

-- ---------------------------------------------------------------------------
-- 3. CAPA 3 — Vacaciones_ApiBuk (devengos de Buk: espejo de earned_vacations)
--    Sustituye a Vacaciones_Periodos en su rol de "lo que dice la API".
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_ApiBuk', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_ApiBuk] (
        [ApiPeriodoID]        INT           IDENTITY(1,1) NOT NULL,
        [EmployeeID]          INT           NOT NULL,
        [VacationDefinitionID] INT          NULL,
        [PeriodStartDate]     DATE          NOT NULL,
        [PeriodEndDate]       DATE          NULL,
        [EarnedDays]          DECIMAL(10,2) NOT NULL,
        [IsProportional]      BIT           NOT NULL CONSTRAINT [DF_ApiBuk_IsProportional] DEFAULT (0),
        [EarnedAt]            DATE          NULL,
        [Compensated]         BIT           NOT NULL CONSTRAINT [DF_ApiBuk_Compensated] DEFAULT (0),
        [ExpirationDate]      DATE          NULL,
        [SincronizadoEl]      DATETIME2     NOT NULL CONSTRAINT [DF_ApiBuk_SincronizadoEl] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Vacaciones_ApiBuk] PRIMARY KEY CLUSTERED ([ApiPeriodoID]),
        CONSTRAINT [FK_ApiBuk_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID])
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ApiBuk_EmployeeID'
               AND object_id = OBJECT_ID(N'Vacaciones_ApiBuk'))
    CREATE NONCLUSTERED INDEX [IX_ApiBuk_EmployeeID]
        ON [Vacaciones_ApiBuk] ([EmployeeID], [PeriodStartDate]);
GO

-- ---------------------------------------------------------------------------
-- 4. CAPA 4 — Vacaciones_LedgerFinal (resultado consolidado, una fila por empleado × categoría)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_LedgerFinal', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_LedgerFinal] (
        [LedgerID]      INT           IDENTITY(1,1) NOT NULL,
        [EmployeeID]    INT           NOT NULL,
        [Categoria]     VARCHAR(30)   NOT NULL,   -- 'Legales' | 'Legales_Vencidas' | 'Legales_Acumuladas'
        [Ganadas]       DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Ganadas]     DEFAULT (0),
        [Tomadas]       DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Tomadas]     DEFAULT (0),
        [Compensadas]   DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Compensadas] DEFAULT (0),
        [Adelantadas]   DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Adelantadas] DEFAULT (0),
        [Vencidas]      DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Vencidas]    DEFAULT (0),
        [Truncas]       DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Truncas]     DEFAULT (0),
        [Acumuladas]    DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Acumuladas]  DEFAULT (0),
        [Saldo]         DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Saldo]       DEFAULT (0),
        [VersionLoteC1] INT           NULL,
        [CalculadoEl]   DATETIME2     NOT NULL CONSTRAINT [DF_Ledger_CalculadoEl] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Vacaciones_LedgerFinal] PRIMARY KEY CLUSTERED ([LedgerID]),
        CONSTRAINT [FK_Ledger_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID]),
        CONSTRAINT [CK_Ledger_Categoria] CHECK ([Categoria] IN ('Legales', 'Legales_Vencidas', 'Legales_Acumuladas')),
        CONSTRAINT [UX_Ledger_Empleado_Categoria] UNIQUE ([EmployeeID], [Categoria])
    );
END
GO

-- ---------------------------------------------------------------------------
-- 5. AUDITORÍA — Vacaciones_Conciliacion (cruce C1 vs C3 vs C2 por concepto)
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'Vacaciones_Conciliacion', N'U') IS NULL
BEGIN
    CREATE TABLE [Vacaciones_Conciliacion] (
        [ConciliacionID] INT           IDENTITY(1,1) NOT NULL,
        [EmployeeID]     INT           NOT NULL,
        [LoteID]         INT           NULL,
        [Periodo]        NVARCHAR(20)  NULL,
        [TipoBolsa]      NVARCHAR(40)  NULL,   -- 'Legales' | 'Legales vencidas'
        [Concepto]       VARCHAR(40)   NOT NULL, -- Ganadas/Tomadas/Compensadas/Adelantadas/Vencidas/Truncas/Saldo
        [DiasC1]         DECIMAL(10,2) NULL,
        [DiasC3]         DECIMAL(10,2) NULL,
        [DiasC2]         DECIMAL(10,2) NULL,
        [Delta]          DECIMAL(10,2) NULL,
        [Estado]         VARCHAR(20)   NOT NULL CONSTRAINT [DF_Conciliacion_Estado] DEFAULT ('pendiente'), -- pendiente|conciliado|manual
        [Detalle]        NVARCHAR(1000) NULL,
        [Fecha]          DATETIME2     NOT NULL CONSTRAINT [DF_Conciliacion_Fecha] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Vacaciones_Conciliacion] PRIMARY KEY CLUSTERED ([ConciliacionID]),
        CONSTRAINT [FK_Conciliacion_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID])
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Conciliacion_Empleado'
               AND object_id = OBJECT_ID(N'Vacaciones_Conciliacion'))
    CREATE NONCLUSTERED INDEX [IX_Conciliacion_Empleado]
        ON [Vacaciones_Conciliacion] ([EmployeeID], [Periodo]);
GO

PRINT 'Reset 4 capas aplicado: C1=Vacaciones_ReporteExcel, C3=Vacaciones_ApiBuk, C4=Vacaciones_LedgerFinal, Audit=Vacaciones_Conciliacion. C2 y Solicitudes intactos.';
GO
