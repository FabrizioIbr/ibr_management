-- 37: soporte de acumulacion (atributo del vencimiento), cadena de reasignacion y auditoria.
--
--   Vacaciones_Movimientos
--     + EsAcumulada          BIT NOT NULL DEFAULT 0   (etiqueta de una Legales_Vencida no indemnizada;
--                                                       NO altera el saldo ni crea bolsa/traspaso)
--     + MovimientoAnteriorID INT NULL                  (cadena de reasignacion: el Goce nuevo apunta al anulado;
--                                                       una solicitud con Goce reasignado no se reprocesa)
--
--   Vacaciones_Movimientos_Auditoria  accion auditada sobre un asiento (marcar/desmarcar acumulada)
--     con quién, cuándo y motivo. Nunca se modifica el asiento original sin dejar este rastro.
--
-- Idempotente y transaccional. La app NO migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
GO

IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'EsAcumulada') IS NULL
BEGIN
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos
        ADD EsAcumulada BIT NOT NULL
            CONSTRAINT DF_Mov_EsAcumulada DEFAULT (0);');
END;
GO

IF COL_LENGTH('dbo.Vacaciones_Movimientos', 'MovimientoAnteriorID') IS NULL
BEGIN
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos ADD MovimientoAnteriorID INT NULL;');
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Mov_MovimientoAnterior'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT FK_Mov_MovimientoAnterior FOREIGN KEY (MovimientoAnteriorID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Mov_MovimientoAnterior'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Mov_MovimientoAnterior
        ON dbo.Vacaciones_Movimientos (MovimientoAnteriorID);');
GO

IF OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Movimientos_Auditoria
    (
        AuditoriaID    INT            IDENTITY(1, 1) NOT NULL,
        MovimientoID   INT            NOT NULL,
        Accion         VARCHAR(30)    NOT NULL,
        ValorAnterior  BIT            NOT NULL,
        ValorNuevo     BIT            NOT NULL,
        Motivo         NVARCHAR(500)  NOT NULL,
        Actor          NVARCHAR(150)  NOT NULL,
        Fecha          DATETIME2      NOT NULL
            CONSTRAINT DF_MovAudit_Fecha DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Vacaciones_Movimientos_Auditoria PRIMARY KEY CLUSTERED (AuditoriaID)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_MovAudit_Accion'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos_Auditoria WITH CHECK
        ADD CONSTRAINT CK_MovAudit_Accion CHECK (Accion IN (''MarcarAcumulada'', ''DesmarcarAcumulada''));');
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_MovAudit_Movimiento'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos_Auditoria WITH CHECK
        ADD CONSTRAINT FK_MovAudit_Movimiento FOREIGN KEY (MovimientoID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_MovAudit_Movimiento'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_MovAudit_Movimiento
        ON dbo.Vacaciones_Movimientos_Auditoria (MovimientoID, Fecha);');
GO

COMMIT TRANSACTION;
GO

PRINT '37 aplicado: EsAcumulada, MovimientoAnteriorID y auditoria de acumulacion.';
GO
