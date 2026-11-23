-- 2026-11-18: Base Maestra — bolsas del periodo y auditoría de discrepancias.
--   Vacaciones_Periodos.TipoBolsa  clasifica los días inyectados desde el Excel:
--                                  'prioritaria' (vencidas o acumuladas), 'normal', 'compra' o 'trunca'.
--                                  Las filas existentes quedan como 'normal'.
--   Auditoria_Discrepancias        registra las incongruencias detectadas al cruzar el Excel con
--                                  Convenios_Acumulacion y Acuerdos_Compra (Buk reporta una cosa,
--                                  la data maestra calcula otra). Fecha en UTC.
-- Idempotente: se puede volver a ejecutar sin efecto. La app NO aplica este script.

-- 1. Tipo de bolsa en los periodos
IF COL_LENGTH('Vacaciones_Periodos', 'TipoBolsa') IS NULL
BEGIN
    -- Al ser NOT NULL con DEFAULT, SQL Server rellena las filas existentes con 'normal'.
    ALTER TABLE [Vacaciones_Periodos]
        ADD [TipoBolsa] VARCHAR(20) NOT NULL
            CONSTRAINT [DF_Vacaciones_Periodos_TipoBolsa] DEFAULT ('normal');
END
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.check_constraints
    WHERE name = N'CK_Vacaciones_Periodos_TipoBolsa'
      AND parent_object_id = OBJECT_ID(N'Vacaciones_Periodos')
)
BEGIN
    ALTER TABLE [Vacaciones_Periodos] WITH CHECK
        ADD CONSTRAINT [CK_Vacaciones_Periodos_TipoBolsa]
        CHECK ([TipoBolsa] IN ('prioritaria', 'normal', 'compra', 'trunca'));
END
GO

-- 2. Auditoría de discrepancias
IF OBJECT_ID(N'Auditoria_Discrepancias', N'U') IS NULL
BEGIN
    CREATE TABLE [Auditoria_Discrepancias] (
        [Id]         INT            IDENTITY(1,1) NOT NULL,
        [EmployeeID] INT            NOT NULL,
        [TipoError]  VARCHAR(50)    NOT NULL,
        [Detalle]    NVARCHAR(1000) NOT NULL,
        [Fecha]      DATETIME2      NOT NULL CONSTRAINT [DF_Auditoria_Discrepancias_Fecha] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Auditoria_Discrepancias] PRIMARY KEY CLUSTERED ([Id]),
        CONSTRAINT [FK_Auditoria_Discrepancias_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID])
    );
END
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'Auditoria_Discrepancias') AND name = N'IX_Auditoria_Discrepancias_EmployeeID'
)
    CREATE NONCLUSTERED INDEX [IX_Auditoria_Discrepancias_EmployeeID]
        ON [Auditoria_Discrepancias] ([EmployeeID]);
GO
