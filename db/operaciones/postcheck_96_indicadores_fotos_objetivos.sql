SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
/* ============================================================================
   POSTCHECK 96 - Indicadores: fotografías y objetivos (SOLO LECTURA)
   Ejecutar manualmente DESPUÉS de db/migrations/historical/96_2026-12-12_indicadores_fotos_objetivos.sql.
   Comparar la sección 6 con la huella guardada del preflight_96.
   ============================================================================ */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

PRINT '=== 0. CONTEXTO ===';
SELECT DB_NAME() AS BaseDatos, SUSER_SNAME() AS Usuario, SYSDATETIME() AS FechaServidor;

PRINT '=== 1. COLUMNAS NUEVAS: deben existir con el tipo esperado ===';
SELECT r.Tabla, r.Columna, r.TipoEsperado,
       Existe = CASE WHEN c.name IS NULL THEN 'FALTA' ELSE 'SI' END,
       t.name AS TipoActual, c.precision, c.scale, c.is_nullable,
       Estado = CASE
                    WHEN c.name IS NULL THEN 'FALTA'
                    WHEN r.Columna LIKE 'Objetivo%' AND NOT (t.name = 'decimal' AND c.precision = 5 AND c.scale = 2) THEN 'TIPO INCORRECTO'
                    WHEN r.Columna = 'FechaFotografia' AND t.name <> 'date' THEN 'TIPO INCORRECTO'
                    ELSE 'OK'
                END
FROM (VALUES
    ('dbo.Indicadores_Snapshot_Mensual', 'FechaFotografia', 'date NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'FechaFotografia', 'date NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoPlanificacion', 'decimal(5,2) NOT NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoRegistroBuk', 'decimal(5,2) NOT NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoGoce', 'decimal(5,2) NOT NULL')
) r(Tabla, Columna, TipoEsperado)
OUTER APPLY (SELECT name, user_type_id, is_nullable, precision, scale
             FROM sys.columns
             WHERE object_id = OBJECT_ID(r.Tabla) AND name = r.Columna) c
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id;

PRINT '=== 2. DEFAULTS DE LOS OBJETIVOS (planificación 100, registro 95, goce 50) ===';
SELECT c.name AS Columna, dc.name AS DefaultConstraint, dc.definition
FROM sys.columns c
LEFT JOIN sys.default_constraints dc
       ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura')
  AND c.name IN ('ObjetivoPlanificacion', 'ObjetivoRegistroBuk', 'ObjetivoGoce')
ORDER BY c.name;

PRINT '=== 3. TABLA INDICADORES_OBJETIVOS Y VIGENCIA INICIAL ===';
SELECT Existe = CASE WHEN OBJECT_ID('dbo.Indicadores_Objetivos', 'U') IS NULL THEN 'NO' ELSE 'SI' END AS Tabla;
IF OBJECT_ID('dbo.Indicadores_Objetivos', 'U') IS NOT NULL
    EXEC(N'SELECT VigenteDesde, ObjetivoPlanificacion, ObjetivoRegistroBuk, ObjetivoGoce, CreadoPor, Nota
           FROM dbo.Indicadores_Objetivos ORDER BY VigenteDesde;');

PRINT '=== 4. INDICES RECREADOS CON FechaFotografia ===';
SELECT i.name AS Indice, i.is_unique,
       ColumnasClave = STUFF((SELECT ', ' + c2.name
              FROM sys.index_columns ic2
              JOIN sys.columns c2 ON c2.object_id = ic2.object_id AND c2.column_id = ic2.column_id
              WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND ic2.is_included_column = 0
              ORDER BY ic2.key_ordinal
              FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, ''),
       TieneFechaFotografia = CASE WHEN EXISTS (
              SELECT 1 FROM sys.index_columns ic3
              JOIN sys.columns c3 ON c3.object_id = ic3.object_id AND c3.column_id = ic3.column_id
              WHERE ic3.object_id = i.object_id AND ic3.index_id = i.index_id
                AND c3.name = 'FechaFotografia' AND ic3.is_included_column = 0)
            THEN 'SI' ELSE 'NO' END
FROM sys.indexes i
WHERE i.object_id IN (OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'),
                      OBJECT_ID('dbo.Indicadores_Ciclo_Captura'))
  AND i.name IN ('UX_Indicadores_Ciclo_Empleado', 'UX_Indicadores_Captura_Ciclo_Hito_Version')
ORDER BY i.name;

PRINT '=== 5. METADATOS DE ENDPOINTS (96) ===';
SELECT Code, DisplayName, Description, CronExpression, TimeZoneId, Category, DisplayOrder,
       IsEnabled, AutoRunEnabled, AllowManualRun, RecoveryPolicy,
       Estado = CASE
                    WHEN Code = 'indicators-snapshot'
                         AND DisplayName = N'Seguimiento de cumplimiento vacacional'
                         AND CronExpression = '0 5 * * *'
                         AND TimeZoneId = 'America/Lima'
                         AND Category = 'InternalProcess'
                         AND DisplayOrder = 70
                         AND RecoveryPolicy = 'Latest' THEN 'OK'
                    WHEN Code = 'indicators-opening'
                         AND DisplayName = N'Apertura de ciclo de cumplimiento'
                         AND CronExpression = '0 5 * * *'
                         AND TimeZoneId = 'America/Lima'
                         AND Category = 'InternalProcess'
                         AND DisplayOrder = 71
                         AND RecoveryPolicy = 'Latest'
                         AND AutoRunEnabled = 0
                         AND AllowManualRun = 1 THEN 'OK'
                    ELSE 'REVISAR'
                END
FROM dbo.IntegrationEndpoints
WHERE Code IN ('indicators-snapshot', 'indicators-opening')
ORDER BY DisplayOrder;

PRINT '=== 5b. CRON Y RECUPERACIÓN DE APERTURAS (verificación operativa) ===';
SELECT Code, CronExpression, TimeZoneId, RecoveryPolicy,
       ReglaEsperada = CASE
                            WHEN Code = 'indicators-opening'
                                 AND CronExpression = '0 5 * * *'
                                 AND RecoveryPolicy = 'Latest'
                                THEN 'Diario 05:00 America/Lima; apertura efectiva el día 5 y recuperación controlada desde el día 6 si no existe manifiesto finalizado.'
                            ELSE 'Seguimiento diario 05:00 America/Lima.'
                        END
FROM dbo.IntegrationEndpoints
WHERE Code IN ('indicators-snapshot', 'indicators-opening')
ORDER BY DisplayOrder;

PRINT '=== 6. HUELLA HISTORICA POST-MIGRACION (comparar con preflight_96 sección 7) ===';
SELECT Filas = COUNT_BIG(*),
       SumSnapshotID = SUM(CONVERT(bigint, SnapshotID)),
       MesMin = MIN(CONVERT(int, Anio) * 100 + Mes),
       MesMax = MAX(CONVERT(int, Anio) * 100 + Mes),
       Huella = CHECKSUM_AGG(BINARY_CHECKSUM(SnapshotID, Anio, Mes, EmployeeID,
            DiasNecesarios, DiasPlanificados, DiasRegistrados, DiasEjecutados,
            DiasPlanificadosTotal, DiasRegistradosTotal, DiasEjecutadosTotal,
            DiasCortadosPorVencimiento, DiasRegistradosSinPlan, DiasSinVencimiento,
            SaldoDisponible, PlanesTotal, PlanesExactos, PlanesParciales, PlanesPendientes,
            SolicitudesRegistradas, EsGoceNormal, Cerrado, OrigenCalculo)),
       SumDiasNecesarios = SUM(DiasNecesarios),
       SumDiasPlanificados = SUM(DiasPlanificados),
       SumDiasRegistrados = SUM(DiasRegistrados),
       SumDiasEjecutados = SUM(DiasEjecutados)
FROM dbo.Indicadores_Snapshot_Mensual;

PRINT '=== 7. DUPLICADOS DE LAS CLAVES NUEVAS (debe ser 0) ===';
SELECT DuplicadosSnapshot = COUNT(*)
FROM (
    SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
    FROM dbo.Indicadores_Snapshot_Mensual
    GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
    HAVING COUNT(*) > 1
) d;

SELECT DuplicadosCaptura = COUNT(*)
FROM (
    SELECT Anio, Mes, CicloHito, VersionCalculo, FechaFotografia
    FROM dbo.Indicadores_Ciclo_Captura
    GROUP BY Anio, Mes, CicloHito, VersionCalculo, FechaFotografia
    HAVING COUNT(*) > 1
) d;

PRINT '=== 8. INTEGRIDAD REFERENCIAL DEL DETALLE ===';
SELECT HuerfanosSnapshot = COUNT(*)
FROM dbo.Indicadores_Ciclo_Necesidad_Detalle d
LEFT JOIN dbo.Indicadores_Snapshot_Mensual s ON s.SnapshotID = d.SnapshotID
WHERE s.SnapshotID IS NULL;

SELECT HuerfanosEmpleado = COUNT(*)
FROM dbo.Indicadores_Ciclo_Necesidad_Detalle d
LEFT JOIN dbo.Empleados e ON e.EmployeeID = d.EmployeeID
WHERE e.EmployeeID IS NULL;

SELECT HuerfanosLedger = COUNT(*)
FROM dbo.Indicadores_Ciclo_Necesidad_Detalle d
LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.LedgerID = d.LedgerID
WHERE l.LedgerID IS NULL;

PRINT '=== 9. INTEGRIDAD DE OBJETIVOS VIGENTES (rango 0-100) ===';
SELECT FueraDeRango = COUNT(*)
FROM dbo.Indicadores_Objetivos
WHERE ObjetivoPlanificacion NOT BETWEEN 0 AND 100
   OR ObjetivoRegistroBuk NOT BETWEEN 0 AND 100
   OR ObjetivoGoce NOT BETWEEN 0 AND 100;

PRINT '=== 10. ENVÍOS AUTOMÁTICOS DE ALERTAS: DEBEN SEGUIR DESHABILITADOS ===';
SELECT Code, IsEnabled, AutoRunEnabled, AllowManualRun, CronExpression,
       Estado = CASE
                    WHEN Code = 'vacation-alerts-generate' AND AutoRunEnabled = 0 THEN 'OK (deshabilitado)'
                    WHEN Code = 'vacation-alerts-send' AND AutoRunEnabled = 0 THEN 'OK (deshabilitado)'
                    ELSE 'REVISAR: ejecución automática activa'
                END
FROM dbo.IntegrationEndpoints
WHERE Code IN ('vacation-alerts-generate', 'vacation-alerts-send')
ORDER BY Code;

PRINT '=== 11. FILAS LEGADAS SIN FOTOGRAFÍA (esperado: filas previas a 96) ===';
SELECT SinFechaFotografia = SUM(CASE WHEN FechaFotografia IS NULL THEN 1 ELSE 0 END),
       ConFechaFotografia = SUM(CASE WHEN FechaFotografia IS NOT NULL THEN 1 ELSE 0 END)
FROM dbo.Indicadores_Snapshot_Mensual;
