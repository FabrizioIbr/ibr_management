SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
/* ============================================================================
   PREFLIGHT 96 - Indicadores: fotografías y objetivos (SOLO LECTURA)
   Ejecutar manualmente ANTES de db/migrations/historical/96_2026-12-12_indicadores_fotos_objetivos.sql.
   Requiere que 93 y 94 ya estén aplicadas. No contiene DDL/DML.
   Guardar la sección 7 (huella histórica) y compararla con postcheck_96.
   ============================================================================ */
SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

PRINT '=== 0. CONTEXTO ===';
SELECT DB_NAME() AS BaseDatos, SUSER_SNAME() AS Usuario, SYSDATETIME() AS FechaServidor,
       CAST(SERVERPROPERTY('ProductVersion') AS varchar(50)) AS VersionSQL,
       CAST(SERVERPROPERTY('Edition') AS varchar(100)) AS Edicion;

PRINT '=== 1. OBJETOS BASE REQUERIDOS (93/94 aplicadas) ===';
SELECT Requerido = v.Nombre,
       Existe = CASE WHEN OBJECT_ID(v.Nombre, v.Tipo) IS NULL THEN 'NO' ELSE 'SI' END,
       v.Motivo
FROM (VALUES
    ('dbo.Indicadores_Snapshot_Mensual', 'U', 'Snapshot V2 (07/51/79/93)'),
    ('dbo.Indicadores_Ciclo_Captura', 'U', 'Captura por ciclo (93)'),
    ('dbo.Indicadores_Ciclo_Necesidad_Detalle', 'U', 'Detalle de necesidad (93)'),
    ('dbo.Empleados', 'U', 'FK del detalle'),
    ('dbo.Vacaciones_LedgerFinal', 'U', 'FK del detalle'),
    ('dbo.IntegrationEndpoints', 'U', 'Metadatos del job (80/94)'),
    ('dbo.IntegrationConnections', 'U', 'Conexión interna del job (80)')
) v(Nombre, Tipo, Motivo);

PRINT '=== 2. COLUMNAS QUE AGREGA LA MIGRACION 96 (estado actual) ===';
SELECT r.Tabla, r.Columna, r.TipoEsperado,
       Existe = CASE WHEN c.name IS NULL THEN 'NO' ELSE 'SI' END,
       t.name AS TipoActual, c.is_nullable
FROM (VALUES
    ('dbo.Indicadores_Snapshot_Mensual', 'FechaFotografia', 'date NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'FechaFotografia', 'date NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoPlanificacion', 'decimal(5,2) NOT NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoRegistroBuk', 'decimal(5,2) NOT NULL'),
    ('dbo.Indicadores_Ciclo_Captura', 'ObjetivoGoce', 'decimal(5,2) NOT NULL')
) r(Tabla, Columna, TipoEsperado)
OUTER APPLY (SELECT name, system_type_id, user_type_id, is_nullable
             FROM sys.columns
             WHERE object_id = OBJECT_ID(r.Tabla) AND name = r.Columna) c
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id;

PRINT '=== 3. INDICES QUE LA MIGRACION 96 RECREA (definición actual) ===';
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
            THEN 'SI' ELSE 'NO (se recreará con SQL dinámico)' END
FROM sys.indexes i
WHERE i.object_id IN (OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'),
                      OBJECT_ID('dbo.Indicadores_Ciclo_Captura'))
  AND i.name IN ('UX_Indicadores_Ciclo_Empleado', 'UX_Indicadores_Captura_Ciclo_Hito_Version')
ORDER BY i.name;

PRINT '=== 4. FKs ENTRANTES QUE REFERENCIAN LAS CLAVES A RECREAR (bloquearían el DROP del índice) ===';
SELECT fk.name AS ForeignKey, OBJECT_NAME(fk.parent_object_id) AS TablaOrigen,
       OBJECT_NAME(fk.referenced_object_id) AS TablaDestino, i.name AS IndiceReferenciado
FROM sys.foreign_keys fk
LEFT JOIN sys.indexes i ON i.object_id = fk.referenced_object_id AND i.index_id = fk.key_index_id
WHERE fk.referenced_object_id IN (OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'),
                                  OBJECT_ID('dbo.Indicadores_Ciclo_Captura'));
IF @@ROWCOUNT = 0 PRINT 'OK: sin FKs entrantes sobre las tablas de indicadores.';

PRINT '=== 5. DUPLICADOS DE LAS CLAVES NUEVAS (incluyen FechaFotografia) ===';
IF COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'FechaFotografia') IS NOT NULL
   AND COL_LENGTH('dbo.Indicadores_Snapshot_Mensual', 'CicloHito') IS NOT NULL
BEGIN
    EXEC(N'
    SELECT DuplicadosSnapshot = COUNT(*)
    FROM (
        SELECT Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
        FROM dbo.Indicadores_Snapshot_Mensual
        GROUP BY Anio, Mes, EmployeeID, CicloHito, VersionCalculo, FechaFotografia
        HAVING COUNT(*) > 1
    ) d;');
END
ELSE
    SELECT Chequeo = 'DuplicadosSnapshot', Resultado = 'No aplica: FechaFotografia/CicloHito aún no existen';

IF COL_LENGTH('dbo.Indicadores_Ciclo_Captura', 'FechaFotografia') IS NOT NULL
BEGIN
    EXEC(N'
    SELECT DuplicadosCaptura = COUNT(*)
    FROM (
        SELECT Anio, Mes, CicloHito, VersionCalculo, FechaFotografia
        FROM dbo.Indicadores_Ciclo_Captura
        GROUP BY Anio, Mes, CicloHito, VersionCalculo, FechaFotografia
        HAVING COUNT(*) > 1
    ) d;');
END
ELSE
    SELECT Chequeo = 'DuplicadosCaptura', Resultado = 'No aplica: FechaFotografia aún no existe';

PRINT '=== 6. TABLA DE OBJETIVOS Y ENDPOINTS (estado actual) ===';
SELECT Tabla = 'dbo.Indicadores_Objetivos',
       Existe = CASE WHEN OBJECT_ID('dbo.Indicadores_Objetivos', 'U') IS NULL THEN 'NO' ELSE 'SI' END;

IF OBJECT_ID('dbo.IntegrationEndpoints', 'U') IS NOT NULL
    EXEC(N'SELECT Code, DisplayName, CronExpression, TimeZoneId, Category, DisplayOrder,
                  IsEnabled, AutoRunEnabled, AllowManualRun, RecoveryPolicy
           FROM dbo.IntegrationEndpoints
           WHERE Code IN (''indicators-snapshot'', ''indicators-opening'')
           ORDER BY Code;');
ELSE
    SELECT Chequeo = 'IntegrationEndpoints', Resultado = 'NO EXISTE: aplicar 80/93/94 antes de 96';

PRINT '=== 6b. ESTADO ESPERADO DE indicators-opening (si ya existe) ===';
IF EXISTS (SELECT 1 FROM dbo.IntegrationEndpoints WHERE Code = 'indicators-opening')
    SELECT Code, IsEnabled, AutoRunEnabled, AllowManualRun, CronExpression, TimeZoneId, RecoveryPolicy,
           Estado = CASE WHEN AutoRunEnabled = 0 AND AllowManualRun = 1
                          THEN 'OK (apertura automática apagada, manual habilitada)'
                          ELSE 'REVISAR: 96 normalizará AutoRunEnabled=0 y AllowManualRun=1' END
    FROM dbo.IntegrationEndpoints
    WHERE Code = 'indicators-opening';
ELSE
    SELECT Chequeo = 'indicators-opening',
           Resultado = 'No existe: la migración 96 lo creará con AutoRunEnabled=0 y AllowManualRun=1';

PRINT '=== 7. HUELLA HISTORICA (guardar y comparar con postcheck_96 sección 6) ===';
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

PRINT '=== 8. BLOQUEOS ACTIVOS SOBRE LAS TABLAS (ideal: ninguna escritura) ===';
SELECT request_session_id, resource_type, request_mode, request_status,
       OBJECT_NAME(resource_associated_entity_id) AS Objeto
FROM sys.dm_tran_locks
WHERE resource_database_id = DB_ID()
  AND resource_associated_entity_id IN (OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'),
                                        OBJECT_ID('dbo.Indicadores_Ciclo_Captura'));
