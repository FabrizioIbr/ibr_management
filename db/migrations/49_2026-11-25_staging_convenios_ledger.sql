SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('Convenios_Acumulacion_Temp', 'U') IS NULL
BEGIN
    CREATE TABLE Convenios_Acumulacion_Temp
    (
        TempConvenioID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Convenios_Acumulacion_Temp PRIMARY KEY,
        LoteID INT NOT NULL,
        EmployeeID INT NOT NULL,
        PeriodoAcumulado NVARCHAR(20) NOT NULL,
        DiasAcumulados DECIMAL(10,2) NOT NULL,
        FechaDocumento DATE NOT NULL,
        NumeroDocumentoLegal NVARCHAR(50) NULL,
        Estado VARCHAR(20) NOT NULL CONSTRAINT DF_Conv_Temp_Estado DEFAULT ('Activo'),
        DocumentoSubidoBuk BIT NOT NULL CONSTRAINT DF_Conv_Temp_DocBuk DEFAULT (0),
        DocumentoFirmado BIT NOT NULL CONSTRAINT DF_Conv_Temp_DocFirmado DEFAULT (0),
        TempMovimientoID INT NULL,
        MovimientoOficialID INT NULL,
        EstadoTemp VARCHAR(20) NOT NULL CONSTRAINT DF_Conv_Temp_EstadoTemp DEFAULT ('Borrador'),
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Conv_Temp_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Conv_Temp_Lote FOREIGN KEY (LoteID) REFERENCES Remapeo_Lotes(LoteID),
        CONSTRAINT FK_Conv_Temp_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT FK_Conv_Temp_Movimiento FOREIGN KEY (TempMovimientoID) REFERENCES Vacaciones_Movimientos_Temp(TempMovimientoID),
        CONSTRAINT CK_Conv_Temp_Dias CHECK (DiasAcumulados > 0),
        CONSTRAINT CK_Conv_Temp_EstadoTemp CHECK (EstadoTemp IN ('Borrador','Revisado','Aprobado'))
    );

    CREATE UNIQUE INDEX UX_Conv_Temp_Lote_Empleado_Periodo
        ON Convenios_Acumulacion_Temp(LoteID, EmployeeID, PeriodoAcumulado);
END;

IF OBJECT_ID('Acuerdos_Compra_Temp', 'U') IS NULL
BEGIN
    CREATE TABLE Acuerdos_Compra_Temp
    (
        TempAcuerdoID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Acuerdos_Compra_Temp PRIMARY KEY,
        LoteID INT NOT NULL,
        EmployeeID INT NOT NULL,
        PeriodoComprado NVARCHAR(20) NOT NULL,
        DiasComprados DECIMAL(10,2) NOT NULL,
        MontoPagado DECIMAL(18,2) NULL,
        FechaDocumento DATE NOT NULL,
        NumeroDocumentoLegal NVARCHAR(50) NULL,
        Estado VARCHAR(20) NOT NULL CONSTRAINT DF_Acu_Temp_Estado DEFAULT ('Aprobado'),
        DocumentoSubidoBuk BIT NOT NULL CONSTRAINT DF_Acu_Temp_DocBuk DEFAULT (0),
        DocumentoFirmado BIT NOT NULL CONSTRAINT DF_Acu_Temp_DocFirmado DEFAULT (0),
        TempMovimientoID INT NULL,
        MovimientoOficialID INT NULL,
        EstadoTemp VARCHAR(20) NOT NULL CONSTRAINT DF_Acu_Temp_EstadoTemp DEFAULT ('Borrador'),
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Acu_Temp_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Acu_Temp_Lote FOREIGN KEY (LoteID) REFERENCES Remapeo_Lotes(LoteID),
        CONSTRAINT FK_Acu_Temp_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT FK_Acu_Temp_Movimiento FOREIGN KEY (TempMovimientoID) REFERENCES Vacaciones_Movimientos_Temp(TempMovimientoID),
        CONSTRAINT CK_Acu_Temp_Dias CHECK (DiasComprados > 0),
        CONSTRAINT CK_Acu_Temp_EstadoTemp CHECK (EstadoTemp IN ('Borrador','Revisado','Aprobado'))
    );

    CREATE INDEX IX_Acu_Temp_Lote_Empleado
        ON Acuerdos_Compra_Temp(LoteID, EmployeeID, PeriodoComprado);
END;

IF OBJECT_ID('Vacaciones_LedgerFinal_Temp', 'U') IS NULL
BEGIN
    CREATE TABLE Vacaciones_LedgerFinal_Temp
    (
        TempLedgerID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Vacaciones_LedgerFinal_Temp PRIMARY KEY,
        LoteID INT NOT NULL,
        EmployeeID INT NOT NULL,
        Periodo NVARCHAR(20) NOT NULL,
        InicioPeriodo DATE NULL,
        FinPeriodo DATE NULL,
        MaximoGoce DATE NULL,
        Tipo VARCHAR(30) NOT NULL,
        Ganadas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Ganadas DEFAULT (0),
        Tomadas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Tomadas DEFAULT (0),
        Compensadas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Compensadas DEFAULT (0),
        Adelantadas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Adelantadas DEFAULT (0),
        Vencidas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Vencidas DEFAULT (0),
        Truncas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Truncas DEFAULT (0),
        Acumuladas DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Acumuladas DEFAULT (0),
        SaldoPendiente DECIMAL(10,2) NOT NULL CONSTRAINT DF_Ledger_Temp_Saldo DEFAULT (0),
        EstadoTemp VARCHAR(20) NOT NULL CONSTRAINT DF_Ledger_Temp_EstadoTemp DEFAULT ('Borrador'),
        CalculadoEl DATETIME2 NOT NULL CONSTRAINT DF_Ledger_Temp_CalculadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Ledger_Temp_Lote FOREIGN KEY (LoteID) REFERENCES Remapeo_Lotes(LoteID),
        CONSTRAINT FK_Ledger_Temp_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Ledger_Temp_EstadoTemp CHECK (EstadoTemp IN ('Borrador','Revisado','Aprobado'))
    );

    CREATE UNIQUE INDEX UX_Ledger_Temp_Lote_Empleado_Periodo_Tipo
        ON Vacaciones_LedgerFinal_Temp(LoteID, EmployeeID, Periodo, Tipo);
END;
