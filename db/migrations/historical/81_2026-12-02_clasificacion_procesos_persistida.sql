-- =============================================================================
-- Script:     81_2026-12-02_clasificacion_procesos_persistida.sql
-- Objetivo:   persistir la clasificación administrativa de los procesos
--             (categoría, orden, nombre visible y descripción).
-- Idempotente: sí. No pisa nombres/descripciones ya editados por un administrador.
-- Transaccional: sí.
-- -----------------------------------------------------------------------------
-- NO ejecutar en Azure SQL sin autorización. La migración 80 ya fue aplicada.
-- =============================================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRANSACTION;

-- ---------------------------------------------------------------------------
-- 1. Columnas administrativas en IntegrationEndpoints
-- ---------------------------------------------------------------------------
IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'Category') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints
        ADD Category NVARCHAR(40) NOT NULL
            CONSTRAINT DF_IntegrationEndpoints_Category DEFAULT (N'ExternalIntegration');
END;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'DisplayOrder') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints
        ADD DisplayOrder INT NOT NULL
            CONSTRAINT DF_IntegrationEndpoints_DisplayOrder DEFAULT (100);
END;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'DisplayName') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints ADD DisplayName NVARCHAR(150) NULL;
END;

IF COL_LENGTH(N'dbo.IntegrationEndpoints', N'Description') IS NULL
BEGIN
    ALTER TABLE dbo.IntegrationEndpoints ADD Description NVARCHAR(500) NULL;
END;

-- ---------------------------------------------------------------------------
-- 2. Clasificación inicial de los diez procesos existentes
--    Solo completa filas nuevas (DisplayName vacío) para no pisar ediciones.
-- ---------------------------------------------------------------------------
UPDATE endpoint
SET Category = seed.Category,
    DisplayOrder = seed.DisplayOrder,
    DisplayName = seed.DisplayName,
    Description = seed.Description,
    UpdatedAt = SYSUTCDATETIME()
FROM dbo.IntegrationEndpoints AS endpoint
JOIN (VALUES
    (N'companies',                N'ExternalIntegration',    10, N'Empresas de Buk',                       N'Mantiene el catálogo de empresas vigentes que se usan en todo el portal.'),
    (N'employees',                N'ExternalIntegration',    20, N'Colaboradores y organización',           N'Sincroniza áreas, cargos, empleados y usuarios nuevos desde Buk, y aplica los ceses confirmados.'),
    (N'employees-history',        N'ExternalIntegration',    30, N'Historial de un colaborador',            N'Importa los vínculos históricos de los documentos indicados.'),
    (N'vacations',                N'ExternalIntegration',    40, N'Vacaciones y solicitudes Buk',           N'Refresca truncas, saldos, periodos y solicitudes de vacaciones desde Buk.'),
    (N'vacation-definitions',     N'ExternalIntegration',    50, N'Definiciones de vacaciones',             N'Sincroniza el catálogo de tipos y reglas de vacaciones de Buk.'),
    (N'vacation-employee',        N'ExternalIntegration',    60, N'Vacaciones de un colaborador',           N'Revisa el historial completo de vacaciones de un colaborador indicado.'),
    (N'indicators-snapshot',      N'InternalProcess',        70, N'Captura de indicadores',                 N'Toma la fotografía mensual de indicadores de vacaciones para el tablero y las alertas.'),
    (N'ceses-autosync',           N'InternalProcess',        80, N'Sincronización de expedientes de cese',  N'Revisa los expedientes de cese activos y actualiza el estado de sus activos y solicitudes.'),
    (N'vacation-alerts-generate', N'AutomaticCommunication', 90, N'Generación de alertas de vacaciones',    N'Genera las alertas de riesgo y devengo del período y prepara las notificaciones en cola, sin enviar correos.'),
    (N'vacation-alerts-send',     N'AutomaticCommunication', 100, N'Envío de advertencias de vacaciones',   N'Despacha los correos de las alertas pendientes que siguen vigentes.')
) AS seed(Code, Category, DisplayOrder, DisplayName, Description)
    ON seed.Code = endpoint.Code
WHERE endpoint.DisplayName IS NULL OR LTRIM(RTRIM(endpoint.DisplayName)) = N'';

-- Filas no contempladas (integración futura): nombre visible de respaldo y
-- categoría coherente con el proveedor.
UPDATE dbo.IntegrationEndpoints
SET DisplayName = Code,
    Category = CASE WHEN Provider = N'Internal' THEN N'InternalProcess' ELSE N'ExternalIntegration' END,
    UpdatedAt = SYSUTCDATETIME()
FROM dbo.IntegrationEndpoints AS endpoint
JOIN dbo.IntegrationConnections AS connection ON connection.ConnectionID = endpoint.ConnectionID
WHERE endpoint.DisplayName IS NULL OR LTRIM(RTRIM(endpoint.DisplayName)) = N'';

COMMIT TRANSACTION;

SELECT Code, Category, DisplayOrder, DisplayName, Description
FROM dbo.IntegrationEndpoints
ORDER BY DisplayOrder, Code;
