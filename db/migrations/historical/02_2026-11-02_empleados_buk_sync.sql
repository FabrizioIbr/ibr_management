-- 2026-11-02: columnas de sincronización con Buk en Empleados.
--   BukEmployeeID  ancla el empleado con su ficha de Buk (único cuando no es NULL).
--   SourceHash     SHA-256 del registro recibido: si no cambia, no hay que actualizar.
--   LastChangedAt  última vez que la sincronización detectó un cambio real.
-- Idempotente: se puede volver a ejecutar sin efecto.

IF COL_LENGTH('Empleados', 'BukEmployeeID') IS NULL
    ALTER TABLE Empleados ADD BukEmployeeID INT NULL;
GO

-- Filtrado: los empleados creados a mano (sin Id de Buk) quedan en NULL y no chocan entre sí.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_EMPLEADOS_BukEmployeeID' AND object_id = OBJECT_ID(N'Empleados'))
    CREATE UNIQUE INDEX UX_EMPLEADOS_BukEmployeeID
        ON Empleados(BukEmployeeID) WHERE BukEmployeeID IS NOT NULL;
GO

IF COL_LENGTH('Empleados', 'SourceHash') IS NULL
    ALTER TABLE Empleados ADD SourceHash CHAR(64) NULL;
GO

IF COL_LENGTH('Empleados', 'LastChangedAt') IS NULL
    ALTER TABLE Empleados ADD LastChangedAt DATETIME2 NULL;
GO
