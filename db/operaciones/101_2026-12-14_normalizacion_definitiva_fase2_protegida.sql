-- =============================================================================
-- 101 PROTEGIDA - EJECUTOR CONTROLADO PARA PRODUCCION (Fase 5)
-- =============================================================================
-- El historico 101_2026-12-14_normalizacion_definitiva_fase2.sql se conserva
-- integro e inmutable (hash 48aaeff91084539c67e8e6c9a39032c53ac2d678b0c1ff0cd14e1f3299c5a4e5).
-- Esta version formalmente versionada reemplaza su ejecucion productiva:
--   * usa el lock comun IBR.SchemaMigrations dentro de la transaccion;
--   * revalida TODAS las precondiciones (conteos, dependencias, linea base)
--     bajo el lock antes de eliminar;
--   * exige SHA-256 de respaldo exactamente 64 hex y huella de datos candidata
--     obtenida con 101_huella_datos_candidatos.sql sobre el respaldo restaurado;
--   * no declara "ya aplicado" solo por ausencia de candidatas/LoteOrigen.
-- Requiere ventana SIN escrituras de aplicacion (sp_getapplock no bloquea
-- escritores que no respetan el lock).
-- =============================================================================
/* ============================================================================
   NORMALIZACION DEFINITIVA FASE 2 - LIMPIEZA CONSOLIDADA (2026-12-14)
   ----------------------------------------------------------------------------
   Objetivo:
     - Retirar de la base operativa 22 tablas Backup_Corte20261214_* y 9 tablas
       de reconstruccion/apertura/archivo historico (31 tablas en total).
     - Retirar la columna obsoleta Vacaciones_LedgerFinal.LoteOrigen.
     - No tocar tablas operativas, de auditoria vigente, de otros modulos ni
       columnas con responsabilidad funcional (OpeningRunId, EsVigente, Vencidas,
       EarningPeriodId, etc.).
     - Dejar la base operativa en 70 tablas de usuario.

   Requisitos previos OBLIGATORIOS (manuales, antes de APLICAR):
     1) Respaldo completo de la base (PITR / BACPAC) y copia externa recuperable
        de las 31 tablas candidatas con datos, esquema, restricciones e indices.
     2) Prueba de restauracion de ese respaldo en una base aislada.
     3) Ejecutar el script primero en modo DIAGNOSTICO.
     4) Editar las variables @Modo, @Confirmacion, @RespaldoExternoVerificado,
        @RutaRespaldoExterno y @HashRespaldoExterno antes de aplicar.
        Con los valores por defecto el script NO modifica nada.

   Este script NO ejecuta DDL/DML sobre produccion por si solo; el operador debe
   cambiar los parametros de forma consciente. Es transaccional en APLICAR,
   aborta ante cualquier precondicion no cumplida y hace ROLLBACK total ante
   cualquier error.

   Orden de eliminacion (hijos antes que padres):
     - Historicos y backups (sin FK).
     - Tablas Temp hijas de Remapeo_Lotes.
     - Remapeo_Lotes.
     - Vacaciones_Apertura_Reemplazos.
     - ALTER TABLE Vacaciones_LedgerFinal DROP COLUMN LoteOrigen.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Modo varchar(20) = 'DIAGNOSTICO'; -- Cambiar a 'APLICAR' solo tras respaldo verificado.
DECLARE @Confirmacion nvarchar(80) = N'';
DECLARE @RespaldoExternoVerificado bit = 0;
DECLARE @RutaRespaldoExterno nvarchar(1000) = N'';
DECLARE @HashRespaldoExterno nvarchar(128) = N'';
DECLARE @HuellaDatosCandidatos nvarchar(128) = N'';
DECLARE @TablasEsperadasAntes int = 101;
DECLARE @TablasEsperadasDespues int = 70;
DECLARE @Msg nvarchar(4000);
DECLARE @Sql nvarchar(max);
DECLARE @Tabla sysname;
DECLARE @FilasEsperadas bigint;
DECLARE @FilasReales bigint;
DECLARE @Existentes int = 0;
DECLARE @Faltantes int = 0;
DECLARE @TablasAntes int;
DECLARE @TablasDespues int;
DECLARE @LockResult int;

IF @Modo NOT IN ('DIAGNOSTICO', 'APLICAR')
    THROW 51200, 'Modo invalido. Usa DIAGNOSTICO o APLICAR.', 1;

IF @Modo = 'APLICAR'
BEGIN
    IF @Confirmacion <> N'DEPURACION_NORMALIZACION_FASE2_20261214'
        THROW 51201, 'Debes asignar @Confirmacion = N''DEPURACION_NORMALIZACION_FASE2_20261214''.', 1;
    IF @RespaldoExternoVerificado <> 1
        THROW 51202, 'Debes verificar la restauracion del respaldo externo y asignar @RespaldoExternoVerificado = 1.', 1;
    IF NULLIF(LTRIM(RTRIM(@RutaRespaldoExterno)), N'') IS NULL
        THROW 51203, 'Debes registrar @RutaRespaldoExterno con la ubicacion verificable del respaldo.', 1;
    IF NULLIF(LTRIM(RTRIM(@HashRespaldoExterno)), N'') IS NULL
       OR LEN(LTRIM(RTRIM(@HashRespaldoExterno))) <> 64
       OR LTRIM(RTRIM(@HashRespaldoExterno)) LIKE N'%[^0-9a-fA-F]%'
        THROW 51204, 'Debes registrar @HashRespaldoExterno como SHA-256 hexadecimal exactamente de 64 caracteres.', 1;
    IF NULLIF(LTRIM(RTRIM(@HuellaDatosCandidatos)), N'') IS NULL
       OR LEN(LTRIM(RTRIM(@HuellaDatosCandidatos))) <> 64
       OR LTRIM(RTRIM(@HuellaDatosCandidatos)) LIKE N'%[^0-9a-fA-F]%'
        THROW 51205, 'Debes registrar @HuellaDatosCandidatos como SHA-256 hexadecimal de 64 caracteres obtenido con 101_huella_datos_candidatos.sql.', 1;
END;

SET LOCK_TIMEOUT 30000;
BEGIN TRY
    BEGIN TRANSACTION;

    EXEC @LockResult = sys.sp_getapplock
        @Resource = N'IBR.SchemaMigrations',
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 30000;
    IF @LockResult < 0
        THROW 51240, 'No se pudo adquirir el lock exclusivo IBR.SchemaMigrations para la normalizacion.', 1;
/* ----------------------------------------------------------------------------
   1) Inventario exacto de las 31 tablas candidatas y sus conteos esperados
      (fotografia del corte 100 al 2026-12-14). Si una tabla no existe o el
      conteo no coincide, se aborta: el respaldo externo no corresponderia al
      estado actual.
   -------------------------------------------------------------------------- */
DECLARE @Esperados TABLE
(
    Tabla sysname NOT NULL PRIMARY KEY,
    Filas bigint NOT NULL
);

INSERT @Esperados (Tabla, Filas) VALUES
    (N'Backup_Corte20261214_Acuerdos_Compra', 64),
    (N'Backup_Corte20261214_Acuerdos_Compra_Temp', 0),
    (N'Backup_Corte20261214_Convenios_Acumulacion', 136),
    (N'Backup_Corte20261214_Convenios_Acumulacion_Temp', 0),
    (N'Backup_Corte20261214_Manifest', 22),
    (N'Backup_Corte20261214_Planificacion_Vacaciones', 315),
    (N'Backup_Corte20261214_Remapeo_Lotes', 1692),
    (N'Backup_Corte20261214_Solicitud_Asignaciones', 306),
    (N'Backup_Corte20261214_Solicitud_Asignaciones_Temp', 399),
    (N'Backup_Corte20261214_Solicitudes_Vacaciones', 5276),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos', 0),
    (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico', 5099),
    (N'Backup_Corte20261214_Vacaciones_ApiBuk', 2620),
    (N'Backup_Corte20261214_Vacaciones_Cierres', 1216),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia', 584),
    (N'Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento', 67),
    (N'Backup_Corte20261214_Vacaciones_Definitions', 7),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal', 2727),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Historico', 4252),
    (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Temp', 4226),
    (N'Backup_Corte20261214_Vacaciones_Movimientos', 12280),
    (N'Backup_Corte20261214_Vacaciones_Movimientos_Temp', 7149),
    (N'Remapeo_Lotes', 2647),
    (N'Vacaciones_Movimientos_Temp', 21523),
    (N'Vacaciones_LedgerFinal_Temp', 6515),
    (N'Solicitud_Asignaciones_Temp', 921),
    (N'Convenios_Acumulacion_Temp', 45),
    (N'Acuerdos_Compra_Temp', 64),
    (N'Vacaciones_Apertura_Reemplazos', 0),
    (N'Vacaciones_Apertura_Reemplazos_Historico', 5099),
    (N'Vacaciones_LedgerFinal_Historico', 4252);

DECLARE @Candidatas TABLE (Tabla sysname NOT NULL PRIMARY KEY);
INSERT @Candidatas (Tabla) SELECT Tabla FROM @Esperados;

-- Ausencia de candidatas/LoteOrigen NO demuestra por si sola que 101 este aplicado.
DECLARE @TieneRegistro101 bit = 0;
DECLARE @SqlRegistro nvarchar(max);
IF OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.SchemaMigrations', N'Version') IS NOT NULL
       AND COL_LENGTH(N'dbo.SchemaMigrations', N'Kind') IS NOT NULL
    BEGIN
        SET @SqlRegistro = N'SELECT @x = CASE WHEN EXISTS (SELECT 1 FROM dbo.SchemaMigrations WHERE Version = 101 AND Kind IN (''BASELINE'',''ADOPTION'')) THEN 1 ELSE 0 END;';
        EXEC sp_executesql @SqlRegistro, N'@x bit OUTPUT', @x = @TieneRegistro101 OUTPUT;
    END;
END;

IF NOT EXISTS (SELECT 1 FROM sys.tables t JOIN @Candidatas c ON c.Tabla = t.name)
   AND COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NULL
BEGIN
    IF @TieneRegistro101 = 1
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT N'La normalizacion 101 ya esta registrada (Version 101 BASELINE/ADOPTION) y no hay candidatas ni LoteOrigen; no se reaplica.';
        RETURN;
    END;
    ROLLBACK TRANSACTION;
    THROW 51206, 'No existen las 31 candidatas ni LoteOrigen, pero no hay registro 101 que demuestre que la limpieza fue aplicada. Base vacia, parcial o ya normalizada sin adopcion: revision manual.', 1;
END;

IF @Modo = 'APLICAR' AND OBJECT_ID(N'dbo.SchemaMigrations', N'U') IS NOT NULL
    THROW 51207, 'SchemaMigrations existe antes de normalizar; estado parcial o base ya adoptada. No se normaliza sin revision manual.', 1;
WHILE EXISTS (SELECT 1 FROM @Esperados WHERE 1 = 1)
BEGIN
    SELECT TOP (1) @Tabla = Tabla, @FilasEsperadas = Filas
    FROM @Esperados
    ORDER BY Tabla;

    IF OBJECT_ID(N'dbo.' + @Tabla, N'U') IS NULL
    BEGIN
        SET @Faltantes = @Faltantes + 1;
        PRINT N'FALTA tabla candidata: dbo.' + @Tabla;
    END
    ELSE
    BEGIN
        SET @Existentes = @Existentes + 1;
        SET @Sql = N'SELECT @n = COUNT_BIG(*) FROM dbo.' + QUOTENAME(@Tabla) + N';';
        EXEC sp_executesql @Sql, N'@n bigint OUTPUT', @n = @FilasReales OUTPUT;
        IF @FilasReales <> @FilasEsperadas
        BEGIN
            SET @Msg = N'Conteo inesperado en dbo.' + @Tabla
                + N': esperado ' + CONVERT(nvarchar(30), @FilasEsperadas)
                + N', real ' + CONVERT(nvarchar(30), @FilasReales)
                + N'. No se aplica la limpieza.';
            THROW 51210, @Msg, 1;
        END;
    END;

    DELETE @Esperados WHERE Tabla = @Tabla;
END;

IF @Faltantes > 0
BEGIN
    SET @Msg = N'Faltan ' + CONVERT(nvarchar(10), @Faltantes)
        + N' tablas candidatas. Se requiere el conjunto completo de 31 tablas o ninguna; limpieza parcial abortada.';
    THROW 51211, @Msg, 1;
END;

/* ----------------------------------------------------------------------------
   1.b) Huella deterministica de los datos candidatos y correspondencia con respaldo
   -------------------------------------------------------------------------- */
DECLARE @HTabla sysname, @HCols nvarchar(max), @HOrderBy nvarchar(max), @HSql nvarchar(max);
DECLARE @HJson nvarchar(max), @HFilas bigint, @HHashTabla varbinary(32);
DECLARE @HAcumulado nvarchar(max) = N'';
DECLARE curHuella101 CURSOR LOCAL FAST_FORWARD FOR SELECT Tabla FROM @Candidatas ORDER BY Tabla;
OPEN curHuella101;
FETCH NEXT FROM curHuella101 INTO @HTabla;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @HCols = NULL;
    SET @HOrderBy = NULL;
    SELECT @HCols = STUFF((SELECT N',' + QUOTENAME(c.name) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.' + @HTabla) ORDER BY c.column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N'');
    SELECT @HOrderBy = STUFF((SELECT N',' + CASE WHEN t.name IN (N'xml',N'text',N'ntext',N'image',N'geography',N'geometry',N'hierarchyid') OR c.max_length = -1 THEN N'CONVERT(varbinary(max), ' + QUOTENAME(c.name) + N')' ELSE QUOTENAME(c.name) END FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID(N'dbo.' + @HTabla) ORDER BY c.column_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 1, N'');
    IF @HCols IS NULL OR @HOrderBy IS NULL
        THROW 51212, 'No se pudieron determinar columnas de una tabla candidata para la huella.', 1;
    SET @HSql = N'SELECT @Json = (SELECT ' + @HCols + N' FROM dbo.' + QUOTENAME(@HTabla) + N' ORDER BY ' + @HOrderBy + N' FOR JSON PATH, INCLUDE_NULL_VALUES); SELECT @Filas = COUNT_BIG(*) FROM dbo.' + QUOTENAME(@HTabla) + N';';
    SET @HJson = NULL;
    SET @HFilas = 0;
    EXEC sp_executesql @HSql, N'@Json nvarchar(max) OUTPUT, @Filas bigint OUTPUT', @Json = @HJson OUTPUT, @Filas = @HFilas OUTPUT;
    SET @HHashTabla = HASHBYTES('SHA2_256', ISNULL(@HJson, N''));
    SET @HAcumulado = @HAcumulado + @HTabla + N'|' + CONVERT(nvarchar(20), @HFilas) + N'|' + LOWER(CONVERT(char(64), @HHashTabla, 2)) + NCHAR(10);
    FETCH NEXT FROM curHuella101 INTO @HTabla;
END;
CLOSE curHuella101;
DEALLOCATE curHuella101;
DECLARE @HuellaActual char(64) = LOWER(CONVERT(char(64), HASHBYTES('SHA2_256', @HAcumulado), 2));
IF @Modo = 'APLICAR' AND @HuellaActual <> LOWER(LTRIM(RTRIM(@HuellaDatosCandidatos)))
    THROW 51213, 'La huella de datos candidatos no coincide con @HuellaDatosCandidatos: el respaldo restaurado no corresponde a los datos que se eliminaran.', 1;
/* ----------------------------------------------------------------------------
   2) Prevalidaciones de estructura, dependencias y objetos protegidos
   -------------------------------------------------------------------------- */
SET @Sql = N'SELECT @n = COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0;';
EXEC sp_executesql @Sql, N'@n int OUTPUT', @n = @TablasAntes OUTPUT;
IF @TablasAntes <> @TablasEsperadasAntes
BEGIN
    SET @Msg = N'La base tiene ' + CONVERT(nvarchar(10), @TablasAntes)
        + N' tablas de usuario; se esperaban ' + CONVERT(nvarchar(10), @TablasEsperadasAntes)
        + N' para esta limpieza. Revise el inventario antes de continuar.';
    THROW 51220, @Msg, 1;
END;

IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal', N'U') IS NULL
    THROW 51221, 'Falta la tabla operativa dbo.Vacaciones_LedgerFinal.', 1;
IF OBJECT_ID(N'dbo.Vacaciones_Movimientos', N'U') IS NULL
    THROW 51222, 'Falta la tabla operativa dbo.Vacaciones_Movimientos.', 1;
IF OBJECT_ID(N'dbo.Vacaciones_Cierres', N'U') IS NULL
    THROW 51223, 'Falta la tabla operativa dbo.Vacaciones_Cierres.', 1;
IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Seguimiento', N'U') IS NULL
    THROW 51224, 'Falta la tabla operativa dbo.Vacaciones_Consolidacion_Seguimiento.', 1;
IF OBJECT_ID(N'dbo.Vacaciones_Consolidacion_Evidencia', N'U') IS NULL
    THROW 51225, 'Falta la tabla operativa dbo.Vacaciones_Consolidacion_Evidencia.', 1;
IF OBJECT_ID(N'dbo.Remuneraciones_Historico_Auditoria', N'U') IS NULL
    THROW 51226, 'Falta la tabla de auditoria dbo.Remuneraciones_Historico_Auditoria.', 1;

-- Ninguna FK de una tabla NO candidata puede apuntar a una candidata.
IF EXISTS
(
    SELECT 1
    FROM sys.foreign_keys fk
    JOIN sys.tables referenced ON referenced.object_id = fk.referenced_object_id
    JOIN @Candidatas c ON c.Tabla = referenced.name
    JOIN sys.tables parent ON parent.object_id = fk.parent_object_id
    WHERE NOT EXISTS (SELECT 1 FROM @Candidatas c2 WHERE c2.Tabla = parent.name)
)
    THROW 51227, 'Existe una FK desde una tabla operativa hacia una tabla candidata. Limpieza abortada.', 1;

-- Ningun modulo SQL (vista, SP, funcion, trigger) puede depender de una candidata.
-- Se excluyen CHECK/DEFAULT/FK propias de las mismas tablas candidatas.
IF EXISTS
(
    SELECT 1
    FROM sys.sql_expression_dependencies d
    JOIN sys.objects o ON o.object_id = d.referencing_id
    JOIN sys.tables referenced ON referenced.object_id = d.referenced_id
    JOIN @Candidatas c ON c.Tabla = referenced.name
    WHERE o.type IN ('V', 'P', 'FN', 'IF', 'TF', 'TR')
)
    THROW 51228, 'Existe un objeto SQL programable que depende de una tabla candidata. Limpieza abortada.', 1;

-- LoteOrigen solo puede eliminarse si no tiene dependencias de esquema.
IF COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NOT NULL
BEGIN
    DECLARE @LoteOrigenColumnId int = COLUMNPROPERTY(OBJECT_ID(N'dbo.Vacaciones_LedgerFinal'), N'LoteOrigen', 'ColumnId');
    IF EXISTS
    (
        SELECT 1
        FROM sys.index_columns ic
        WHERE ic.object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND ic.column_id = @LoteOrigenColumnId
    )
        THROW 51229, 'La columna LoteOrigen participa en un indice. No se elimina.', 1;
    IF EXISTS
    (
        SELECT 1
        FROM sys.default_constraints dc
        WHERE dc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND dc.parent_column_id = @LoteOrigenColumnId
    )
        THROW 51230, 'La columna LoteOrigen tiene un default constraint. No se elimina.', 1;
    IF EXISTS
    (
        SELECT 1
        FROM sys.check_constraints cc
        WHERE cc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND cc.definition LIKE N'%LoteOrigen%'
    )
        THROW 51231, 'La columna LoteOrigen participa en un CHECK. No se elimina.', 1;
    IF EXISTS
    (
        SELECT 1
        FROM sys.foreign_key_columns fkc
        WHERE fkc.parent_object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND fkc.parent_column_id = @LoteOrigenColumnId
    )
        THROW 51232, 'La columna LoteOrigen participa en una FK. No se elimina.', 1;
    IF EXISTS
    (
        SELECT 1
        FROM sys.computed_columns col
        WHERE col.object_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND col.definition LIKE N'%LoteOrigen%'
    )
        THROW 51233, 'La columna LoteOrigen participa en una columna calculada. No se elimina.', 1;
    IF EXISTS
    (
        SELECT 1
        FROM sys.sql_expression_dependencies d
        WHERE d.referenced_id = OBJECT_ID(N'dbo.Vacaciones_LedgerFinal')
          AND d.referenced_minor_id = @LoteOrigenColumnId
    )
        THROW 51234, 'Un objeto SQL depende de LoteOrigen. No se elimina.', 1;
END;

/* ----------------------------------------------------------------------------
   3) Linea base de tablas protegidas: se compara exactamente antes/despues
   -------------------------------------------------------------------------- */
DECLARE @Base TABLE (Metrica varchar(80) PRIMARY KEY, Valor decimal(38,4) NOT NULL);
INSERT @Base (Metrica, Valor)
SELECT 'Mov_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos
UNION ALL SELECT 'Mov_Vigentes', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Vigente'
UNION ALL SELECT 'Mov_Anulados', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Anulado'
UNION ALL SELECT 'Mov_DiasVigentes', ISNULL(SUM(CONVERT(decimal(38,4), Dias)), 0) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Vigente'
UNION ALL SELECT 'Mov_DiasAnulados', ISNULL(SUM(CONVERT(decimal(38,4), Dias)), 0) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Anulado'
UNION ALL SELECT 'Mov_ConPostingKey', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE PostingKey IS NOT NULL
UNION ALL SELECT 'Ledger_Total', COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal
UNION ALL SELECT 'Ledger_Vigentes', COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Empleados', COUNT(DISTINCT EmployeeID) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Saldo', ISNULL(SUM(CONVERT(decimal(38,4), SaldoPendiente)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Ganadas', ISNULL(SUM(CONVERT(decimal(38,4), Ganadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Tomadas', ISNULL(SUM(CONVERT(decimal(38,4), Tomadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Compensadas', ISNULL(SUM(CONVERT(decimal(38,4), Compensadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Adelantadas', ISNULL(SUM(CONVERT(decimal(38,4), Adelantadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Vencidas', ISNULL(SUM(CONVERT(decimal(38,4), Vencidas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Truncas', ISNULL(SUM(CONVERT(decimal(38,4), Truncas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Acumuladas', ISNULL(SUM(CONVERT(decimal(38,4), Acumuladas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Reservas', ISNULL(SUM(CONVERT(decimal(38,4), ReservasAprobadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_Suspense', ISNULL(SUM(CONVERT(decimal(38,4), Suspense)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
UNION ALL SELECT 'Ledger_DuplicadosVigentes', COUNT_BIG(*) FROM (SELECT EmployeeID, Periodo, Tipo FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1 GROUP BY EmployeeID, Periodo, Tipo HAVING COUNT_BIG(*) > 1) d
UNION ALL SELECT 'Solicitudes_Total', COUNT_BIG(*) FROM dbo.Solicitudes_Vacaciones
UNION ALL SELECT 'Solicitudes_WorkingDays', ISNULL(SUM(CONVERT(decimal(38,4), WorkingDays)), 0) FROM dbo.Solicitudes_Vacaciones
UNION ALL SELECT 'Planificacion_Total', COUNT_BIG(*) FROM dbo.Planificacion_Vacaciones
UNION ALL SELECT 'Planificacion_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasPropuestos)), 0) FROM dbo.Planificacion_Vacaciones
UNION ALL SELECT 'Acuerdos_Total', COUNT_BIG(*) FROM dbo.Acuerdos_Compra
UNION ALL SELECT 'Acuerdos_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasComprados)), 0) FROM dbo.Acuerdos_Compra
UNION ALL SELECT 'Convenios_Total', COUNT_BIG(*) FROM dbo.Convenios_Acumulacion
UNION ALL SELECT 'Convenios_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasAcumulados)), 0) FROM dbo.Convenios_Acumulacion
UNION ALL SELECT 'ApiBuk_Total', COUNT_BIG(*) FROM dbo.Vacaciones_ApiBuk
UNION ALL SELECT 'ApiBuk_Dias', ISNULL(SUM(CONVERT(decimal(38,4), EarnedDays)), 0) FROM dbo.Vacaciones_ApiBuk
UNION ALL SELECT 'Cierres_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Cierres
UNION ALL SELECT 'ConsolidacionSeguimiento_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Consolidacion_Seguimiento
UNION ALL SELECT 'ConsolidacionEvidencia_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Consolidacion_Evidencia
UNION ALL SELECT 'FraccionamientoPolitica_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Fraccionamiento_Politica
UNION ALL SELECT 'FraccionamientoAtribucion_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Fraccionamiento_Atribucion
UNION ALL SELECT 'RemuneracionesAuditoria_Total', COUNT_BIG(*) FROM dbo.Remuneraciones_Historico_Auditoria;

IF @Modo = 'DIAGNOSTICO'
BEGIN
    SELECT @Tabla = Tabla FROM @Esperados; -- tabla vacia tras la validacion
    PRINT N'DIAGNOSTICO OK: 31 tablas candidatas existen con los conteos esperados; 0 dependencias externas; LoteOrigen sin dependencias de esquema.';
    SELECT
        (SELECT COUNT(*) FROM @Candidatas) AS TablasCandidatas,
        @TablasAntes AS TablasUsuarioAntes,
        (SELECT Valor FROM @Base WHERE Metrica = 'Ledger_Total') AS LedgerFinalTotal,
        (SELECT Valor FROM @Base WHERE Metrica = 'Ledger_Empleados') AS LedgerFinalEmpleados,
        (SELECT Valor FROM @Base WHERE Metrica = 'Ledger_Saldo') AS LedgerFinalSaldo,
        (SELECT Valor FROM @Base WHERE Metrica = 'Mov_Total') AS MovimientosTotal,
        CASE WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NULL THEN 0 ELSE 1 END AS LoteOrigenPresente,
        @HuellaActual AS HuellaDatosCandidatos;
    ROLLBACK TRANSACTION;
    RETURN;
END;

/* ----------------------------------------------------------------------------
   4) APLICAR: transaccion unica, bloqueo de mantenimiento, DROP ordenado y
      postvalidacion antes de COMMIT.
   -------------------------------------------------------------------------- */


    /* 4.1 Historicos y backups: sin FK entre ellos. */
    DECLARE @DropPrimero TABLE (Orden int IDENTITY(1,1) PRIMARY KEY, Tabla sysname NOT NULL);
    INSERT @DropPrimero (Tabla) VALUES
        (N'Vacaciones_Apertura_Reemplazos_Historico'),
        (N'Vacaciones_LedgerFinal_Historico'),
        (N'Backup_Corte20261214_Acuerdos_Compra'),
        (N'Backup_Corte20261214_Acuerdos_Compra_Temp'),
        (N'Backup_Corte20261214_Convenios_Acumulacion'),
        (N'Backup_Corte20261214_Convenios_Acumulacion_Temp'),
        (N'Backup_Corte20261214_Manifest'),
        (N'Backup_Corte20261214_Planificacion_Vacaciones'),
        (N'Backup_Corte20261214_Remapeo_Lotes'),
        (N'Backup_Corte20261214_Solicitud_Asignaciones'),
        (N'Backup_Corte20261214_Solicitud_Asignaciones_Temp'),
        (N'Backup_Corte20261214_Solicitudes_Vacaciones'),
        (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos'),
        (N'Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico'),
        (N'Backup_Corte20261214_Vacaciones_ApiBuk'),
        (N'Backup_Corte20261214_Vacaciones_Cierres'),
        (N'Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia'),
        (N'Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento'),
        (N'Backup_Corte20261214_Vacaciones_Definitions'),
        (N'Backup_Corte20261214_Vacaciones_LedgerFinal'),
        (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Historico'),
        (N'Backup_Corte20261214_Vacaciones_LedgerFinal_Temp'),
        (N'Backup_Corte20261214_Vacaciones_Movimientos'),
        (N'Backup_Corte20261214_Vacaciones_Movimientos_Temp');

    WHILE EXISTS (SELECT 1 FROM @DropPrimero)
    BEGIN
        SELECT TOP (1) @Tabla = Tabla FROM @DropPrimero ORDER BY Orden;
        SET @Sql = N'DROP TABLE dbo.' + QUOTENAME(@Tabla) + N';';
        EXEC sp_executesql @Sql;
        DELETE @DropPrimero WHERE Tabla = @Tabla;
    END;

    /* 4.2 Tablas hijas de Remapeo_Lotes y luego Remapeo_Lotes. */
    DECLARE @DropTemp TABLE (Orden int IDENTITY(1,1) PRIMARY KEY, Tabla sysname NOT NULL);
    INSERT @DropTemp (Tabla) VALUES
        (N'Acuerdos_Compra_Temp'),
        (N'Convenios_Acumulacion_Temp'),
        (N'Solicitud_Asignaciones_Temp'),
        (N'Vacaciones_LedgerFinal_Temp'),
        (N'Vacaciones_Movimientos_Temp'),
        (N'Remapeo_Lotes'),
        (N'Vacaciones_Apertura_Reemplazos');
    WHILE EXISTS (SELECT 1 FROM @DropTemp)
    BEGIN
        SELECT TOP (1) @Tabla = Tabla FROM @DropTemp ORDER BY Orden;
        SET @Sql = N'DROP TABLE dbo.' + QUOTENAME(@Tabla) + N';';
        EXEC sp_executesql @Sql;
        DELETE @DropTemp WHERE Tabla = @Tabla;
    END;

    /* 4.3 Columna obsoleta LoteOrigen (solo LedgerFinal operativo). */
    IF COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NOT NULL
        EXEC sp_executesql N'ALTER TABLE dbo.Vacaciones_LedgerFinal DROP COLUMN LoteOrigen;';

    /* 4.4 Postvalidacion dentro de la misma transaccion. */
    IF EXISTS (SELECT 1 FROM sys.tables t JOIN @Candidatas c ON c.Tabla = t.name)
        THROW 51241, 'Postvalidacion fallida: aun existen tablas candidatas.', 1;
    IF COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NOT NULL
        THROW 51242, 'Postvalidacion fallida: LoteOrigen sigue existiendo.', 1;

    SET @Sql = N'SELECT @n = COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0;';
    EXEC sp_executesql @Sql, N'@n int OUTPUT', @n = @TablasDespues OUTPUT;
    IF @TablasDespues <> @TablasEsperadasDespues
    BEGIN
        SET @Msg = N'Postvalidacion fallida: la base quedo con ' + CONVERT(nvarchar(10), @TablasDespues)
            + N' tablas de usuario; se esperaban ' + CONVERT(nvarchar(10), @TablasEsperadasDespues) + N'.';
        THROW 51243, @Msg, 1;
    END;

    DECLARE @Despues TABLE (Metrica varchar(80) PRIMARY KEY, Valor decimal(38,4) NOT NULL);
    INSERT @Despues (Metrica, Valor)
    SELECT 'Mov_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos
    UNION ALL SELECT 'Mov_Vigentes', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Vigente'
    UNION ALL SELECT 'Mov_Anulados', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Anulado'
    UNION ALL SELECT 'Mov_DiasVigentes', ISNULL(SUM(CONVERT(decimal(38,4), Dias)), 0) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Vigente'
    UNION ALL SELECT 'Mov_DiasAnulados', ISNULL(SUM(CONVERT(decimal(38,4), Dias)), 0) FROM dbo.Vacaciones_Movimientos WHERE Estado = 'Anulado'
    UNION ALL SELECT 'Mov_ConPostingKey', COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WHERE PostingKey IS NOT NULL
    UNION ALL SELECT 'Ledger_Total', COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal
    UNION ALL SELECT 'Ledger_Vigentes', COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Empleados', COUNT(DISTINCT EmployeeID) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Saldo', ISNULL(SUM(CONVERT(decimal(38,4), SaldoPendiente)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Ganadas', ISNULL(SUM(CONVERT(decimal(38,4), Ganadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Tomadas', ISNULL(SUM(CONVERT(decimal(38,4), Tomadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Compensadas', ISNULL(SUM(CONVERT(decimal(38,4), Compensadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Adelantadas', ISNULL(SUM(CONVERT(decimal(38,4), Adelantadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Vencidas', ISNULL(SUM(CONVERT(decimal(38,4), Vencidas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Truncas', ISNULL(SUM(CONVERT(decimal(38,4), Truncas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Acumuladas', ISNULL(SUM(CONVERT(decimal(38,4), Acumuladas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Reservas', ISNULL(SUM(CONVERT(decimal(38,4), ReservasAprobadas)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_Suspense', ISNULL(SUM(CONVERT(decimal(38,4), Suspense)), 0) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1
    UNION ALL SELECT 'Ledger_DuplicadosVigentes', COUNT_BIG(*) FROM (SELECT EmployeeID, Periodo, Tipo FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1 GROUP BY EmployeeID, Periodo, Tipo HAVING COUNT_BIG(*) > 1) d
    UNION ALL SELECT 'Solicitudes_Total', COUNT_BIG(*) FROM dbo.Solicitudes_Vacaciones
    UNION ALL SELECT 'Solicitudes_WorkingDays', ISNULL(SUM(CONVERT(decimal(38,4), WorkingDays)), 0) FROM dbo.Solicitudes_Vacaciones
    UNION ALL SELECT 'Planificacion_Total', COUNT_BIG(*) FROM dbo.Planificacion_Vacaciones
    UNION ALL SELECT 'Planificacion_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasPropuestos)), 0) FROM dbo.Planificacion_Vacaciones
    UNION ALL SELECT 'Acuerdos_Total', COUNT_BIG(*) FROM dbo.Acuerdos_Compra
    UNION ALL SELECT 'Acuerdos_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasComprados)), 0) FROM dbo.Acuerdos_Compra
    UNION ALL SELECT 'Convenios_Total', COUNT_BIG(*) FROM dbo.Convenios_Acumulacion
    UNION ALL SELECT 'Convenios_Dias', ISNULL(SUM(CONVERT(decimal(38,4), DiasAcumulados)), 0) FROM dbo.Convenios_Acumulacion
    UNION ALL SELECT 'ApiBuk_Total', COUNT_BIG(*) FROM dbo.Vacaciones_ApiBuk
    UNION ALL SELECT 'ApiBuk_Dias', ISNULL(SUM(CONVERT(decimal(38,4), EarnedDays)), 0) FROM dbo.Vacaciones_ApiBuk
    UNION ALL SELECT 'Cierres_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Cierres
    UNION ALL SELECT 'ConsolidacionSeguimiento_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Consolidacion_Seguimiento
    UNION ALL SELECT 'ConsolidacionEvidencia_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Consolidacion_Evidencia
    UNION ALL SELECT 'FraccionamientoPolitica_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Fraccionamiento_Politica
    UNION ALL SELECT 'FraccionamientoAtribucion_Total', COUNT_BIG(*) FROM dbo.Vacaciones_Fraccionamiento_Atribucion
    UNION ALL SELECT 'RemuneracionesAuditoria_Total', COUNT_BIG(*) FROM dbo.Remuneraciones_Historico_Auditoria;

    IF EXISTS (SELECT Metrica, Valor FROM @Base EXCEPT SELECT Metrica, Valor FROM @Despues)
       OR EXISTS (SELECT Metrica, Valor FROM @Despues EXCEPT SELECT Metrica, Valor FROM @Base)
        THROW 51244, 'Postvalidacion fallida: cambio la linea base de tablas operativas protegidas.', 1;

    COMMIT TRANSACTION;

    PRINT N'APLICAR OK: 31 tablas candidatas eliminadas y LoteOrigen retirado. La base operativa quedo con 70 tablas de usuario.';
    PRINT N'Respaldo externo verificado: ' + @RutaRespaldoExterno;
    PRINT N'Hash respaldo: ' + @HashRespaldoExterno;
    SELECT
        @TablasAntes AS TablasUsuarioAntes,
        @TablasDespues AS TablasUsuarioDespues,
        (SELECT Valor FROM @Despues WHERE Metrica = 'Ledger_Total') AS LedgerFinalTotal,
        (SELECT Valor FROM @Despues WHERE Metrica = 'Ledger_Empleados') AS LedgerFinalEmpleados,
        (SELECT Valor FROM @Despues WHERE Metrica = 'Ledger_Saldo') AS LedgerFinalSaldo,
        (SELECT Valor FROM @Despues WHERE Metrica = 'Mov_Total') AS MovimientosTotal,
        CASE WHEN COL_LENGTH(N'dbo.Vacaciones_LedgerFinal', N'LoteOrigen') IS NULL THEN 0 ELSE 1 END AS LoteOrigenPresente;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
