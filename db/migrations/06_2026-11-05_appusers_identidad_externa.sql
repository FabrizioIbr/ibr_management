-- 2026-11-05: identidad externa (Microsoft Entra ID) en Usuarios.
-- Permite que una cuenta local se vincule a una identidad de Entra sin romper el login con
-- contraseña:
--   ExternalProvider    proveedor de identidad; hoy solo 'EntraId'. NULL = cuenta solo local.
--   ExternalSubject     "{tid}:{oid}" del token. El oid solo es único dentro de un tenant, así que
--                       se guarda compuesto. NULL = sin vínculo.
--   AuthenticationSource  cómo entra el usuario:
--                       'Local'   solo usuario y contraseña (break-glass, cuentas de servicio).
--                       'EntraId' solo Microsoft; el login con contraseña se rechaza.
--                       'Both'    cualquiera de los dos.
-- Idempotente: se puede volver a ejecutar sin efecto.

IF COL_LENGTH('Usuarios', 'ExternalProvider') IS NULL
    ALTER TABLE Usuarios ADD ExternalProvider VARCHAR(50) NULL;
GO

IF COL_LENGTH('Usuarios', 'ExternalSubject') IS NULL
    ALTER TABLE Usuarios ADD ExternalSubject VARCHAR(200) NULL;
GO

IF COL_LENGTH('Usuarios', 'AuthenticationSource') IS NULL
    ALTER TABLE Usuarios
        ADD AuthenticationSource VARCHAR(20) NOT NULL
            CONSTRAINT DF_Usuarios_AuthenticationSource DEFAULT 'Local';
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Usuarios_AuthenticationSource')
    ALTER TABLE Usuarios
        ADD CONSTRAINT CK_Usuarios_AuthenticationSource
            CHECK (AuthenticationSource IN ('Local','EntraId','Both'));
GO

-- Índice único filtrado: dos cuentas no pueden apuntar a la misma identidad externa, pero sí
-- puede haber muchas cuentas locales sin vínculo (NULL).
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UX_Usuarios_IdentidadExterna' AND object_id = OBJECT_ID('Usuarios'))
    CREATE UNIQUE INDEX UX_Usuarios_IdentidadExterna
        ON Usuarios (ExternalProvider, ExternalSubject)
        WHERE ExternalProvider IS NOT NULL AND ExternalSubject IS NOT NULL;
GO
