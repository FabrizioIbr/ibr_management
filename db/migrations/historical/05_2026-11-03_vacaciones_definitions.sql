-- 2026-11-03: catálogo de definiciones de vacaciones de Buk y su ancla en los periodos.
--   Vacaciones_Definitions  catálogo sincronizado desde Buk (GET vacation_definitions):
--                           id, code, name y el vacation_type (code/name) de cada definición.
--                           Permite distinguir en la UI por qué un periodo no tiene vencimiento
--                           (ej. "Días Administrativos" no vence; "Legales vencidas" ya caducó).
--   Vacaciones_Periodos.VacationDefinitionID  ancla el periodo con su definición de Buk.
--                           Sin FK: el catálogo puede aún no estar sincronizado y el sync
--                           de periodos no debe fallar por eso.
-- Idempotente: se puede volver a ejecutar sin efecto.

IF OBJECT_ID('Vacaciones_Definitions', 'U') IS NULL
    CREATE TABLE Vacaciones_Definitions (
        DefinitionID INT          NOT NULL PRIMARY KEY,
        Code         VARCHAR(100) NOT NULL,
        Name         NVARCHAR(200) NOT NULL,
        VacationTypeCode  VARCHAR(100) NULL,
        VacationTypeName  NVARCHAR(200) NULL,
        LastSyncAt   DATETIME2     NULL
    );
GO

IF COL_LENGTH('Vacaciones_Periodos', 'VacationDefinitionID') IS NULL
    ALTER TABLE Vacaciones_Periodos ADD VacationDefinitionID INT NULL;
GO

-- Datos: endpoint de sincronización del catálogo (solo manual; sin cron).
IF NOT EXISTS (SELECT 1 FROM IntegrationEndpoints WHERE Code = 'vacation-definitions')
    INSERT INTO IntegrationEndpoints (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AllowManualRun, PageSize, CreatedAt)
    SELECT c.ConnectionID, 'vacation-definitions', 'vacation_definitions', NULL, 'America/Lima', 1, 1, 25, SYSUTCDATETIME()
    FROM IntegrationConnections c
    WHERE c.Provider = 'Buk' AND c.IsEnabled = 1;
GO

-- Datos: sección del catálogo en Gestión Maestros (page /admin/definiciones-vacaciones).
IF NOT EXISTS (SELECT 1 FROM PortalSections WHERE Route = '/admin/definiciones-vacaciones')
    INSERT INTO PortalSections (PortalID, Title, Description, Icon, Route, Status, SectionGroup, DisplayOrder, IsActive)
    SELECT p.PortalID,
           N'Definiciones de vacaciones',
           N'Catálogo sincronizado de Buk: explica qué tipo de días es cada periodo y por qué algunos no tienen vencimiento.',
           'event_repeat',
           '/admin/definiciones-vacaciones',
           N'Activo',
           N'Control de vacaciones',
           3,
           1
    FROM Portals p
    WHERE p.Name = N'Gestión Maestros';
GO
