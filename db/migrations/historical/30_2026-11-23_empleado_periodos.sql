-- 30: historial de periodos laborales (reingresos).
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.EmpleadoPeriodos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EmpleadoPeriodos
    (
        PeriodoID int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_EmpleadoPeriodos PRIMARY KEY,
        EmployeeID int NOT NULL,
        HireDateAnterior date NULL,
        FechaCese date NULL,
        CONSTRAINT FK_EmpleadoPeriodos_Empleado
            FOREIGN KEY (EmployeeID) REFERENCES dbo.Empleados (EmployeeID)
    );
END;

COMMIT TRANSACTION;
