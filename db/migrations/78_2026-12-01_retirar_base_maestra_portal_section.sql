-- =============================================================================
-- Script:     78_2026-12-01_retirar_base_maestra_portal_section.sql
-- Objetivo:   Retirar del menú de navegación la sección "Base Maestra"
--             (/admin/base-maestra) usando el mecanismo vigente de PortalSections.
--
-- Notas:
--   - NO elimina tablas, columnas ni registros históricos.
--   - NO toca otras secciones del portal.
--   - Solo desactiva la sección; la ruta directa ya redirige desde la aplicación.
--   - Idempotente: puede ejecutarse más de una vez sin efecto adicional.
--   - No se ejecuta automáticamente: aplicar a mano en Azure SQL.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

BEGIN TRY
    IF OBJECT_ID(N'dbo.PortalSections', N'U') IS NOT NULL
    BEGIN
        UPDATE dbo.PortalSections
        SET IsActive = 0,
            Status = N'Inactivo'
        WHERE Route = N'/admin/base-maestra'
          AND (IsActive = 1 OR Status IS NULL OR Status <> N'Inactivo');

        PRINT CONCAT('PortalSections actualizadas: ', @@ROWCOUNT, ' sección(es) Base Maestra desactivada(s).');
    END
    ELSE
    BEGIN
        PRINT 'dbo.PortalSections no existe; no hay nada que desactivar.';
    END

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;

-- -----------------------------------------------------------------------------
-- Verificación posterior (solo lectura)
-- -----------------------------------------------------------------------------
-- SELECT SectionID, PortalID, Title, Route, Status, IsActive
-- FROM dbo.PortalSections
-- WHERE Route = N'/admin/base-maestra';
