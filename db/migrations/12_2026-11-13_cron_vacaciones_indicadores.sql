-- 2026-11-13: Horarios de los cron de vacaciones e indicadores.
--   * vacations           -> 03:00 (America/Lima): sincroniza empleados, saldos, solicitudes y planes.
--   * indicators-snapshot  -> 05:00 (America/Lima): fotografía los indicadores YA conciliados por el
--     sync de Buk, con 2 horas de holgura para absorber las corridas largas de la API de Buk.
--   El snapshot ya NO se dispara dentro del job de Buk ni reconcilia planes: corre solo aquí.
--   Idempotente: vuelve a ejecutar sin efecto si los cron ya coinciden.

SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = N'IntegrationEndpoints')
BEGIN
    PRINT 'IntegrationEndpoints no existe: nada que actualizar.';
    RETURN;
END

UPDATE dbo.IntegrationEndpoints
SET CronExpression = N'0 3 * * *',
    TimeZoneId     = N'America/Lima',
    IsEnabled      = 1,
    UpdatedAt      = SYSUTCDATETIME()
WHERE Code = N'vacations'
  AND NOT (CronExpression = N'0 3 * * *' AND TimeZoneId = N'America/Lima');

PRINT CONCAT('vacations -> 03:00 America/Lima. Filas ajustadas: ', @@ROWCOUNT);

UPDATE dbo.IntegrationEndpoints
SET CronExpression = N'0 5 * * *',
    TimeZoneId     = N'America/Lima',
    IsEnabled      = 1,
    UpdatedAt      = SYSUTCDATETIME()
WHERE Code = N'indicators-snapshot'
  AND NOT (CronExpression = N'0 5 * * *' AND TimeZoneId = N'America/Lima');

PRINT CONCAT('indicators-snapshot -> 05:00 America/Lima. Filas ajustadas: ', @@ROWCOUNT);

SELECT e.Code, e.CronExpression, e.TimeZoneId, e.IsEnabled, e.AllowManualRun
FROM dbo.IntegrationEndpoints AS e
WHERE e.Code IN (N'vacations', N'indicators-snapshot')
ORDER BY e.Code;
