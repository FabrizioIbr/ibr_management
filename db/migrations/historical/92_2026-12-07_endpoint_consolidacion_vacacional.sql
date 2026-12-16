-- Fase 6.S.3.D: registra el job de consolidación vacacional en la conexión Buk.
-- Idempotente: actualiza por (ConnectionID, Code) o inserta sin asignar EndpointID.
-- El horario queda preparado, pero AutoRunEnabled permanece apagado hasta autorización.
-- Si no hay una conexión Buk disponible, no modifica datos; se puede volver a ejecutar.

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.IntegrationConnections', N'U') IS NULL
   OR OBJECT_ID(N'dbo.IntegrationEndpoints', N'U') IS NULL
BEGIN
    PRINT N'Integraciones no está instalada; no se registró vacation-consolidation.';
    RETURN;
END;

DECLARE @ConnectionId INT;
SELECT @ConnectionId = ConnectionID
FROM dbo.IntegrationConnections
WHERE Provider = N'Buk'
  AND ConnectionName = N'Buk Principal';

IF @ConnectionId IS NULL
BEGIN
    DECLARE @BukConnectionCount INT;
    SELECT @BukConnectionCount = COUNT(*)
    FROM dbo.IntegrationConnections
    WHERE Provider = N'Buk';

    IF @BukConnectionCount = 1
        SELECT @ConnectionId = MIN(ConnectionID)
        FROM dbo.IntegrationConnections
        WHERE Provider = N'Buk';
    ELSE IF @BukConnectionCount = 0
    BEGIN
        PRINT N'No hay conexión Buk; no se registró vacation-consolidation.';
        RETURN;
    END
    ELSE
        THROW 51092, N'Hay varias conexiones Buk y no existe una Buk Principal inequívoca; no se registró el endpoint.', 1;
END;

BEGIN TRANSACTION;

IF EXISTS
(
    SELECT 1
    FROM dbo.IntegrationEndpoints
    WHERE ConnectionID = @ConnectionId
      AND Code = N'vacation-consolidation'
)
BEGIN
    UPDATE dbo.IntegrationEndpoints
    SET Path = N'earned_vacations',
        CronExpression = N'0 7 * * *',
        TimeZoneId = N'America/Lima',
        IsEnabled = 1,
        AutoRunEnabled = 0,
        AllowManualRun = 1,
        Category = N'ExternalIntegration',
        DisplayName = N'Consolidación y convalidación vacacional',
        Description = N'Consulta evidencia earned_vacations únicamente para aniversarios y convalidaciones pendientes.',
        UpdatedAt = SYSUTCDATETIME()
    WHERE ConnectionID = @ConnectionId
      AND Code = N'vacation-consolidation';
END
ELSE
BEGIN
    INSERT dbo.IntegrationEndpoints
    (
        ConnectionID, Code, Path, CronExpression, TimeZoneId,
        IsEnabled, AutoRunEnabled, AllowManualRun, PageSize, RecoveryPolicy,
        Category, DisplayOrder, DisplayName, Description, CreatedAt
    )
    VALUES
    (
        @ConnectionId, N'vacation-consolidation', N'earned_vacations', N'0 7 * * *', N'America/Lima',
        1, 0, 1, 100, N'Latest',
        N'ExternalIntegration', 45, N'Consolidación y convalidación vacacional',
        N'Consulta evidencia earned_vacations únicamente para aniversarios y convalidaciones pendientes.',
        SYSUTCDATETIME()
    );
END;

COMMIT TRANSACTION;

SELECT EndpointID, ConnectionID, Code, DisplayName, CronExpression, TimeZoneId,
       IsEnabled, AutoRunEnabled, AllowManualRun, Category
FROM dbo.IntegrationEndpoints
WHERE ConnectionID = @ConnectionId
  AND Code = N'vacation-consolidation';
