/*
  Verificación manual previa y posterior a la migración 90.
  Ejecutar primero con @Phase='ANTES' y guardar resultados; repetir luego con 'DESPUES'.
  Las mediciones convierten a decimal(38,4), para comparar valores numéricos y no JSON
  cuya serialización puede representar 29.58 como 29.5800 tras cambiar la escala.
  FingerprintCanonicoSha256 resume en orden determinista y conservando duplicados
  todos los valores canónicos de cada columna objetivo. Comparar ANTES/DESPUES detecta
  cambios aunque conteo, suma, mínimo y máximo coincidan.
  Solo lee el esquema y los datos; no modifica tablas permanentes.
*/
SET NOCOUNT ON;
DECLARE @Phase varchar(10) = 'ANTES'; -- cambiar a 'DESPUES' para la segunda ejecución

DECLARE @Targets TABLE (SchemaName sysname, TableName sysname, ColumnName sysname);
INSERT @Targets VALUES
('dbo','Vacaciones_ApiBuk','EarnedDays'),
('dbo','Vacaciones_Movimientos','Dias'),('dbo','Vacaciones_Movimientos_Temp','Dias'),
('dbo','Vacaciones_LedgerFinal','Ganadas'),('dbo','Vacaciones_LedgerFinal','Tomadas'),
('dbo','Vacaciones_LedgerFinal','Compensadas'),('dbo','Vacaciones_LedgerFinal','Adelantadas'),
('dbo','Vacaciones_LedgerFinal','Vencidas'),('dbo','Vacaciones_LedgerFinal','Truncas'),
('dbo','Vacaciones_LedgerFinal','Acumuladas'),('dbo','Vacaciones_LedgerFinal','SaldoPendiente'),
('dbo','Vacaciones_LedgerFinal','ReservasAprobadas'),('dbo','Vacaciones_LedgerFinal','Suspense'),
('dbo','Vacaciones_LedgerFinal_Historico','Ganadas'),('dbo','Vacaciones_LedgerFinal_Historico','Tomadas'),
('dbo','Vacaciones_LedgerFinal_Historico','Compensadas'),('dbo','Vacaciones_LedgerFinal_Historico','Adelantadas'),
('dbo','Vacaciones_LedgerFinal_Historico','Vencidas'),('dbo','Vacaciones_LedgerFinal_Historico','Truncas'),
('dbo','Vacaciones_LedgerFinal_Historico','Acumuladas'),('dbo','Vacaciones_LedgerFinal_Historico','SaldoPendiente'),
('dbo','Vacaciones_LedgerFinal_Historico','ReservasAprobadas'),('dbo','Vacaciones_LedgerFinal_Historico','Suspense'),
('dbo','Vacaciones_LedgerFinal_Temp','Ganadas'),('dbo','Vacaciones_LedgerFinal_Temp','Tomadas'),
('dbo','Vacaciones_LedgerFinal_Temp','Compensadas'),('dbo','Vacaciones_LedgerFinal_Temp','Adelantadas'),
('dbo','Vacaciones_LedgerFinal_Temp','Vencidas'),('dbo','Vacaciones_LedgerFinal_Temp','Truncas'),
('dbo','Vacaciones_LedgerFinal_Temp','Acumuladas'),('dbo','Vacaciones_LedgerFinal_Temp','SaldoPendiente'),
('dbo','Vacaciones_LedgerFinal_Temp','ReservasAprobadas'),('dbo','Vacaciones_LedgerFinal_Temp','Suspense'),
('dbo','Vacaciones_Cierres','DiasDevengados'),('dbo','Vacaciones_Cierres','DiasGozados'),
('dbo','Vacaciones_Cierres','DerechosReconocidos'),('dbo','Vacaciones_Cierres','DiasCompensados'),
('dbo','Vacaciones_Cierres','SaldoCierre'),
('dbo','Solicitud_Asignaciones','Dias'),('dbo','Solicitud_Asignaciones_Temp','Dias'),
('dbo','Planificacion_Vacaciones','DiasPropuestos'),('dbo','Planificacion_Envios_Detalle','Dias'),
('dbo','Acuerdos_Compra','DiasComprados'),('dbo','Convenios_Acumulacion','DiasAcumulados'),
('dbo','Empleados','DiasVacacionesAnuales'),('dbo','Empleados','SaldoActualBuk'),
('dbo','Empleados','SaldoLegalesBuk'),('dbo','Empleados','SaldoLegalesVencidasBuk'),
('dbo','Vacaciones_Alertas','DiasRiesgoTotal'),('dbo','Vacaciones_Alertas','DiasPlanificados'),
('dbo','Vacaciones_Alertas','DiasEjecutados'),('dbo','Vacaciones_Alertas','DiasDevengoTotal'),
('dbo','Vacaciones_Alertas_Detalle','DiasRiesgo'),('dbo','Vacaciones_Alertas_Detalle','DiasDevengo'),
('dbo','Vacaciones_Alertas_Detalle','DiasPlanificados'),('dbo','Vacaciones_Alertas_Detalle','DiasEjecutados');

SELECT @Phase AS Fase, s.name AS Esquema, tb.name AS Tabla, c.name AS Columna,
       ty.name AS Tipo, c.precision AS PrecisionActual, c.scale AS EscalaActual,
       c.is_nullable AS EsNullable, dc.name AS DefaultConstraint, dc.definition AS DefaultDefinition,
       COUNT_BIG(*) OVER (PARTITION BY @Phase) AS ColumnasEnResultado
FROM @Targets t
LEFT JOIN sys.schemas s ON s.name = t.SchemaName
LEFT JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
LEFT JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
LEFT JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
ORDER BY t.TableName, t.ColumnName;

CREATE TABLE #Measure
(
    Fase varchar(10) NOT NULL, Tabla sysname NOT NULL, Columna sysname NOT NULL,
    Filas bigint NOT NULL, ValoresNoNulos bigint NOT NULL,
    Suma decimal(38,4) NULL, Minimo decimal(38,4) NULL, Maximo decimal(38,4) NULL,
    FingerprintCanonicoSha256 varchar(64) NOT NULL
);

DECLARE @Schema sysname, @Table sysname, @Column sysname, @Sql nvarchar(max);
DECLARE c_measure CURSOR LOCAL FAST_FORWARD FOR
    SELECT SchemaName, TableName, ColumnName FROM @Targets ORDER BY TableName, ColumnName;
OPEN c_measure;
FETCH NEXT FROM c_measure INTO @Schema, @Table, @Column;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @Sql = N';WITH CanonicalValues AS
        (SELECT CASE WHEN ' + QUOTENAME(@Column) + N' IS NULL THEN N''<NULL>''
                     ELSE CONVERT(nvarchar(80), CONVERT(decimal(38,4), ' + QUOTENAME(@Column) + N')) END AS NumericValue
         FROM ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table) + N'),
        Fingerprint AS
        (SELECT HASHBYTES(''SHA2_256'', CONVERT(varbinary(max), COALESCE(
             (SELECT NumericValue + NCHAR(10) FROM CanonicalValues ORDER BY NumericValue
              FOR XML PATH(''''), TYPE).value(''.'', ''nvarchar(max)''), N''''))) AS Digest)
        INSERT #Measure
        SELECT @p, N''' + REPLACE(@Table,'''','''''') + N''', N'''
        + REPLACE(@Column,'''','''''') + N''', COUNT_BIG(*), COUNT_BIG(' + QUOTENAME(@Column)
        + N'), SUM(CONVERT(decimal(38,4),' + QUOTENAME(@Column) + N')),'
        + N'MIN(CONVERT(decimal(38,4),' + QUOTENAME(@Column) + N')),'
        + N'MAX(CONVERT(decimal(38,4),' + QUOTENAME(@Column) + N')),'
        + N'CONVERT(varchar(64), (SELECT Digest FROM Fingerprint), 2) '
        + N'FROM ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
        + N' CROSS JOIN Fingerprint;';
    EXEC sys.sp_executesql @Sql, N'@p varchar(10)', @p = @Phase;
    FETCH NEXT FROM c_measure INTO @Schema, @Table, @Column;
END;
CLOSE c_measure;
DEALLOCATE c_measure;
SELECT * FROM #Measure ORDER BY Tabla, Columna;

/* Dependencias: defaults, CHECKs, índices/estadísticas, FK, triggers y módulos SQL. */
SELECT @Phase AS Fase, s.name AS Esquema, tb.name AS Tabla, c.name AS Columna,
       cc.name AS CheckName, cc.definition, cc.is_disabled, cc.is_not_trusted, cc.is_not_for_replication
FROM @Targets t
JOIN sys.schemas s ON s.name = t.SchemaName
JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
JOIN sys.check_constraints cc ON cc.parent_object_id = tb.object_id
WHERE REPLACE(REPLACE(cc.definition,N'[',N''),N']',N'') LIKE
      N'%[^A-Za-z0-9_]' + t.ColumnName + N'[^A-Za-z0-9_]%' 
ORDER BY tb.name, cc.name;

SELECT @Phase AS Fase, s.name AS Esquema, tb.name AS Tabla, c.name AS Columna,
       i.name AS IndexName, i.type_desc, ic.key_ordinal, ic.is_included_column
FROM @Targets t
JOIN sys.schemas s ON s.name=t.SchemaName
JOIN sys.tables tb ON tb.schema_id=s.schema_id AND tb.name=t.TableName
JOIN sys.columns c ON c.object_id=tb.object_id AND c.name=t.ColumnName
JOIN sys.index_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id
ORDER BY tb.name,c.name,i.name;

SELECT @Phase AS Fase, s.name AS Esquema, tb.name AS Tabla, c.name AS Columna,
       st.name AS StatisticsName, st.auto_created, st.user_created, st.no_recompute
FROM @Targets t
JOIN sys.schemas s ON s.name=t.SchemaName
JOIN sys.tables tb ON tb.schema_id=s.schema_id AND tb.name=t.TableName
JOIN sys.columns c ON c.object_id=tb.object_id AND c.name=t.ColumnName
JOIN sys.stats_columns sc ON sc.object_id=c.object_id AND sc.column_id=c.column_id
JOIN sys.stats st ON st.object_id=sc.object_id AND st.stats_id=sc.stats_id
ORDER BY tb.name,c.name,st.name;

SELECT @Phase AS Fase, OBJECT_SCHEMA_NAME(d.referencing_id) AS EsquemaDependiente,
       OBJECT_NAME(d.referencing_id) AS ObjetoDependiente, d.referenced_minor_id,
       sm.is_schema_bound, sm.definition
FROM sys.sql_expression_dependencies d
JOIN sys.sql_modules sm ON sm.object_id=d.referencing_id
JOIN @Targets t ON d.referenced_id=OBJECT_ID(QUOTENAME(t.SchemaName)+N'.'+QUOTENAME(t.TableName))
JOIN sys.columns c ON c.object_id=d.referenced_id AND c.column_id=d.referenced_minor_id
    AND c.name=t.ColumnName
ORDER BY EsquemaDependiente,ObjetoDependiente;

SELECT @Phase AS Fase, OBJECT_SCHEMA_NAME(tr.object_id) AS Esquema,
       tr.name AS TriggerName, OBJECT_NAME(d.referenced_id) AS TablaReferenciada,
       c.name AS ColumnaReferenciada, sm.definition
FROM sys.triggers tr
JOIN sys.sql_modules sm ON sm.object_id=tr.object_id
JOIN sys.sql_expression_dependencies d ON d.referencing_id=tr.object_id
JOIN @Targets t ON d.referenced_id=OBJECT_ID(QUOTENAME(t.SchemaName)+N'.'+QUOTENAME(t.TableName))
JOIN sys.columns c ON c.object_id=d.referenced_id AND c.column_id=d.referenced_minor_id
    AND c.name=t.ColumnName
ORDER BY Esquema,TriggerName;

SELECT @Phase AS Fase, s.name AS Esquema, tb.name AS Tabla,
       computed.name AS ComputedColumn, computed.definition
FROM sys.computed_columns computed
JOIN sys.tables tb ON tb.object_id=computed.object_id
JOIN sys.schemas s ON s.schema_id=tb.schema_id
JOIN @Targets t ON t.SchemaName=s.name AND t.TableName=tb.name
WHERE REPLACE(REPLACE(computed.definition,N'[',N''),N']',N'') LIKE
      N'%[^A-Za-z0-9_]' + t.ColumnName + N'[^A-Za-z0-9_]%' 
ORDER BY tb.name,computed.name;

/* TVPs / parámetros DECIMAL que no se deducen de una columna base. Revisar si usan valores vacacionales. */
SELECT @Phase AS Fase, SCHEMA_NAME(tt.schema_id) AS Esquema, tt.name AS TipoTabla,
       col.name AS Columna, ty.name AS Tipo, col.precision, col.scale
FROM sys.table_types tt
JOIN sys.columns col ON col.object_id=tt.type_table_object_id
JOIN sys.types ty ON ty.user_type_id=col.user_type_id
WHERE ty.name IN (N'decimal',N'numeric')
ORDER BY Esquema,TipoTabla,col.column_id;

SELECT @Phase AS Fase, OBJECT_SCHEMA_NAME(p.object_id) AS Esquema,
       OBJECT_NAME(p.object_id) AS Procedimiento, p.name AS Parametro,
       ty.name AS Tipo, p.precision, p.scale
FROM sys.parameters p
JOIN sys.types ty ON ty.user_type_id=p.user_type_id
WHERE ty.name IN (N'decimal',N'numeric') AND p.is_output IN (0,1)
ORDER BY Esquema,Procedimiento,p.parameter_id;
