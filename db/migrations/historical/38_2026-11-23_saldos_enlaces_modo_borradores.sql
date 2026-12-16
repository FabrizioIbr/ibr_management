-- 38: enlaces con el libro de movimientos, modo de empleado y borradores de asignacion.
--
--   Convenios_Acumulacion.MovimientoID   enlace al Vencimiento marcado como acumulada
--   Acuerdos_Compra.MovimientoID         enlace a la Compensacion que paga la compra
--   Solicitud_Asignaciones.EsReconstruccion  detalle historico de reconstruccion (no afecta saldo)
--   Vacaciones_EstadoEmpleado            modo Normal/Reconstruccion por empleado
--   Vacaciones_AsignacionBorrador        borrador de asignaciones por empleado (sin efecto en saldos)
--
-- Idempotente y transaccional. EXEC para columnas recien creadas. La app NO migra sola.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
GO

IF COL_LENGTH('dbo.Convenios_Acumulacion', 'MovimientoID') IS NULL
BEGIN
    EXEC(N'ALTER TABLE dbo.Convenios_Acumulacion ADD MovimientoID INT NULL;');
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Convenios_Movimiento'
                 AND parent_object_id = OBJECT_ID(N'dbo.Convenios_Acumulacion'))
    EXEC(N'ALTER TABLE dbo.Convenios_Acumulacion WITH CHECK
        ADD CONSTRAINT FK_Convenios_Movimiento FOREIGN KEY (MovimientoID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');
GO

IF COL_LENGTH('dbo.Acuerdos_Compra', 'MovimientoID') IS NULL
BEGIN
    EXEC(N'ALTER TABLE dbo.Acuerdos_Compra ADD MovimientoID INT NULL;');
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Compras_Movimiento'
                 AND parent_object_id = OBJECT_ID(N'dbo.Acuerdos_Compra'))
    EXEC(N'ALTER TABLE dbo.Acuerdos_Compra WITH CHECK
        ADD CONSTRAINT FK_Compras_Movimiento FOREIGN KEY (MovimientoID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');
GO

IF COL_LENGTH('dbo.Solicitud_Asignaciones', 'EsReconstruccion') IS NULL
BEGIN
    EXEC(N'ALTER TABLE dbo.Solicitud_Asignaciones
        ADD EsReconstruccion BIT NOT NULL
            CONSTRAINT DF_Asig_EsReconstruccion DEFAULT (0);');
END;
GO

IF OBJECT_ID(N'dbo.Vacaciones_EstadoEmpleado', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_EstadoEmpleado
    (
        EmployeeID     INT           NOT NULL,
        Modo           VARCHAR(20)   NOT NULL
            CONSTRAINT DF_EstadoEmpleado_Modo DEFAULT ('Normal'),
        ActivadoEl     DATETIME2     NULL,
        CerradoEl      DATETIME2     NULL,
        ActualizadoPor NVARCHAR(150) NULL,
        ActualizadoEl  DATETIME2     NOT NULL
            CONSTRAINT DF_EstadoEmpleado_ActualizadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Vacaciones_EstadoEmpleado PRIMARY KEY CLUSTERED (EmployeeID)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_EstadoEmpleado_Modo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_EstadoEmpleado'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_EstadoEmpleado WITH CHECK
        ADD CONSTRAINT CK_EstadoEmpleado_Modo CHECK (Modo IN (''Normal'', ''Reconstruccion''));');
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_EstadoEmpleado_Empleados'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_EstadoEmpleado'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_EstadoEmpleado WITH CHECK
        ADD CONSTRAINT FK_EstadoEmpleado_Empleados FOREIGN KEY (EmployeeID)
        REFERENCES dbo.Empleados (EmployeeID);');
GO

IF OBJECT_ID(N'dbo.Vacaciones_AsignacionBorrador', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_AsignacionBorrador
    (
        BorradorID    INT            IDENTITY(1, 1) NOT NULL,
        EmployeeID    INT            NOT NULL,
        VacationID    INT            NOT NULL,
        Periodo       NVARCHAR(20)   NULL,
        Bolsa         VARCHAR(20)    NOT NULL,
        EsAcumulada   BIT            NOT NULL
            CONSTRAINT DF_AsigBorrador_EsAcumulada DEFAULT (0),
        Dias          DECIMAL(10, 2) NOT NULL,
        Autor         NVARCHAR(150)  NOT NULL,
        CreadoEl      DATETIME2      NOT NULL
            CONSTRAINT DF_AsigBorrador_CreadoEl DEFAULT (SYSUTCDATETIME()),
        ActualizadoEl DATETIME2      NOT NULL
            CONSTRAINT DF_AsigBorrador_ActualizadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Vacaciones_AsignacionBorrador PRIMARY KEY CLUSTERED (BorradorID)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_AsigBorrador_Empleados'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_AsignacionBorrador'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_AsignacionBorrador WITH CHECK
        ADD CONSTRAINT FK_AsigBorrador_Empleados FOREIGN KEY (EmployeeID)
        REFERENCES dbo.Empleados (EmployeeID);');
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_AsigBorrador_Solicitud'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_AsignacionBorrador'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_AsignacionBorrador WITH CHECK
        ADD CONSTRAINT FK_AsigBorrador_Solicitud FOREIGN KEY (VacationID)
        REFERENCES dbo.Solicitudes_Vacaciones (VacationID);');
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'UX_AsigBorrador_Detalle'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_AsignacionBorrador'))
    EXEC(N'CREATE UNIQUE NONCLUSTERED INDEX UX_AsigBorrador_Detalle
        ON dbo.Vacaciones_AsignacionBorrador (EmployeeID, VacationID, Periodo, Bolsa, EsAcumulada);');
GO

COMMIT TRANSACTION;
GO

PRINT '38 aplicado: enlaces de movimientos, modo por empleado y borradores de asignacion.';
GO
