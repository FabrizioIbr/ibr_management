-- 2026-11-11: autenticación exclusiva con Microsoft Entra ID + modo Camaleón (suplantación).
-- Idempotente: se puede volver a ejecutar sin efecto.
--
--   1. Usuarios.CanImpersonate  permiso para ver el sistema como otro empleado. Solo super admins.
--   2. Log_Impersonation        auditoría de cada suplantación (quién, a quién y desde cuándo).
--
-- Nota: la columna PasswordHash de Usuarios se conserva (no se elimina información) pero la
-- aplicación ya no la lee ni la escribe: el único camino de acceso es Entra ID.

IF COL_LENGTH('Usuarios', 'CanImpersonate') IS NULL
    ALTER TABLE Usuarios
        ADD CanImpersonate BIT NOT NULL
            CONSTRAINT DF_Usuarios_CanImpersonate DEFAULT (0);
GO

IF OBJECT_ID('Log_Impersonation', 'U') IS NULL
BEGIN
    CREATE TABLE Log_Impersonation
    (
        ImpersonationID       INT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Log_Impersonation PRIMARY KEY,
        AdminUserID           INT NOT NULL,
        ImpersonatedEmployeeID INT NOT NULL,
        StartedAt             DATETIME2(0) NOT NULL
            CONSTRAINT DF_Log_Impersonation_StartedAt DEFAULT (SYSUTCDATETIME()),
        EndedAt               DATETIME2(0) NULL
    );

    -- Sin claves foráneas a propósito: el registro de auditoría debe sobrevivir aunque la cuenta
    -- o el empleado se eliminen después.
    CREATE INDEX IX_Log_Impersonation_Admin
        ON Log_Impersonation (AdminUserID, StartedAt);
END
GO

-- Otorga el modo Camaleón a una cuenta concreta (ajusta el correo antes de ejecutar):
-- UPDATE Usuarios SET CanImpersonate = 1 WHERE EmailCorporativo = 'fabrizio.diaz@ibr.com.pe';
-- GO

-- Para revisar quién suplantó a quién:
-- SELECT TOP (100) l.ImpersonationID, l.AdminUserID, l.ImpersonatedEmployeeID,
--        l.StartedAt, l.EndedAt
-- FROM Log_Impersonation AS l
-- ORDER BY l.StartedAt DESC;
