-- Registra «Actualizar caché general» dentro del motor existente de Automatizaciones.
-- Proceso interno, solo manual: no consulta servicios externos ni conserva credenciales.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @InternalConnectionID INT =
    (SELECT TOP (1) ConnectionID
     FROM dbo.IntegrationConnections
     WHERE Provider = N'Internal'
     ORDER BY ConnectionID);

IF @InternalConnectionID IS NULL
BEGIN
    INSERT INTO dbo.IntegrationConnections (ConnectionName, Provider, BaseUrl, AuthType, SecretKey, IsEnabled)
    VALUES (N'Sistema (interno)', N'Internal', N'internal://procesos', N'None', N'', 1);
    SET @InternalConnectionID = SCOPE_IDENTITY();
END;

IF NOT EXISTS (
    SELECT 1 FROM dbo.IntegrationEndpoints
    WHERE ConnectionID = @InternalConnectionID AND Code = N'cache-refresh')
BEGIN
    INSERT INTO dbo.IntegrationEndpoints
        (ConnectionID, Code, Path, CronExpression, TimeZoneId, IsEnabled, AutoRunEnabled,
         AllowManualRun, RecoveryPolicy, PageSize, CreatedAt, Category, DisplayOrder,
         DisplayName, Description)
    VALUES
        (@InternalConnectionID, N'cache-refresh', N'/cache/refresh', NULL, N'America/Lima',
         1, 0, 1, N'None', 1, SYSUTCDATETIME(), N'InternalProcess', 90,
         N'Actualizar caché general',
         N'Invalida cachés funcionales locales; los datos se recargan bajo demanda.');
END;
ELSE
BEGIN
    UPDATE dbo.IntegrationEndpoints
    SET Path = N'/cache/refresh', CronExpression = NULL, AutoRunEnabled = 0,
        AllowManualRun = 1, IsEnabled = 1, RecoveryPolicy = N'None', PageSize = 1,
        Category = N'InternalProcess', DisplayOrder = 90,
        DisplayName = N'Actualizar caché general',
        Description = N'Invalida cachés funcionales locales; los datos se recargan bajo demanda.'
    WHERE ConnectionID = @InternalConnectionID AND Code = N'cache-refresh';
END;

COMMIT TRANSACTION;
