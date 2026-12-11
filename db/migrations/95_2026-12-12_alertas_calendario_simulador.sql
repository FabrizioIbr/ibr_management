-- =============================================================================
-- Script:     95_2026-12-12_alertas_calendario_simulador.sql
-- Objetivo:   Alinear el cron de generación de alertas al informe del día 15 y
--             publicar la sección centralizada de alertas en Remuneraciones.
--
-- Justificación de la migración incremental:
--   1) El calendario funcional cambió de "día 1" a "día 15". El proceso sigue con
--      AutoRunEnabled = 0: esta migración NO activa envíos ni ejecución automática.
--   2) La sección de menú «Gestión de alertas vacacionales» agrupa seguimiento,
--      notificaciones, simulador y configuración. PortalSections es la fuente
--      vigente del sidebar y no se debe editar a mano en producción.
--
-- No modifica tablas de alertas, snapshots de Indicadores V2 ni migraciones
-- históricas. Idempotente y transaccional.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- 1. Generación de alertas: día 15 a las 06:00 America/Lima. Se conserva apagada.
UPDATE dbo.IntegrationEndpoints
SET CronExpression = N'0 6 15 * *',
    TimeZoneId = N'America/Lima',
    DisplayName = N'Generación de alertas de vacaciones',
    Description = N'Genera el informe inicial del día 15 (riesgo crítico, alto y regularización) desde el Ledger V2 y prepara las notificaciones en cola, sin enviar correos.',
    Category = N'AutomaticCommunication',
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = N'vacation-alerts-generate'
  AND (CronExpression <> N'0 6 15 * *'
       OR TimeZoneId <> N'America/Lima'
       OR CronExpression IS NULL
       OR TimeZoneId IS NULL
       OR DisplayName <> N'Generación de alertas de vacaciones'
       OR Description NOT LIKE N'%informe inicial del día 15%'
       OR Category <> N'AutomaticCommunication');

PRINT CONCAT('Endpoints vacation-alerts-generate ajustados: ', @@ROWCOUNT);

-- 2. Sección centralizada "Gestión de alertas vacacionales" en el portal de Remuneraciones.
--    Si la versión anterior de esta migración ya creó la sección del simulador, se reubica
--    hacia la sección centralizada para no duplicar el menú.
IF OBJECT_ID(N'dbo.PortalSections', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = N'/remuneraciones/alertas-simulador')
   AND NOT EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = N'/remuneraciones/gestion-alertas')
BEGIN
    UPDATE dbo.PortalSections
    SET Title = N'Gestión de alertas vacacionales',
        Description = N'Seguimiento, notificaciones, simulación y configuración del informe del día 15.',
        Icon = 'campaign',
        Route = N'/remuneraciones/gestion-alertas',
        SectionGroup = N'Vacaciones',
        DisplayOrder = 50,
        IsActive = 1
    WHERE Route = N'/remuneraciones/alertas-simulador';

    PRINT CONCAT('Sección del simulador reubicada a gestión de alertas: ', @@ROWCOUNT);
END

IF OBJECT_ID(N'dbo.PortalSections', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = N'/remuneraciones/gestion-alertas')
BEGIN
    INSERT INTO dbo.PortalSections
        (PortalID, Title, Description, Icon, Route, Status, SectionGroup, DisplayOrder, IsActive)
    SELECT p.PortalID,
           N'Gestión de alertas vacacionales',
           N'Seguimiento, notificaciones, simulación y configuración del informe del día 15.',
           'campaign',
           N'/remuneraciones/gestion-alertas',
           N'Activo',
           N'Vacaciones',
           50,
           1
    FROM dbo.Portals p
    WHERE p.Code = N'remuneraciones'
      AND NOT EXISTS (SELECT 1 FROM dbo.PortalSections s WHERE s.Route = N'/remuneraciones/gestion-alertas');

    PRINT CONCAT('Sección de gestión de alertas creada: ', @@ROWCOUNT);
END
ELSE
BEGIN
    PRINT 'La sección de gestión de alertas ya existe o PortalSections no está disponible.';
END

-- Si por una ejecución previa coexistieran ambas rutas, se retira la antigua del menú.
IF OBJECT_ID(N'dbo.PortalSections', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = N'/remuneraciones/gestion-alertas')
   AND EXISTS (SELECT 1 FROM dbo.PortalSections WHERE Route = N'/remuneraciones/alertas-simulador')
BEGIN
    UPDATE dbo.PortalSections
    SET IsActive = 0
    WHERE Route = N'/remuneraciones/alertas-simulador';

    PRINT CONCAT('Sección antigua del simulador desactivada: ', @@ROWCOUNT);
END

COMMIT TRANSACTION;
