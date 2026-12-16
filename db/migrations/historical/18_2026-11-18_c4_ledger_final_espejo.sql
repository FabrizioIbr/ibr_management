-- 2026-11-18: C4 (Vacaciones_LedgerFinal) pasa a ESPEJO COMPLETO del Excel.
--   Antes: una fila por (Empleado, Categoria) con Categoria/Saldo y UNIQUE(Empleado,Categoria).
--   Ahora: una fila por (Empleado, Periodo, Tipo) con TODAS las columnas del reporte, para que
--          el frontend lea aquí directamente. UNIQUE(Empleado, Periodo, Tipo).
--   Se elimina la tabla solo si está vacía (guarda datos en desarrollo); si tiene filas NO se toca
--   y el script termina (hace falta una migración de datos explícita, no aplica en reset).
-- Idempotente. La app NO aplica este script: se corre a mano.

SET NOCOUNT ON;
GO

-- 1. Solo se puede reconstruir en limpio si no hay filas (espejo nuevo, sin datos heredados).
IF OBJECT_ID(N'Vacaciones_LedgerFinal', N'U') IS NOT NULL
   AND EXISTS (SELECT TOP 1 1 FROM [Vacaciones_LedgerFinal])
BEGIN
    THROW 50002, 'Vacaciones_LedgerFinal tiene filas: respaldar/limpiar antes de reconvertirla a espejo.', 1;
END
GO

IF OBJECT_ID(N'Vacaciones_LedgerFinal', N'U') IS NOT NULL
    DROP TABLE [Vacaciones_LedgerFinal];
GO

CREATE TABLE [Vacaciones_LedgerFinal] (
    [LedgerID]        INT           IDENTITY(1,1) NOT NULL,
    [EmployeeID]      INT           NOT NULL,
    -- Espejo de la fila del Excel
    [Periodo]         NVARCHAR(20)  NOT NULL,
    [InicioPeriodo]   DATE          NULL,
    [FinPeriodo]      DATE          NULL,
    [MaximoGoce]      DATE          NULL,
    [Tipo]            VARCHAR(30)   NOT NULL,   -- 'Legales' | 'Legales_Vencidas' | 'Legales_Acumuladas'
    [Ganadas]         DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Ganadas]        DEFAULT (0),
    [Tomadas]         DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Tomadas]        DEFAULT (0),
    [Compensadas]     DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Compensadas]    DEFAULT (0),
    [Adelantadas]     DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Adelantadas]    DEFAULT (0),
    [Vencidas]        DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Vencidas]       DEFAULT (0),
    [Truncas]         DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Truncas]        DEFAULT (0),
    [Acumuladas]      DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_Acumuladas]     DEFAULT (0),
    [SaldoPendiente]  DECIMAL(10,2) NOT NULL CONSTRAINT [DF_Ledger_SaldoPendiente] DEFAULT (0),
    -- Trazabilidad
    [LoteOrigen]      INT           NULL,
    [CalculadoEl]     DATETIME2     NOT NULL CONSTRAINT [DF_Ledger_CalculadoEl] DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT [PK_Vacaciones_LedgerFinal] PRIMARY KEY CLUSTERED ([LedgerID]),
    CONSTRAINT [FK_Ledger_Empleados] FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados] ([EmployeeID]),
    CONSTRAINT [CK_Ledger_Tipo] CHECK ([Tipo] IN ('Legales', 'Legales_Vencidas', 'Legales_Acumuladas')),
    CONSTRAINT [UX_Ledger_Empleado_Periodo_Tipo] UNIQUE ([EmployeeID], [Periodo], [Tipo])
);
GO

CREATE NONCLUSTERED INDEX [IX_Ledger_EmployeeID]
    ON [Vacaciones_LedgerFinal] ([EmployeeID], [Periodo]);
GO

PRINT 'C4 reconstruida como espejo del Excel (Empleado x Periodo x Tipo).';
GO
