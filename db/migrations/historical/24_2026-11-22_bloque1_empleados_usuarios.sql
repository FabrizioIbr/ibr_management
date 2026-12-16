-- 2026-11-22: BLOQUE 1 — esquema limpio de Empleados/Usuarios.
--
-- Columnas que este script RETIRA:
--   Empleados.BukEmployeeID   (índice UX_EMPLEADOS_BukEmployeeID incluido) — nunca se escribió.
--   Empleados.SourceHash      — nunca se escribió; la detección de cambios irá a SyncBukLog.
--   Usuarios.Email            (y sus índices/constraints) — el login usa solo EmailCorporativo.
--   Usuarios.AppRole          — nunca autorizó nada: la autorización es Usuarios_Roles.
--   Usuarios.PasswordHash     — no existe login con contraseña.
-- Columnas que agrega:
--   Usuarios UX_Usuarios_EmailCorporativo (único filtrado, EmailCorporativo IS NOT NULL).
--
-- ORDEN DE DESPLIEGUE: ejecutar este script ANTES de arrancar el build nuevo. El modelo ya no
-- envía Email/AppRole/PasswordHash; Usuarios.Email era NOT NULL y el alta de usuarios fallaría.
--
-- Todo el cambio corre en UNA transacción: si el THROW de duplicados o cualquier DDL falla, se
-- revierte también el backfill EmailCorporativo <- Email. Idempotente.

SET NOCOUNT ON;

-- Dominio corporativo para el diagnóstico. Ajustar si cambia.
DECLARE @CorporateDomain NVARCHAR(150) = N'ibr.com.pe';

---------------------------------------------------------------------------------------------------
-- 0. Diagnóstico (solo lectura, no modifica nada)
---------------------------------------------------------------------------------------------------
-- Cuenta de correos corporativos que NO pertenecen al dominio configurado.
SELECT COUNT(*) AS CorreosFueraDeDominio
FROM dbo.Usuarios
WHERE EmailCorporativo IS NOT NULL
  AND EmailCorporativo NOT LIKE N'%@' + @CorporateDomain;

-- Cuenta de cuentas que quedarían sin correo corporativo tras retirar Email (no podrán entrar).
SELECT COUNT(*) AS CuentasSinCorreoCorporativo
FROM dbo.Usuarios
WHERE EmailCorporativo IS NULL;

---------------------------------------------------------------------------------------------------
-- 1. Cambio (transaccional)
---------------------------------------------------------------------------------------------------
BEGIN TRANSACTION;

BEGIN TRY
    -- 1.1 Antes de borrar Email, conservarlo en EmailCorporativo donde falte.
    IF COL_LENGTH('dbo.Usuarios', 'Email') IS NOT NULL
        UPDATE dbo.Usuarios
        SET EmailCorporativo = Email
        WHERE EmailCorporativo IS NULL AND Email IS NOT NULL;

    -- 1.2 Abortar si quedaron correos corporativos duplicados: el índice único no podría crearse y
    --     el login sería ambiguo. El CATCH revierte el backfill del paso 1.1.
    IF EXISTS (
        SELECT 1 FROM dbo.Usuarios
        WHERE EmailCorporativo IS NOT NULL
        GROUP BY EmailCorporativo
        HAVING COUNT(*) > 1)
    BEGIN
        ;THROW 50001, 'Usuarios.EmailCorporativo tiene duplicados; resuélvelos antes de aplicar el bloque 1.', 1;
    END

    -- 1.3 Empleados: fuera el "ancla" BukEmployeeID y el hash SourceHash.
    IF EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = 'UX_EMPLEADOS_BukEmployeeID' AND object_id = OBJECT_ID('dbo.Empleados'))
        DROP INDEX UX_EMPLEADOS_BukEmployeeID ON dbo.Empleados;

    IF COL_LENGTH('dbo.Empleados', 'BukEmployeeID') IS NOT NULL
        ALTER TABLE dbo.Empleados DROP COLUMN BukEmployeeID;

    IF COL_LENGTH('dbo.Empleados', 'SourceHash') IS NOT NULL
        ALTER TABLE dbo.Empleados DROP COLUMN SourceHash;

    -- 1.4 Quitar índices/constraints que cubran la columna Email (nombre generado por EF o por la BD).
    DECLARE @dropIndexes NVARCHAR(MAX) = N'';

    SELECT @dropIndexes = @dropIndexes +
        CASE WHEN i.is_unique_constraint = 1
             THEN N'ALTER TABLE dbo.Usuarios DROP CONSTRAINT ' + QUOTENAME(i.name) + N';'
             ELSE N'DROP INDEX ' + QUOTENAME(i.name) + N' ON dbo.Usuarios;'
        END
    FROM sys.indexes i
    WHERE i.object_id = OBJECT_ID('dbo.Usuarios')
      AND i.is_primary_key = 0
      AND EXISTS (
          SELECT 1 FROM sys.index_columns ic
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.name = 'Email')
      AND NOT EXISTS (
          SELECT 1 FROM sys.index_columns ic2
          JOIN sys.columns c2 ON c2.object_id = ic2.object_id AND c2.column_id = ic2.column_id
          WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND c2.name <> 'Email');

    IF @dropIndexes <> N'' EXEC sp_executesql @dropIndexes;

    -- 1.5 Quitar el DEFAULT de Email (si existe) antes de borrar la columna.
    DECLARE @dropDefault NVARCHAR(MAX) = N'';

    SELECT @dropDefault = @dropDefault +
        N'ALTER TABLE dbo.Usuarios DROP CONSTRAINT ' + QUOTENAME(dc.name) + N';'
    FROM sys.default_constraints dc
    JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
    WHERE dc.parent_object_id = OBJECT_ID('dbo.Usuarios') AND c.name = 'Email';

    IF @dropDefault <> N'' EXEC sp_executesql @dropDefault;

    IF COL_LENGTH('dbo.Usuarios', 'Email') IS NOT NULL
        ALTER TABLE dbo.Usuarios DROP COLUMN Email;

    IF COL_LENGTH('dbo.Usuarios', 'AppRole') IS NOT NULL
        ALTER TABLE dbo.Usuarios DROP COLUMN AppRole;

    IF COL_LENGTH('dbo.Usuarios', 'PasswordHash') IS NOT NULL
        ALTER TABLE dbo.Usuarios DROP COLUMN PasswordHash;

    -- 1.6 Único filtrado: dos cuentas no pueden compartir correo corporativo; las cuentas sin
    --     vínculo (NULL) no chocan. Nombre y definición coinciden con AppUserConfiguration.
    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = 'UX_Usuarios_EmailCorporativo' AND object_id = OBJECT_ID('dbo.Usuarios'))
        CREATE UNIQUE INDEX UX_Usuarios_EmailCorporativo
            ON dbo.Usuarios (EmailCorporativo)
            WHERE EmailCorporativo IS NOT NULL;

    -- 1.7 La identidad externa ya debía ser única; se refuerza por si el script de 2026-11-05 no corrió.
    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = 'UX_Usuarios_IdentidadExterna' AND object_id = OBJECT_ID('dbo.Usuarios'))
        CREATE UNIQUE INDEX UX_Usuarios_IdentidadExterna
            ON dbo.Usuarios (ExternalProvider, ExternalSubject)
            WHERE ExternalProvider IS NOT NULL AND ExternalSubject IS NOT NULL;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;

---------------------------------------------------------------------------------------------------
-- 2. Verificación posterior (solo lectura)
---------------------------------------------------------------------------------------------------
-- Columnas que deben haber desaparecido (0 filas):
--   SELECT name FROM sys.columns
--   WHERE object_id IN (OBJECT_ID('dbo.Empleados'), OBJECT_ID('dbo.Usuarios'))
--     AND name IN ('BukEmployeeID','SourceHash','Email','AppRole','PasswordHash');
--
-- Índices que deben quedar (2 filas):
--   SELECT name, is_unique, filter_definition FROM sys.indexes
--   WHERE object_id = OBJECT_ID('dbo.Usuarios')
--     AND name IN ('UX_Usuarios_EmailCorporativo','UX_Usuarios_IdentidadExterna');
