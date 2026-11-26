SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('Remapeo_Lotes', 'U') IS NULL
BEGIN
    CREATE TABLE Remapeo_Lotes
    (
        LoteID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Remapeo_Lotes PRIMARY KEY,
        EmployeeID INT NOT NULL,
        Estado VARCHAR(20) NOT NULL CONSTRAINT DF_Remapeo_Lotes_Estado DEFAULT ('Abierto'),
        Politica VARCHAR(10) NOT NULL CONSTRAINT DF_Remapeo_Lotes_Politica DEFAULT ('False'),
        Alcance NVARCHAR(100) NULL,
        Huella VARCHAR(64) NULL,
        IniciadoPor NVARCHAR(150) NULL,
        IniciadoEl DATETIME2 NOT NULL CONSTRAINT DF_Remapeo_Lotes_IniciadoEl DEFAULT (SYSUTCDATETIME()),
        CerradoEl DATETIME2 NULL,
        RowVersion ROWVERSION NOT NULL,
        CONSTRAINT FK_Remapeo_Lotes_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Remapeo_Lotes_Estado CHECK (Estado IN ('Abierto','Validado','Promovido','Descartado')),
        CONSTRAINT CK_Remapeo_Lotes_Politica CHECK (Politica IN ('True','False'))
    );

    CREATE UNIQUE INDEX UX_Remapeo_Lotes_Empleado_Abierto
        ON Remapeo_Lotes(EmployeeID)
        WHERE Estado = 'Abierto';
END;

IF OBJECT_ID('Vacaciones_Movimientos_Temp', 'U') IS NULL
BEGIN
    CREATE TABLE Vacaciones_Movimientos_Temp
    (
        TempMovimientoID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Vacaciones_Movimientos_Temp PRIMARY KEY,
        LoteID INT NOT NULL,
        EmployeeID INT NOT NULL,
        TipoMovimiento VARCHAR(20) NOT NULL,
        Bolsa VARCHAR(30) NULL,
        Periodo NVARCHAR(20) NULL,
        Fecha DATE NOT NULL,
        Dias DECIMAL(10,2) NOT NULL,
        ReferenciaTipo VARCHAR(20) NULL,
        ReferenciaID INT NULL,
        EstadoTemp VARCHAR(20) NOT NULL CONSTRAINT DF_Mov_Temp_Estado DEFAULT ('Borrador'),
        MovimientoOficialID INT NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Mov_Temp_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Mov_Temp_Lote FOREIGN KEY (LoteID) REFERENCES Remapeo_Lotes(LoteID),
        CONSTRAINT FK_Mov_Temp_Empleado FOREIGN KEY (EmployeeID) REFERENCES Empleados(EmployeeID),
        CONSTRAINT CK_Mov_Temp_Estado CHECK (EstadoTemp IN ('Borrador','Revisado','Aprobado')),
        CONSTRAINT CK_Mov_Temp_Dias CHECK (Dias <> 0)
    );

    CREATE INDEX IX_Mov_Temp_Lote_Empleado
        ON Vacaciones_Movimientos_Temp(LoteID, EmployeeID);

    CREATE INDEX IX_Mov_Temp_Empleado_Periodo
        ON Vacaciones_Movimientos_Temp(EmployeeID, Periodo, Bolsa);
END;

IF OBJECT_ID('Solicitud_Asignaciones_Temp', 'U') IS NULL
BEGIN
    CREATE TABLE Solicitud_Asignaciones_Temp
    (
        TempAsignacionID INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Solicitud_Asignaciones_Temp PRIMARY KEY,
        LoteID INT NOT NULL,
        VacationID INT NOT NULL,
        TempMovimientoID INT NOT NULL,
        Bolsa VARCHAR(30) NOT NULL,
        Periodo NVARCHAR(20) NULL,
        Dias DECIMAL(10,2) NOT NULL,
        Politica VARCHAR(10) NULL,
        EstadoTemp VARCHAR(20) NOT NULL CONSTRAINT DF_Asig_Temp_Estado DEFAULT ('Borrador'),
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Asig_Temp_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Asig_Temp_Lote FOREIGN KEY (LoteID) REFERENCES Remapeo_Lotes(LoteID),
        CONSTRAINT FK_Asig_Temp_Solicitud FOREIGN KEY (VacationID) REFERENCES Solicitudes_Vacaciones(VacationID),
        CONSTRAINT FK_Asig_Temp_Movimiento FOREIGN KEY (TempMovimientoID) REFERENCES Vacaciones_Movimientos_Temp(TempMovimientoID),
        CONSTRAINT CK_Asig_Temp_Dias CHECK (Dias > 0),
        CONSTRAINT CK_Asig_Temp_Estado CHECK (EstadoTemp IN ('Borrador','Revisado','Aprobado'))
    );

    CREATE UNIQUE INDEX UX_Asig_Temp_Detalle
        ON Solicitud_Asignaciones_Temp(LoteID, VacationID, TempMovimientoID, Bolsa, Periodo);
END;
