/*
   Diagnóstico de solo lectura para Gestión Vacacional (fases 1 y 2).
   Contrasta el esquema efectivo con las entidades y migraciones 70, 83, 85 y 88.

   Seguridad: SOLO SELECT a catálogos y métricas agregadas. No lee nombres, documentos,
   movimientos individuales ni evidencia; no usa temporales ni modifica objetos/datos.
   Ejecutar en la base objetivo y compartir los resultados de los tres bloques.
*/
SET NOCOUNT ON;

-- 1. Contexto de ejecución (no modifica nada).
SELECT DB_NAME() AS BaseDatos, @@SERVERNAME AS Instancia;

-- 2. Existencia de tablas y columnas que consumen actualmente EF Core.
DECLARE @Objetos TABLE
(
    Tabla sysname NOT NULL,
    Columna sysname NOT NULL,
    RequeridaPor nvarchar(120) NOT NULL,
    PRIMARY KEY (Tabla, Columna)
);

INSERT @Objetos (Tabla, Columna, RequeridaPor) VALUES
 (N'EmpleadoPeriodos', N'VinculoLaboralId', N'EmployeePeriodConfiguration / resolución de vínculo'),
 (N'Vacaciones_Movimientos', N'VinculoLaboralId', N'VacationMovementConfiguration'),
 (N'Vacaciones_Movimientos', N'EarningPeriodId', N'VacationMovementConfiguration'),
 (N'Vacaciones_Movimientos', N'PostingKey', N'idempotencia de movimientos'),
 (N'Vacaciones_Movimientos', N'ReversalOfMovementId', N'reversos append-only'),
 (N'Vacaciones_Movimientos', N'SourceSystem', N'origen de evidencia'),
 (N'Vacaciones_Movimientos', N'SourceRecordKey', N'identidad de evidencia'),
 (N'Vacaciones_Movimientos', N'SourceHash', N'hash de evidencia'),
 (N'Vacaciones_Movimientos', N'OpeningRunId', N'trazabilidad de apertura'),
 (N'Vacaciones_Movimientos', N'Confianza', N'clasificación de evidencia'),
 (N'Vacaciones_Movimientos', N'EstadoRevision', N'estado de revisión'),
 (N'Vacaciones_LedgerFinal', N'VinculoLaboralId', N'proyección C4'),
 (N'Vacaciones_LedgerFinal', N'EarningPeriodId', N'proyección C4'),
 (N'Vacaciones_LedgerFinal', N'OpeningRunId', N'proyección C4'),
 (N'Vacaciones_LedgerFinal', N'ReservasAprobadas', N'reservas proyectadas'),
 (N'Vacaciones_LedgerFinal', N'Suspense', N'compensaciones sin atribución'),
 (N'Vacaciones_LedgerFinal', N'Confianza', N'confianza proyectada'),
 (N'Solicitud_Asignaciones', N'VinculoLaboralId', N'asignación por vínculo'),
 (N'Solicitud_Asignaciones', N'EarningPeriodId', N'asignación por período de servicio'),
 (N'Acuerdos_Compra', N'MovimientoID', N'enlace acuerdo-asiento'),
 (N'Acuerdos_Compra', N'NumeroDocumentoLegal', N'evidencia documental'),
 (N'Acuerdos_Compra', N'EsHistorico', N'ruta de regularización histórica'),
 (N'Acuerdos_Compra', N'EstadoContable', N'estado de contabilización'),
 (N'Acuerdos_Compra', N'SourceRecordKey', N'idempotencia de incorporación'),
 (N'Acuerdos_Compra', N'VinculoLaboralId', N'identidad laboral del acuerdo'),
 (N'Acuerdos_Compra', N'EarningPeriodId', N'período de origen del acuerdo'),
 (N'Convenios_Acumulacion', N'MovimientoID', N'enlace convenio-asiento'),
 (N'Convenios_Acumulacion', N'NumeroDocumentoLegal', N'evidencia documental'),
 (N'Convenios_Acumulacion', N'EsHistorico', N'ruta de regularización histórica'),
 (N'Convenios_Acumulacion', N'EstadoContable', N'estado de contabilización'),
 (N'Convenios_Acumulacion', N'SourceRecordKey', N'idempotencia de incorporación'),
 (N'Convenios_Acumulacion', N'VinculoLaboralId', N'identidad laboral del convenio'),
 (N'Convenios_Acumulacion', N'EarningPeriodId', N'período de origen del convenio'),
 (N'Vacaciones_Movimientos_Auditoria', N'MovimientoID', N'auditoría de movimientos'),
 (N'Vacaciones_Cierres', N'VinculoLaboralId', N'cierre por vínculo'),
 (N'Vacaciones_Cierres', N'EarningPeriodId', N'cierre por período'),
 (N'Vacaciones_Cierres', N'MovimientoID', N'enlace cierre-asiento'),
 (N'Vacaciones_Apertura_Reemplazos', N'OpeningRunId', N'trazabilidad de reemplazos de apertura'),
 (N'Remuneraciones_Historico_Auditoria', N'Accion', N'auditoría de incorporación/documentación'),
 (N'Remuneraciones_Historico_Auditoria', N'Actor', N'auditoría de responsable'),
 (N'Remuneraciones_Historico_Auditoria', N'SourceRecordKey', N'auditoría de evidencia'),
 (N'Remuneraciones_Historico_Auditoria', N'MovimientoID', N'auditoría de asiento'),
 (N'Remuneraciones_Historico_Auditoria', N'Detalle', N'auditoría de motivo y resultado'),
 (N'Vacaciones_Periodos', N'PeriodID', N'entidad/configuración histórica; confirmar disponibilidad física');

SELECT
    x.Tabla,
    x.Columna,
    x.RequeridaPor,
    CASE WHEN t.object_id IS NULL THEN N'TABLA AUSENTE'
         WHEN c.column_id IS NULL THEN N'COLUMNA AUSENTE'
         ELSE N'PRESENTE' END AS Estado,
    ty.name AS Tipo,
    c.max_length AS LongitudBytes,
    c.precision AS Precision,
    c.scale AS Escala,
    c.is_nullable AS EsNullable
FROM @Objetos x
LEFT JOIN sys.tables t ON t.object_id = OBJECT_ID(N'dbo.' + QUOTENAME(x.Tabla), N'U')
LEFT JOIN sys.columns c ON c.object_id = t.object_id AND c.name = x.Columna
LEFT JOIN sys.types ty ON ty.user_type_id = c.user_type_id
ORDER BY x.Tabla, x.Columna;

-- 3. Índices y claves relevantes. No devuelve filas de negocio.
SELECT
    OBJECT_NAME(i.object_id) AS Tabla,
    i.name AS Indice,
    i.is_unique AS EsUnico,
    i.is_disabled AS Deshabilitado,
    i.has_filter AS TieneFiltro,
    i.filter_definition AS Filtro
FROM sys.indexes i
WHERE i.object_id IN
(
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'), OBJECT_ID(N'dbo.Vacaciones_Cierres'),
    OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'), OBJECT_ID(N'dbo.Solicitud_Asignaciones'),
    OBJECT_ID(N'dbo.Acuerdos_Compra'), OBJECT_ID(N'dbo.Convenios_Acumulacion'),
    OBJECT_ID(N'dbo.EmpleadoPeriodos'), OBJECT_ID(N'dbo.Vacaciones_Movimientos_Auditoria'),
    OBJECT_ID(N'dbo.Vacaciones_Apertura_Reemplazos')
)
  AND i.name IS NOT NULL
ORDER BY Tabla, Indice;

SELECT
    OBJECT_NAME(fk.parent_object_id) AS Tabla,
    fk.name AS ClaveForanea,
    OBJECT_NAME(fk.referenced_object_id) AS TablaReferenciada,
    fk.is_disabled AS Deshabilitada,
    fk.is_not_trusted AS NoConfiable
FROM sys.foreign_keys fk
WHERE fk.parent_object_id IN
(
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'), OBJECT_ID(N'dbo.Vacaciones_Cierres'),
    OBJECT_ID(N'dbo.Solicitud_Asignaciones'), OBJECT_ID(N'dbo.Acuerdos_Compra'),
    OBJECT_ID(N'dbo.Convenios_Acumulacion'), OBJECT_ID(N'dbo.Vacaciones_Apertura_Reemplazos')
)
ORDER BY Tabla, ClaveForanea;

SELECT
    OBJECT_NAME(cc.parent_object_id) AS Tabla,
    cc.name AS Restriccion,
    cc.is_disabled AS Deshabilitada,
    cc.is_not_trusted AS NoConfiable,
    cc.definition AS Definicion
FROM sys.check_constraints cc
WHERE cc.parent_object_id IN
(
    OBJECT_ID(N'dbo.Vacaciones_Movimientos'), OBJECT_ID(N'dbo.Acuerdos_Compra'),
    OBJECT_ID(N'dbo.Convenios_Acumulacion')
)
ORDER BY Tabla, Restriccion;

-- 4. Métricas agregadas para detectar huecos que condicionen la operación.
-- Solo se ejecuta cada consulta cuando existen las tablas/columnas requeridas.
IF OBJECT_ID(N'dbo.Vacaciones_Movimientos', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Vacaciones_Movimientos', N'PostingKey') IS NOT NULL
   AND COL_LENGTH(N'dbo.Vacaciones_Movimientos', N'ReversalOfMovementId') IS NOT NULL
   AND COL_LENGTH(N'dbo.Vacaciones_Movimientos', N'VinculoLaboralId') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT N''Vacaciones_Movimientos'' AS Fuente,
               COUNT_BIG(*) AS Total,
               SUM(CONVERT(bigint, CASE WHEN Estado = ''Vigente'' THEN 1 ELSE 0 END)) AS Vigentes,
               SUM(CONVERT(bigint, CASE WHEN Estado = ''Vigente'' AND PostingKey IS NULL THEN 1 ELSE 0 END)) AS VigentesSinPostingKey,
               SUM(CONVERT(bigint, CASE WHEN Estado = ''Vigente'' AND VinculoLaboralId IS NULL THEN 1 ELSE 0 END)) AS VigentesSinVinculo,
               SUM(CONVERT(bigint, CASE WHEN Estado = ''Vigente'' AND TipoMovimiento = ''Compensacion'' AND Dias < 0 AND Periodo IS NULL THEN 1 ELSE 0 END)) AS CompensacionesEnSuspense
        FROM dbo.Vacaciones_Movimientos;';
END;

IF OBJECT_ID(N'dbo.EmpleadoPeriodos', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.EmpleadoPeriodos', N'VinculoLaboralId') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT N''EmpleadoPeriodos'' AS Fuente,
               COUNT_BIG(*) AS Total,
               SUM(CONVERT(bigint, CASE WHEN VinculoLaboralId IS NULL THEN 1 ELSE 0 END)) AS SinVinculo
        FROM dbo.EmpleadoPeriodos;';
END;

IF OBJECT_ID(N'dbo.Acuerdos_Compra', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Acuerdos_Compra', N'EsHistorico') IS NOT NULL
   AND COL_LENGTH(N'dbo.Acuerdos_Compra', N'EstadoContable') IS NOT NULL
   AND COL_LENGTH(N'dbo.Acuerdos_Compra', N'MovimientoID') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT N''Acuerdos_Compra'' AS Fuente,
               COUNT_BIG(*) AS Total,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 THEN 1 ELSE 0 END)) AS Historicos,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 AND MovimientoID IS NULL THEN 1 ELSE 0 END)) AS HistoricosSinMovimientoVinculado,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 AND (EstadoContable IS NULL OR EstadoContable = '''') THEN 1 ELSE 0 END)) AS HistoricosSinEstadoContable
        FROM dbo.Acuerdos_Compra;';
END;

IF OBJECT_ID(N'dbo.Convenios_Acumulacion', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Convenios_Acumulacion', N'EsHistorico') IS NOT NULL
   AND COL_LENGTH(N'dbo.Convenios_Acumulacion', N'EstadoContable') IS NOT NULL
   AND COL_LENGTH(N'dbo.Convenios_Acumulacion', N'MovimientoID') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT N''Convenios_Acumulacion'' AS Fuente,
               COUNT_BIG(*) AS Total,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 THEN 1 ELSE 0 END)) AS Historicos,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 AND MovimientoID IS NULL THEN 1 ELSE 0 END)) AS HistoricosSinMovimientoVinculado,
               SUM(CONVERT(bigint, CASE WHEN EsHistorico = 1 AND (EstadoContable IS NULL OR EstadoContable = '''') THEN 1 ELSE 0 END)) AS HistoricosSinEstadoContable
        FROM dbo.Convenios_Acumulacion;';
END;

-- 5. Existencia de tablas de soporte; resultado seguro incluso en esquemas antiguos.
SELECT expected.Nombre,
       CASE WHEN OBJECT_ID(N'dbo.' + QUOTENAME(expected.Nombre), N'U') IS NULL THEN N'AUSENTE' ELSE N'PRESENTE' END AS Estado
FROM (VALUES
    (N'Vacaciones_Movimientos_Auditoria'), (N'Vacaciones_Cierres'),
    (N'Vacaciones_Apertura_Reemplazos'), (N'Vacaciones_Periodos'),
    (N'Remuneraciones_Historico_Auditoria')
) expected(Nombre)
ORDER BY expected.Nombre;
