SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
/* ============================================================================
   POSTCHECK 93+94 - Indicadores ciclo trimestral y job V2 (SOLO LECTURA)
   Ejecutar manualmente DESPUES de db/migrations/historical/93_2026-12-10_indicadores_ciclo_trimestral.sql y db/migrations/historical/94_2026-12-11_indicadores_job_ciclo.sql
   y DESPUES de desplegar el build que consume el esquema nuevo.
   Comparar la seccion 5 con la huella guardada del preflight.
   ============================================================================ */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

PRINT '=== 0. CONTEXTO ===';
SELECT DB_NAME() AS BaseDatos, SUSER_SNAME() AS Usuario, SYSDATETIME() AS FechaServidor;

PRINT '=== 1. COLUMNAS NUEVAS/AMPLIADAS: deben existir y ser decimal(12,4) ===';
SELECT r.Columna, Existe = CASE WHEN c.name IS NULL THEN 'FALTA' ELSE 'SI' END,
       t.name AS Tipo, c.precision, c.scale, c.is_nullable,
       Estado = CASE WHEN c.name IS NULL THEN 'FALTA'
                     WHEN t.name = 'decimal' AND (c.precision < 12 OR c.scale < 4) THEN 'PRECISION INSUFICIENTE'
                     ELSE 'OK' END
FROM (VALUES
    ('DiasNecesarios'),('DiasNecesariosVencidos'),('DiasNecesariosPorVencer'),
    ('DiasNecesariosOperativoCarry'),('DiasCubiertosVencidos'),('DiasCubiertosPorVencer'),
    ('DiasNecesariosDevengo'),('DiasSaldoRiesgo'),('DiasSaldoDevengo'),('DiasPlanificados'),
    ('DiasRegistrados'),('DiasEjecutados'),('DiasPlanificadosTotal'),('DiasRegistradosTotal'),
    ('DiasEjecutadosTotal'),('DiasCortadosPorVencimiento'),('DiasRegistradosSinPlan'),
    ('DiasSinVencimiento'),('SaldoDisponible'),('DiasExcluidosPolitica'),('DiasTruncosExcluidos')
) r(Columna)
LEFT JOIN sys.columns c
       ON c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND c.name = r.Columna
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
ORDER BY r.Columna;

PRINT '=== 1b. COLUMNAS NUEVAS OBLIGATORIAS ===';
SELECT c.name AS Columna, t.name AS Tipo, c.is_nullable
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
  AND c.name IN ('CicloHito','VersionCalculo','FechaReferencia','DiasNecesariosVencidos',
        'DiasNecesariosPorVencer','DiasCubiertosVencidos','DiasNecesariosTransicion',
        'DiasNecesariosOperativoCarry','DiasCubiertosPorVencer')
ORDER BY c.name;

PRINT '=== 2. INDICES: UX_Indicadores_Ciclo_Empleado SI, UX_Indicadores_Periodo_Empleado NO, IX_Indicadores_Empleado SI ===';
SELECT i.name AS Indice, i.is_unique,
       ColumnasClave = STUFF((SELECT ', ' + c2.name
              FROM sys.index_columns ic2
              JOIN sys.columns c2 ON c2.object_id = ic2.object_id AND c2.column_id = ic2.column_id
              WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND ic2.is_included_column = 0
              ORDER BY ic2.key_ordinal
              FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '')
FROM sys.indexes i
WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
ORDER BY i.name;

PRINT '=== 3. TABLAS/FKs/CONSTRAINTS NUEVAS ===';
SELECT Objeto = v.Nombre,
       Existe = CASE WHEN OBJECT_ID(v.Nombre, v.Tipo) IS NULL THEN 'NO' ELSE 'SI' END
FROM (VALUES
    ('dbo.Indicadores_Ciclo_Captura', 'U'),
    ('dbo.Indicadores_Ciclo_Necesidad_Detalle', 'U')
) v(Nombre, Tipo);

SELECT fk.name AS ForeignKey, fk.parent_object_id AS TablaOrigen, fk.referenced_object_id AS TablaDestino
FROM sys.foreign_keys fk
WHERE fk.parent_object_id IN (OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle'),
                              OBJECT_ID('dbo.Indicadores_Ciclo_Captura'));

SELECT constraint_name = kc.name, tipo = kc.type_desc, tabla = OBJECT_NAME(kc.parent_object_id)
FROM sys.key_constraints kc
WHERE kc.parent_object_id IN (OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle'),
                              OBJECT_ID('dbo.Indicadores_Ciclo_Captura'));

PRINT '=== 4. DEFAULTS DE COLUMNAS NUEVAS ===';
SELECT c.name AS Columna, dc.name AS DefaultConstraint, dc.definition
FROM sys.columns c
LEFT JOIN sys.default_constraints dc
       ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
  AND c.name IN ('CicloHito','VersionCalculo','DiasNecesariosVencidos','DiasNecesariosPorVencer',
        'DiasCubiertosVencidos','DiasNecesariosTransicion','DiasNecesariosOperativoCarry','DiasCubiertosPorVencer')
ORDER BY c.name;

PRINT '=== 5. HUELLA HISTORICA POST-MIGRACION (comparar con preflight seccion 7) ===';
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
       SumDiasEjecutados = SUM(DiasEjecutados),
       SumDiasSinVencimiento = SUM(DiasSinVencimiento),
       SumSaldoDisponible = SUM(SaldoDisponible)
FROM dbo.Indicadores_Snapshot_Mensual;

PRINT '=== 6. FILAS LEGADAS: deben conservar CicloHito=operativo y VersionCalculo=1 ===';
SELECT CicloHito, VersionCalculo, Filas = COUNT_BIG(*)
FROM dbo.Indicadores_Snapshot_Mensual
GROUP BY CicloHito, VersionCalculo
ORDER BY CicloHito, VersionCalculo;

SELECT LegadasSinFechaReferencia = SUM(CASE WHEN FechaReferencia IS NULL THEN 1 ELSE 0 END),
       LegadasOperativoV1 = SUM(CASE WHEN CicloHito = 'operativo' AND VersionCalculo = 1 THEN 1 ELSE 0 END)
FROM dbo.Indicadores_Snapshot_Mensual;

PRINT '=== 7. INTEGRIDAD DE CLAVES NUEVAS ===';
SELECT DuplicadosClaveNueva = COUNT(*)
FROM (
    SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo
    FROM dbo.Indicadores_Snapshot_Mensual
    GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo
    HAVING COUNT(*) > 1
) d;

SELECT HuerfanosEmpleado = COUNT(*)
FROM dbo.Indicadores_Snapshot_Mensual s
LEFT JOIN dbo.Empleados e ON e.EmployeeID = s.EmployeeID
WHERE e.EmployeeID IS NULL;

SELECT HuerfanosEmpleadoDetalle = COUNT(*)
FROM dbo.Indicadores_Ciclo_Necesidad_Detalle d
LEFT JOIN dbo.Empleados e ON e.EmployeeID = d.EmployeeID
WHERE e.EmployeeID IS NULL;

SELECT HuerfanosLedgerDetalle = COUNT(*)
FROM dbo.Indicadores_Ciclo_Necesidad_Detalle d
LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.LedgerID = d.LedgerID
WHERE l.LedgerID IS NULL;

PRINT '=== 8. INTEGRIDAD DEL DETALLE DE NECESIDAD vs SNAPSHOT (hitos v2) ===';
SELECT s.SnapshotID, s.EmployeeID, s.CicloHito, s.DiasNecesarios,
       s.DiasNecesariosVencidos, s.DiasNecesariosPorVencer,
       DetalleTotal = ISNULL(SUM(d.DiasNecesarios), 0),
       DetalleVencido = ISNULL(SUM(CASE WHEN d.Clasificacion = 'vencido' THEN d.DiasNecesarios ELSE 0 END), 0),
       DetallePorVencer = ISNULL(SUM(CASE WHEN d.Clasificacion = 'por-vencer' THEN d.DiasNecesarios ELSE 0 END), 0)
FROM dbo.Indicadores_Snapshot_Mensual s
LEFT JOIN dbo.Indicadores_Ciclo_Necesidad_Detalle d ON d.SnapshotID = s.SnapshotID
WHERE s.CicloHito = 'apertura' AND s.VersionCalculo = 2
GROUP BY s.SnapshotID, s.EmployeeID, s.CicloHito, s.DiasNecesarios,
         s.DiasNecesariosVencidos, s.DiasNecesariosPorVencer
HAVING ABS(ISNULL(SUM(d.DiasNecesarios), 0) - s.DiasNecesarios) > 0.0001
    OR ABS(ISNULL(SUM(CASE WHEN d.Clasificacion = 'vencido' THEN d.DiasNecesarios ELSE 0 END), 0) - s.DiasNecesariosVencidos) > 0.0001
    OR ABS(ISNULL(SUM(CASE WHEN d.Clasificacion = 'por-vencer' THEN d.DiasNecesarios ELSE 0 END), 0) - s.DiasNecesariosPorVencer) > 0.0001;

PRINT '=== 9. INVARIANTE CRITICO vs CARRY OPERATIVO (solo filas con Carry calculado) ===';
SELECT RevisarCriticoMayorQueCarry = COUNT(*)
FROM dbo.Indicadores_Snapshot_Mensual
WHERE DiasNecesariosOperativoCarry > 0
  AND DiasNecesarios > DiasNecesariosOperativoCarry + 0.0001;

SELECT RevisarComposicionCritica = COUNT(*)
FROM dbo.Indicadores_Snapshot_Mensual
WHERE DiasNecesariosOperativoCarry > 0
  AND ABS((DiasNecesariosVencidos + DiasNecesariosPorVencer + DiasNecesariosTransicion) - DiasNecesarios) > 0.0001;

PRINT '=== 10. CONTEO DE TABLAS NUEVAS ===';
SELECT Tabla = 'Indicadores_Ciclo_Captura',
       Filas = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Captura') AND p.index_id IN (0,1))
UNION ALL
SELECT 'Indicadores_Ciclo_Necesidad_Detalle',
       (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID('dbo.Indicadores_Ciclo_Necesidad_Detalle') AND p.index_id IN (0,1));

PRINT '=== 11. MUESTRA DE LOS CASOS FUNCIONALES (por nombre) ===';
SELECT e.EmployeeID, e.FullName, e.Status,
       s.Anio, s.Mes, s.CicloHito, s.VersionCalculo,
       s.DiasNecesarios, s.DiasNecesariosVencidos, s.DiasNecesariosPorVencer,
       s.DiasNecesariosOperativoCarry, s.DiasCubiertosVencidos, s.DiasCubiertosPorVencer,
       s.DiasTruncosExcluidos, s.SaldoDisponible, s.PoliticaVencidos, s.FechaReferencia
FROM dbo.Empleados e
LEFT JOIN dbo.Indicadores_Snapshot_Mensual s ON s.EmployeeID = e.EmployeeID
WHERE e.FullName LIKE '%Luis Miguel%'
   OR e.FullName LIKE '%Sidney%'
   OR e.FullName LIKE '%Joselyn%'
   OR e.FullName LIKE '%Jorge Luis Minaya%'
   OR e.FullName LIKE '%Jenni Chuctaya%'
ORDER BY e.FullName, s.Anio DESC, s.Mes DESC, s.CicloHito, s.VersionCalculo;

PRINT '=== 12. RECONCILIACION LEDGER vs LINEA BASE (usar docs/vacaciones/indicadores-v2-reconciliacion.sql) ===';
SELECT Chequeo = 'Reconciliacion', Nota = 'Ejecutar docs/vacaciones/indicadores-v2-reconciliacion.sql ajustando FechaReferencia/InicioHorizonte/FinHorizonte/Anio/Mes.';

PRINT '=== 13. CONGELAMIENTO: el cierre conserva la necesidad de la apertura ===';
SELECT RevisarCierreDistintoDeApertura = COUNT(*)
FROM dbo.Indicadores_Snapshot_Mensual c
JOIN dbo.Indicadores_Snapshot_Mensual a
  ON a.Anio = c.Anio AND a.Mes = c.Mes AND a.EmployeeID = c.EmployeeID
 AND a.CicloHito = 'apertura' AND a.VersionCalculo = 2
WHERE c.CicloHito = 'cierre' AND c.VersionCalculo = 2
  AND ABS(c.DiasNecesarios - a.DiasNecesarios) > 0.0001;

PRINT '=== 14. CICLOS ABIERTOS SIN CIERRE Y CIERRES SIN APERTURA ===';
SELECT AperturasSinCierre = COUNT(*)
FROM dbo.Indicadores_Ciclo_Captura a
WHERE a.CicloHito = 'apertura' AND a.VersionCalculo = 2 AND a.Finalizada = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.Indicadores_Ciclo_Captura c
                  WHERE c.Anio = a.Anio AND c.Mes = a.Mes AND c.CicloHito = 'cierre'
                    AND c.VersionCalculo = 2 AND c.Finalizada = 1);

SELECT CierresSinApertura = COUNT(*)
FROM dbo.Indicadores_Ciclo_Captura c
WHERE c.CicloHito = 'cierre' AND c.VersionCalculo = 2 AND c.Finalizada = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.Indicadores_Ciclo_Captura a
                  WHERE a.Anio = c.Anio AND a.Mes = c.Mes AND a.CicloHito = 'apertura'
                    AND a.VersionCalculo = 2 AND a.Finalizada = 1);

PRINT '=== 15. METADATOS Y CRON DEL JOB indicators-snapshot (migracion 94) ===';
SELECT Code, DisplayName, Description, CronExpression, TimeZoneId, RecoveryPolicy, Category, DisplayOrder,
       Estado = CASE WHEN DisplayName = N'Captura de cumplimiento vacacional'
                      AND CronExpression = '0 5 * * *'
                      AND TimeZoneId = 'America/Lima'
                      AND RecoveryPolicy = 'Latest'
                      AND Category = 'InternalProcess'
                      AND DisplayOrder = 70
                     THEN 'OK' ELSE 'REVISAR' END
FROM dbo.IntegrationEndpoints
WHERE Code = 'indicators-snapshot';
