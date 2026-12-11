-- 2026-12-11: Metadatos del proceso interno Indicadores V2.
-- Alineado al modelo de ciclo trimestral (apertura/cierre el día 5).
-- Idempotente. No modifica datos operativos ni snapshots historicos.

UPDATE dbo.IntegrationEndpoints
SET DisplayName = N'Captura de cumplimiento vacacional',
    Description = N'Cierra el ciclo anterior y abre el nuevo ciclo trimestral el día 5 de cada mes: congela la necesidad crítica y mide la cobertura de planificación y registro Buk. Actualiza el avance operativo a diario.',
    Category = 'InternalProcess',
    DisplayOrder = 70,
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = 'indicators-snapshot';

-- La programación se conserva diaria a las 05:00 America/Lima; el job detecta internamente
-- la captura oficial del día 5 y el avance operativo del ciclo abierto.
UPDATE dbo.IntegrationEndpoints
SET CronExpression = '0 5 * * *',
    TimeZoneId = 'America/Lima',
    RecoveryPolicy = 'Latest',
    UpdatedAt = SYSUTCDATETIME()
WHERE Code = 'indicators-snapshot';
