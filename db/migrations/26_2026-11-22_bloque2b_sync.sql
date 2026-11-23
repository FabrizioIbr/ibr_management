-- 2026-11-22: BLOQUE 2b — cierre del sync de empleados.
--
--  1. SyncBukLog.BossUnresolved  vínculos cuyo jefe no existe localmente tras la segunda pasada.
--  2. Empleados.LastChangedAt    se retira: nunca se escribió. La detección de cambios vive en
--                                SyncBukLog, que ya registra contadores y anomalías por corrida.
--
-- Idempotente y transaccional. Ejecutar antes del build que usa el modelo nuevo.

SET NOCOUNT ON;

BEGIN TRANSACTION;

BEGIN TRY
    -- 1. Columna nueva en la bitácora.
    IF COL_LENGTH('dbo.SyncBukLog', 'BossUnresolved') IS NULL
        ALTER TABLE dbo.SyncBukLog
            ADD BossUnresolved INT NOT NULL
                CONSTRAINT DF_SyncBukLog_BossUnresolved DEFAULT (0);

    -- 2. LastChangedAt: primero sus dependencias (índices/constraints que la cubran), luego el DROP.
    DECLARE @dropDependencies NVARCHAR(MAX) = N'';

    SELECT @dropDependencies = @dropDependencies +
        CASE WHEN i.is_unique_constraint = 1
             THEN N'ALTER TABLE dbo.Empleados DROP CONSTRAINT ' + QUOTENAME(i.name) + N';'
             ELSE N'DROP INDEX ' + QUOTENAME(i.name) + N' ON dbo.Empleados;'
        END
    FROM sys.indexes i
    WHERE i.object_id = OBJECT_ID('dbo.Empleados')
      AND i.is_primary_key = 0
      AND EXISTS (
          SELECT 1 FROM sys.index_columns ic
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.name = 'LastChangedAt')
      AND NOT EXISTS (
          SELECT 1 FROM sys.index_columns ic2
          JOIN sys.columns c2 ON c2.object_id = ic2.object_id AND c2.column_id = ic2.column_id
          WHERE ic2.object_id = i.object_id AND ic2.index_id = i.index_id AND c2.name <> 'LastChangedAt');

    IF @dropDependencies <> N'' EXEC sp_executesql @dropDependencies;

    DECLARE @dropDefault NVARCHAR(MAX) = N'';

    SELECT @dropDefault = @dropDefault +
        N'ALTER TABLE dbo.Empleados DROP CONSTRAINT ' + QUOTENAME(dc.name) + N';'
    FROM sys.default_constraints dc
    JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
    WHERE dc.parent_object_id = OBJECT_ID('dbo.Empleados') AND c.name = 'LastChangedAt';

    IF @dropDefault <> N'' EXEC sp_executesql @dropDefault;

    IF COL_LENGTH('dbo.Empleados', 'LastChangedAt') IS NOT NULL
        ALTER TABLE dbo.Empleados DROP COLUMN LastChangedAt;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;

---------------------------------------------------------------------------------------------------
-- Verificación posterior (solo lectura)
---------------------------------------------------------------------------------------------------
-- SELECT COL_LENGTH('dbo.Empleados', 'LastChangedAt');                   -- NULL
-- SELECT COL_LENGTH('dbo.SyncBukLog', 'BossUnresolved');                 -- 4
