-- 2026-11-13: Campos de documento en Empleados + tablas de convenios/acuerdos (idempotente).

-- 1. AGREGAR CAMPOS DE DOCUMENTO A EMPLEADOS (Si no existen)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Empleados]') AND name = 'TipoDocumento')
BEGIN
    ALTER TABLE [Empleados] ADD [TipoDocumento] VARCHAR(10) NULL;
END
GO

IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Empleados]') AND name = 'NumeroDocumento')
BEGIN
    ALTER TABLE [Empleados] ADD [NumeroDocumento] VARCHAR(20) NULL;
    -- Creamos un índice para que las búsquedas por DNI sean rápidas (vital para el Excel)
    CREATE NONCLUSTERED INDEX IX_Empleados_NumeroDocumento ON [Empleados] ([NumeroDocumento]);
END
GO

-- 2. TABLA DE CONVENIOS DE ACUMULACIÓN
IF OBJECT_ID(N'Convenios_Acumulacion', N'U') IS NULL
BEGIN
    CREATE TABLE [Convenios_Acumulacion] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [EmployeeID] INT NOT NULL,
        [PeriodoAcumulado] VARCHAR(20) NOT NULL, -- Ej: '2024-2025'
        [DiasAcumulados] DECIMAL(5,2) NOT NULL,
        [FechaDocumento] DATE NOT NULL,
        [NumeroDocumentoLegal] VARCHAR(50) NULL, -- Nro de carta o acta
        [Estado] VARCHAR(20) NOT NULL DEFAULT ('Activo'), -- Activo, Usado, Anulado
        [CreatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Convenios_Empleado FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados]([EmployeeID])
    );
    CREATE NONCLUSTERED INDEX IX_Convenios_EmployeeID ON [Convenios_Acumulacion] ([EmployeeID]);
END
GO

-- 3. TABLA DE ACUERDOS DE COMPRA (Auditoría)
IF OBJECT_ID(N'Acuerdos_Compra', N'U') IS NULL
BEGIN
    CREATE TABLE [Acuerdos_Compra] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [EmployeeID] INT NOT NULL,
        [PeriodoComprado] VARCHAR(20) NOT NULL, -- Ej: '2025-2026'
        [DiasComprados] DECIMAL(5,2) NOT NULL,
        [MontoPagado] DECIMAL(10,2) NULL, -- Opcional para finanzas
        [FechaDocumento] DATE NOT NULL,
        [NumeroDocumentoLegal] VARCHAR(50) NULL,
        [Estado] VARCHAR(20) NOT NULL DEFAULT ('Aprobado'), -- Aprobado, Pagado, Anulado
        [CreatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Compras_Empleado FOREIGN KEY ([EmployeeID]) REFERENCES [Empleados]([EmployeeID])
    );
    CREATE NONCLUSTERED INDEX IX_Compras_EmployeeID ON [Acuerdos_Compra] ([EmployeeID]);
END
GO
