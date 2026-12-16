-- 2026-11-22: 3A — código estable de portal para autorización por área.
--
-- PortalArea pasa a anclarse a Portals.Code (no a la ruta de PortalSections, que es editable en
-- Gestión Maestros). Códigos acordados: control-vacaciones, remuneraciones, gestion-maestros.
--
-- Idempotente y transaccional. Los portales sin Code no conceden ninguna área (denegar por defecto).
-- El backfill por ruta es una ayuda inicial: revisa y ajusta los códigos en Gestión Maestros.

SET NOCOUNT ON;

-- Diagnóstico previo (solo lectura): portales sin código.
SELECT COUNT(*) AS PortalesSinCodigo FROM dbo.Portals WHERE Code IS NULL;

BEGIN TRANSACTION;

BEGIN TRY
    IF COL_LENGTH('dbo.Portals', 'Code') IS NULL
        ALTER TABLE dbo.Portals ADD Code VARCHAR(50) NULL;

    -- Backfill inicial por ruta conocida (solo si el portal aún no tiene código).
    UPDATE dbo.Portals
    SET Code = 'control-vacaciones'
    WHERE Code IS NULL
      AND EXISTS (SELECT 1 FROM dbo.PortalSections s
                  WHERE s.PortalID = dbo.Portals.PortalID
                    AND s.Route LIKE '/control-vacaciones/%');

    UPDATE dbo.Portals
    SET Code = 'remuneraciones'
    WHERE Code IS NULL
      AND EXISTS (SELECT 1 FROM dbo.PortalSections s
                  WHERE s.PortalID = dbo.Portals.PortalID
                    AND s.Route LIKE '/remuneraciones/%');

    -- Gestión Maestros comparte prefijo /admin con secciones de Control de vacaciones: se marca
    -- solo por una ruta exclusiva de ese portal.
    UPDATE dbo.Portals
    SET Code = 'gestion-maestros'
    WHERE Code IS NULL
      AND EXISTS (SELECT 1 FROM dbo.PortalSections s
                  WHERE s.PortalID = dbo.Portals.PortalID
                    AND s.Route IN ('/admin/secciones', '/admin/base-maestra', '/admin/conexiones'));

    -- Ningún portal queda sin código: los no reconocidos reciben un código estable por ID.
    -- No conceden ninguna área (los códigos de área son los tres de arriba), pero la columna
    -- queda completa para la UI, el catálogo y el índice único.
    UPDATE dbo.Portals
    SET Code = 'portal-' + CAST(PortalID AS VARCHAR(20))
    WHERE Code IS NULL;

    IF EXISTS (SELECT 1 FROM dbo.Portals WHERE Code IS NULL)
    BEGIN
        ;THROW 50002, 'Quedaron portales sin Code; revisa Portals antes de continuar.', 1;
    END

    IF EXISTS (
        SELECT Code FROM dbo.Portals
        WHERE Code IS NOT NULL
        GROUP BY Code
        HAVING COUNT(*) > 1)
    BEGIN
        ;THROW 50003, 'Portals.Code tiene duplicados; unifícalos antes de continuar.', 1;
    END

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE name = 'UX_Portals_Code' AND object_id = OBJECT_ID('dbo.Portals'))
        CREATE UNIQUE INDEX UX_Portals_Code
            ON dbo.Portals (Code)
            WHERE Code IS NOT NULL;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;

---------------------------------------------------------------------------------------------------
-- Verificación posterior (solo lectura)
---------------------------------------------------------------------------------------------------
-- SELECT PortalID, Name, Code FROM dbo.Portals ORDER BY PortalID;
-- SELECT COUNT(*) AS PortalesSinCodigo FROM dbo.Portals WHERE Code IS NULL;  -- 0
-- SELECT Code, COUNT(*) FROM dbo.Portals WHERE Code IS NOT NULL GROUP BY Code HAVING COUNT(*) > 1;
