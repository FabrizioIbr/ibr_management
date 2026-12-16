SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
/* ============================================================================
   PREFLIGHT 93+94 - Indicadores ciclo trimestral y job V2 (SOLO LECTURA)
   Ejecutar manualmente ANTES de db/migrations/historical/93_2026-12-10_indicadores_ciclo_trimestral.sql y db/migrations/historical/94_2026-12-11_indicadores_job_ciclo.sql.
   No contiene DML/DDL. Guardar la salida completa: la seccion 7 (huella historica)
   se compara con postcheck_93 para demostrar que no hubo perdida de datos.
   ============================================================================ */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

PRINT '=== 0. CONTEXTO ===';
SELECT DB_NAME() AS BaseDatos, SUSER_SNAME() AS Usuario, SYSDATETIME() AS FechaServidor,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(50)) AS VersionSQL,
       CAST(SERVERPROPERTY('Edition') AS varchar(100)) AS Edicion;

PRINT '=== 1. OBJETOS BASE REQUERIDOS ===';
SELECT Requerido = v.Nombre,
       Existe = CASE WHEN OBJECT_ID(v.Nombre, v.Tipo) IS NULL THEN 'NO' ELSE 'SI' END,
       v.Motivo
FROM (VALUES
    ('dbo.Indicadores_Snapshot_Mensual', 'U', 'Snapshot de indicadores (07/51/79)'),
    ('dbo.Indicadores_PoliticaVencidos', 'U', 'Politica Carry/Freeze mensual (79)'),
    ('dbo.Empleados', 'U', 'FK de captura y detalle de necesidad'),
    ('dbo.Vacaciones_LedgerFinal', 'U', 'FK de detalle de necesidad'),
    ('dbo.Solicitudes_Vacaciones', 'U', 'Consumidor de snapshots / conciliacion'),
    ('dbo.Solicitud_Asignaciones', 'U', 'Consumidor de snapshots / conciliacion')
) v(Nombre, Tipo, Motivo);

PRINT '=== 2. COLUMNAS ACTUALES DE Indicadores_Snapshot_Mensual ===';
SELECT c.column_id, c.name AS Columna, t.name AS Tipo, c.max_length, c.precision, c.scale,
       c.is_nullable, dc.name AS DefaultConstraint, dc.definition AS DefaultDefinition
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc
       ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
ORDER BY c.column_id;

PRINT '=== 3. COLUMNAS QUE REQUIERE LA MIGRACION 93 (esperado decimal(12,4)) ===';
SELECT r.Columna, r.TipoEsperado,
       Existe = CASE WHEN c.name IS NULL THEN 'NO' ELSE 'SI' END,
       c.name AS ColumnaActual, t.name AS TipoActual, c.precision, c.scale, c.is_nullable
FROM (VALUES
    ('CicloHito', 'varchar(20) NOT NULL'),
    ('VersionCalculo', 'smallint NOT NULL'),
    ('FechaReferencia', 'date NULL'),
    ('DiasNecesariosVencidos', 'decimal(12,4) NOT NULL'),
    ('DiasNecesariosPorVencer', 'decimal(12,4) NOT NULL'),
    ('DiasCubiertosVencidos', 'decimal(12,4) NOT NULL'),
    ('DiasNecesariosTransicion', 'decimal(12,4) NOT NULL'),
    ('DiasNecesariosOperativoCarry', 'decimal(12,4) NOT NULL'),
    ('DiasCubiertosPorVencer', 'decimal(12,4) NOT NULL'),
    ('PoliticaVencidos', 'char(1) NULL'),
    ('DiasExcluidosPolitica', 'decimal(12,4) NOT NULL'),
    ('DiasTruncosExcluidos', 'decimal(12,4) NOT NULL')
) r(Columna, TipoEsperado)
LEFT JOIN sys.columns c
       ON c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND c.name = r.Columna
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id;

PRINT '=== 3b. COLUMNAS METRICAS A AMPLIAR A decimal(12,4) ===';
SELECT c.name AS Columna, t.name AS Tipo, c.precision, c.scale,
       RequiereAmpliar = CASE WHEN t.name = 'decimal' AND (c.precision < 12 OR c.scale < 4) THEN 'SI' ELSE 'NO' END
FROM sys.columns c
JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
  AND c.name IN ('DiasNecesarios','DiasNecesariosVencidos','DiasNecesariosPorVencer',
        'DiasNecesariosOperativoCarry','DiasCubiertosVencidos','DiasCubiertosPorVencer',
        'DiasNecesariosDevengo','DiasSaldoRiesgo','DiasSaldoDevengo','DiasPlanificados',
        'DiasRegistrados','DiasEjecutados','DiasPlanificadosTotal','DiasRegistradosTotal',
        'DiasEjecutadosTotal','DiasCortadosPorVencimiento','DiasRegistradosSinPlan',
        'DiasSinVencimiento','SaldoDisponible','DiasExcluidosPolitica','DiasTruncosExcluidos')
ORDER BY c.name;

PRINT '=== 4. INDICES EXISTENTES ===';
SELECT i.name AS Indice, i.type_desc, i.is_unique, i.is_primary_key,
       STUFF((SELECT ', ' + c2.name
              FROM sys.index_columns ic2
              JOIN sys.columns c2 ON c2.object_id = ic2.object_id AND c2.column_id = ic2.column_id
              WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND ic2.is_included_column = 0
              ORDER BY ic2.key_ordinal
              FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, '') AS ColumnasClave
FROM sys.indexes i
WHERE i.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
ORDER BY i.name;

PRINT '=== 4b. FKs QUE REFERENCIAN Indicadores_Snapshot_Mensual (bloquean el DROP del indice viejo) ===';
SELECT fk.name AS ForeignKey, i.name AS IndiceReferenciado
FROM sys.foreign_keys fk
LEFT JOIN sys.indexes i
       ON i.object_id = fk.referenced_object_id AND i.index_id = fk.key_index_id
WHERE fk.referenced_object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual');

PRINT '=== 4c. INDICES QUE USAN COLUMNAS A ALTERAR (pueden bloquear ALTER COLUMN) ===';
SELECT i.name AS Indice, c.name AS Columna, ic.is_included_column
FROM sys.index_columns ic
JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE ic.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
  AND c.name IN ('DiasNecesarios','DiasNecesariosDevengo','DiasSaldoRiesgo','DiasSaldoDevengo',
        'DiasPlanificados','DiasRegistrados','DiasEjecutados','DiasPlanificadosTotal',
        'DiasRegistradosTotal','DiasEjecutadosTotal','DiasCortadosPorVencimiento',
        'DiasRegistradosSinPlan','DiasSinVencimiento','SaldoDisponible','DiasExcluidosPolitica','DiasTruncosExcluidos')
ORDER BY i.name, c.name;

PRINT '=== 4d. COLUMNAS CALCULADAS QUE DEPENDEN DE ESAS COLUMNAS (bloquean ALTER COLUMN) ===';
SELECT cc.name AS ColumnaCalculada, cc.definition
FROM sys.computed_columns cc
WHERE cc.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual');

PRINT '=== 5. DUPLICADOS CLAVE VIEJA (Anio, Mes, EmployeeID) - debe ser 0 si existe UX viejo ===';
SELECT DuplicadosClaveVieja = COUNT(*)
FROM (
    SELECT Anio, Mes, EmployeeID
    FROM dbo.Indicadores_Snapshot_Mensual
    GROUP BY Anio, Mes, EmployeeID
    HAVING COUNT(*) > 1
) d;

PRINT '=== 5b. DUPLICADOS CLAVE NUEVA (solo si ya existen CicloHito/VersionCalculo) ===';
IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'CicloHito') IS NOT NULL
   AND COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'VersionCalculo') IS NOT NULL
BEGIN
    EXEC(N'
    SELECT DuplicadosClaveNueva = COUNT(*)
    FROM (
        SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo
        FROM dbo.Indicadores_Snapshot_Mensual
        GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo
        HAVING COUNT(*) > 1
    ) d;');
END
ELSE
BEGIN
    SELECT Chequeo = 'duplicados_clave_nueva', Resultado = 'No aplica: columnas aun no existen';
END

PRINT '=== 6. NULOS EN COLUMNAS QUE DEBEN SER NOT NULL ===';
SELECT c.name AS Columna, c.is_nullable
FROM sys.columns c
WHERE c.object_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual')
  AND c.name IN ('DiasNecesarios','DiasNecesariosDevengo','DiasSaldoRiesgo','DiasSaldoDevengo',
        'DiasPlanificados','DiasRegistrados','DiasEjecutados','DiasPlanificadosTotal',
        'DiasRegistradosTotal','DiasEjecutadosTotal','DiasCortadosPorVencimiento',
        'DiasRegistradosSinPlan','DiasSinVencimiento','SaldoDisponible','DiasExcluidosPolitica','DiasTruncosExcluidos')
  AND c.is_nullable = 1;
IF @@ROWCOUNT = 0 PRINT 'OK: todas las metricas existentes son NOT NULL.';

PRINT '=== 7. HUELLA HISTORICA (guardar esta salida y comparar con postcheck) ===';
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

PRINT '=== 7b. FILAS POR MES ===';
SELECT Anio, Mes, Filas = COUNT_BIG(*), Cerrados = SUM(CASE WHEN Cerrado = 1 THEN 1 ELSE 0 END)
FROM dbo.Indicadores_Snapshot_Mensual
GROUP BY Anio, Mes
ORDER BY Anio, Mes;

PRINT '=== 8. TABLAS NUEVAS DE LA MIGRACION 93 (estado actual) ===';
SELECT Tabla, Existe = CASE WHEN OBJECT_ID(Tabla, 'U') IS NULL THEN 'NO' ELSE 'SI' END,
       Filas = CASE WHEN OBJECT_ID(Tabla, 'U') IS NULL THEN NULL ELSE
               (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(Tabla) AND p.index_id IN (0,1)) END
FROM (VALUES ('dbo.Indicadores_Ciclo_Captura'), ('dbo.Indicadores_Ciclo_Necesidad_Detalle')) t(Tabla);

PRINT '=== 9. POLITICA VIGENTE (si existe) ===';
IF OBJECT_ID('dbo.Indicadores_PoliticaVencidos', 'U') IS NOT NULL
    EXEC(N'SELECT TOP 20 * FROM dbo.Indicadores_PoliticaVencidos ORDER BY VigenteDesde;');
ELSE
    SELECT Chequeo = 'Indicadores_PoliticaVencidos', Resultado = 'NO EXISTE: ejecutar 79 antes de 93';

PRINT '=== 10. SESIONES CON BLOQUEOS SOBRE LA TABLA (ideal: ninguna escritura activa) ===';
SELECT request_session_id, resource_type, request_mode, request_status
FROM sys.dm_tran_locks
WHERE resource_database_id = DB_ID()
  AND resource_associated_entity_id = OBJECT_ID('dbo.Indicadores_Snapshot_Mensual');

PRINT '=== 11. JOB indicators-snapshot ANTES DE 94 ===';
IF OBJECT_ID('dbo.IntegrationEndpoints','U') IS NOT NULL
    EXEC(N'SELECT Code, DisplayName, Description, CronExpression, TimeZoneId, RecoveryPolicy, Category, DisplayOrder FROM dbo.IntegrationEndpoints WHERE Code = ''indicators-snapshot'';');
ELSE
    SELECT Chequeo = 'IntegrationEndpoints', Resultado = 'NO EXISTE';
