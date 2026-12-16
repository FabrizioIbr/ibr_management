/*
    Migración 90 - Precisión decimal de la cadena vacacional.
    Amplía exclusivamente 56 columnas de días a DECIMAL(12,4). No ejecuta UPDATE,
    no elimina filas y preserva la nulabilidad, defaults y CHECK constraints.

    Requiere SQL Server / Azure SQL. Transaccional e idempotente.
    La migración aborta si faltan columnas, los tipos no son decimales, el valor no cabe,
    o detecta índices/estadísticas manuales/vistas enlazadas al esquema que requieran
    revisión. Las comprobaciones manuales están en db/queries/ledger-vacacional/05_...
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Targets TABLE
    (
        SchemaName sysname NOT NULL,
        TableName sysname NOT NULL,
        ColumnName sysname NOT NULL,
        PRIMARY KEY (SchemaName, TableName, ColumnName)
    );

    INSERT @Targets (SchemaName, TableName, ColumnName) VALUES
    (N'dbo',N'Vacaciones_ApiBuk',N'EarnedDays'),
    (N'dbo',N'Vacaciones_Movimientos',N'Dias'),
    (N'dbo',N'Vacaciones_Movimientos_Temp',N'Dias'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Ganadas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Tomadas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Compensadas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Adelantadas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Vencidas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Truncas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Acumuladas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'SaldoPendiente'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'ReservasAprobadas'),
    (N'dbo',N'Vacaciones_LedgerFinal',N'Suspense'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Ganadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Tomadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Compensadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Adelantadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Vencidas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Truncas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Acumuladas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'SaldoPendiente'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'ReservasAprobadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Historico',N'Suspense'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Ganadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Tomadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Compensadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Adelantadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Vencidas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Truncas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Acumuladas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'SaldoPendiente'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'ReservasAprobadas'),
    (N'dbo',N'Vacaciones_LedgerFinal_Temp',N'Suspense'),
    (N'dbo',N'Vacaciones_Cierres',N'DiasDevengados'),
    (N'dbo',N'Vacaciones_Cierres',N'DiasGozados'),
    (N'dbo',N'Vacaciones_Cierres',N'DerechosReconocidos'),
    (N'dbo',N'Vacaciones_Cierres',N'DiasCompensados'),
    (N'dbo',N'Vacaciones_Cierres',N'SaldoCierre'),
    (N'dbo',N'Solicitud_Asignaciones',N'Dias'),
    (N'dbo',N'Solicitud_Asignaciones_Temp',N'Dias'),
    (N'dbo',N'Planificacion_Vacaciones',N'DiasPropuestos'),
    (N'dbo',N'Planificacion_Envios_Detalle',N'Dias'),
    (N'dbo',N'Acuerdos_Compra',N'DiasComprados'),
    (N'dbo',N'Convenios_Acumulacion',N'DiasAcumulados'),
    (N'dbo',N'Empleados',N'DiasVacacionesAnuales'),
    (N'dbo',N'Empleados',N'SaldoActualBuk'),
    (N'dbo',N'Empleados',N'SaldoLegalesBuk'),
    (N'dbo',N'Empleados',N'SaldoLegalesVencidasBuk'),
    (N'dbo',N'Vacaciones_Alertas',N'DiasRiesgoTotal'),
    (N'dbo',N'Vacaciones_Alertas',N'DiasPlanificados'),
    (N'dbo',N'Vacaciones_Alertas',N'DiasEjecutados'),
    (N'dbo',N'Vacaciones_Alertas',N'DiasDevengoTotal'),
    (N'dbo',N'Vacaciones_Alertas_Detalle',N'DiasRiesgo'),
    (N'dbo',N'Vacaciones_Alertas_Detalle',N'DiasDevengo'),
    (N'dbo',N'Vacaciones_Alertas_Detalle',N'DiasPlanificados'),
    (N'dbo',N'Vacaciones_Alertas_Detalle',N'DiasEjecutados');

    IF (SELECT COUNT(*) FROM @Targets) <> 56
        THROW 51900, 'El inventario de migración no contiene exactamente las 56 columnas autorizadas.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        LEFT JOIN sys.schemas s ON s.name = t.SchemaName
        LEFT JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        LEFT JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        WHERE c.column_id IS NULL
    )
        THROW 51901, 'Falta una tabla o columna del inventario autorizado; no se alteró el esquema.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        WHERE ty.name NOT IN (N'decimal', N'numeric') OR c.scale > 4 OR c.precision > 12
    )
        THROW 51902, 'Hay una columna fuera del origen decimal esperado o con precisión mayor al destino; revise antes de continuar.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.index_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
    )
        THROW 51903, 'Una columna objetivo participa en un índice; revise y prepare su preservación antes de alterar.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.foreign_key_columns fkc
          ON (fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id)
          OR (fkc.referenced_object_id = c.object_id AND fkc.referenced_column_id = c.column_id)
    )
        THROW 51908, 'Una columna objetivo participa en una FK; revise y prepare su preservación antes de alterar.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.stats_columns sc ON sc.object_id = c.object_id AND sc.column_id = c.column_id
        JOIN sys.stats st ON st.object_id = sc.object_id AND st.stats_id = sc.stats_id
        WHERE st.user_created = 1
    )
        THROW 51904, 'Hay estadísticas manuales sobre columnas objetivo; revise y presérvelas antes de alterar.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.sql_expression_dependencies d
          ON d.referenced_id = c.object_id AND d.referenced_minor_id = c.column_id
        JOIN sys.objects o ON o.object_id = d.referencing_id
        JOIN sys.sql_modules m ON m.object_id = o.object_id
        WHERE m.is_schema_bound = 1
    )
        THROW 51905, 'Hay una dependencia enlazada al esquema sobre una columna objetivo; revise antes de alterar.', 1;

    IF EXISTS
    (
        SELECT 1
        FROM @Targets t
        JOIN sys.schemas s ON s.name=t.SchemaName
        JOIN sys.tables tb ON tb.schema_id=s.schema_id AND tb.name=t.TableName
        JOIN sys.computed_columns computed ON computed.object_id=tb.object_id
        WHERE REPLACE(REPLACE(computed.definition,N'[',N''),N']',N'') LIKE
              N'%[^A-Za-z0-9_]' + t.ColumnName + N'[^A-Za-z0-9_]%' 
    )
        THROW 51909, 'Una columna calculada depende de una columna objetivo; revise antes de alterar.', 1;

    /* SQL decimal(12,4) acepta todos los valores decimales actuales del alcance sin redondeo.
       Esta comprobación detecta cualquier valor fuera de rango antes del ALTER COLUMN. */
    DECLARE @Schema sysname, @Table sysname, @Column sysname, @Sql nvarchar(max), @Nullable bit;
    DECLARE value_cursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT SchemaName, TableName, ColumnName FROM @Targets ORDER BY SchemaName, TableName, ColumnName;
    OPEN value_cursor;
    FETCH NEXT FROM value_cursor INTO @Schema, @Table, @Column;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'IF EXISTS (SELECT 1 FROM ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
            + N' WHERE ' + QUOTENAME(@Column) + N' IS NOT NULL AND TRY_CONVERT(decimal(12,4), '
            + QUOTENAME(@Column) + N') IS NULL) THROW 51906, ''Valor fuera de rango en columna objetivo.'', 1;';
        EXEC sys.sp_executesql @Sql;
        FETCH NEXT FROM value_cursor INTO @Schema, @Table, @Column;
    END;
    CLOSE value_cursor;
    DEALLOCATE value_cursor;

    CREATE TABLE #Checks
    (
        SchemaName sysname NOT NULL,
        TableName sysname NOT NULL,
        ConstraintName sysname NOT NULL,
        Definition nvarchar(max) NOT NULL,
        IsDisabled bit NOT NULL,
        IsNotTrusted bit NOT NULL,
        IsNotForReplication bit NOT NULL,
        PRIMARY KEY (SchemaName, TableName, ConstraintName)
    );

    /* Las comprobaciones se guardan desde el catálogo del motor y se recrean con la misma
       expresión, nombre, habilitación, confianza y NOT FOR REPLICATION. */
    INSERT #Checks (SchemaName, TableName, ConstraintName, Definition, IsDisabled, IsNotTrusted, IsNotForReplication)
    SELECT DISTINCT s.name, tb.name, cc.name, cc.definition, cc.is_disabled,
           cc.is_not_trusted, cc.is_not_for_replication
    FROM sys.check_constraints cc
    JOIN sys.tables tb ON tb.object_id = cc.parent_object_id
    JOIN sys.schemas s ON s.schema_id = tb.schema_id
    JOIN @Targets t ON t.SchemaName = s.name AND t.TableName = tb.name
    JOIN sys.columns target_column ON target_column.object_id = tb.object_id
        AND target_column.name = t.ColumnName
    WHERE REPLACE(REPLACE(cc.definition, N'[', N''), N']', N'') LIKE
          N'%[^A-Za-z0-9_]' + t.ColumnName + N'[^A-Za-z0-9_]%' 
      AND (target_column.precision <> 12 OR target_column.scale <> 4);

    DECLARE check_cursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT SchemaName, TableName, ConstraintName FROM #Checks;
    OPEN check_cursor;
    FETCH NEXT FROM check_cursor INTO @Schema, @Table, @Column;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'ALTER TABLE ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
            + N' DROP CONSTRAINT ' + QUOTENAME(@Column) + N';';
        EXEC sys.sp_executesql @Sql;
        FETCH NEXT FROM check_cursor INTO @Schema, @Table, @Column;
    END;
    CLOSE check_cursor;
    DEALLOCATE check_cursor;

    DECLARE alter_cursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT t.SchemaName, t.TableName, t.ColumnName, c.is_nullable
        FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        WHERE c.precision <> 12 OR c.scale <> 4
        ORDER BY t.SchemaName, t.TableName, t.ColumnName;
    OPEN alter_cursor;
    FETCH NEXT FROM alter_cursor INTO @Schema, @Table, @Column, @Nullable;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'ALTER TABLE ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
            + N' ALTER COLUMN ' + QUOTENAME(@Column) + N' decimal(12,4) '
            + CASE WHEN @Nullable = 1 THEN N'NULL;' ELSE N'NOT NULL;' END;
        EXEC sys.sp_executesql @Sql;
        FETCH NEXT FROM alter_cursor INTO @Schema, @Table, @Column, @Nullable;
    END;
    CLOSE alter_cursor;
    DEALLOCATE alter_cursor;

    DECLARE recreate_cursor CURSOR LOCAL FAST_FORWARD FOR
        SELECT SchemaName, TableName, ConstraintName, Definition,
               IsDisabled, IsNotTrusted, IsNotForReplication
        FROM #Checks;
    DECLARE @Definition nvarchar(max), @IsDisabled bit, @IsNotTrusted bit, @NotForReplication bit;
    OPEN recreate_cursor;
    FETCH NEXT FROM recreate_cursor INTO @Schema, @Table, @Column, @Definition,
        @IsDisabled, @IsNotTrusted, @NotForReplication;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @Sql = N'ALTER TABLE ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
            + CASE WHEN @IsNotTrusted = 1 OR @IsDisabled = 1 THEN N' WITH NOCHECK' ELSE N' WITH CHECK' END
            + N' ADD CONSTRAINT ' + QUOTENAME(@Column) + N' CHECK '
            + CASE WHEN @NotForReplication = 1 THEN N'NOT FOR REPLICATION ' ELSE N'' END
            + @Definition + N';';
        EXEC sys.sp_executesql @Sql;
        IF @IsDisabled = 1
        BEGIN
            SET @Sql = N'ALTER TABLE ' + QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table)
                + N' NOCHECK CONSTRAINT ' + QUOTENAME(@Column) + N';';
            EXEC sys.sp_executesql @Sql;
        END;
        FETCH NEXT FROM recreate_cursor INTO @Schema, @Table, @Column, @Definition,
            @IsDisabled, @IsNotTrusted, @NotForReplication;
    END;
    CLOSE recreate_cursor;
    DEALLOCATE recreate_cursor;

    IF EXISTS
    (
        SELECT 1 FROM @Targets t
        JOIN sys.schemas s ON s.name = t.SchemaName
        JOIN sys.tables tb ON tb.schema_id = s.schema_id AND tb.name = t.TableName
        JOIN sys.columns c ON c.object_id = tb.object_id AND c.name = t.ColumnName
        JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        WHERE ty.name <> N'decimal' OR c.precision <> 12 OR c.scale <> 4
    )
        THROW 51907, 'La comprobación posterior detectó una columna que no quedó decimal(12,4).', 1;

    COMMIT TRANSACTION;
    PRINT 'Migración 90 aplicada: 56 columnas contables a decimal(12,4); valores existentes no fueron actualizados.';
END TRY
BEGIN CATCH
    IF CURSOR_STATUS('local', 'value_cursor') >= -1
    BEGIN TRY CLOSE value_cursor; DEALLOCATE value_cursor; END TRY BEGIN CATCH END CATCH;
    IF CURSOR_STATUS('local', 'check_cursor') >= -1
    BEGIN TRY CLOSE check_cursor; DEALLOCATE check_cursor; END TRY BEGIN CATCH END CATCH;
    IF CURSOR_STATUS('local', 'alter_cursor') >= -1
    BEGIN TRY CLOSE alter_cursor; DEALLOCATE alter_cursor; END TRY BEGIN CATCH END CATCH;
    IF CURSOR_STATUS('local', 'recreate_cursor') >= -1
    BEGIN TRY CLOSE recreate_cursor; DEALLOCATE recreate_cursor; END TRY BEGIN CATCH END CATCH;
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
