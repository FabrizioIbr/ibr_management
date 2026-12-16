-- 2026-11-19: Índices para el buscador del modo Camaleón (ImpersonationService.SearchAsync),
-- que se dispara con debounce en cada tecleo y se colgó con la BD ocupada.
-- El filtro real es WHERE CompanyID = 2 AND (FullName LIKE '%…%' OR Email LIKE '%…%') ORDER BY FullName,
-- así que el índice (CompanyID, FullName) INCLUDE (Email) sirve dos cosas:
--   1) el seek inicial por CompanyID, y
--   2) al cubrir las tres columnas del SELECT, el ordenador y los LIKE escanean este índice angosto
--      en lugar del clúster ancho de Empleados (varias decenas de columnas).
-- Idempotente: se puede volver a ejecutar sin efecto.

IF OBJECT_ID(N'Empleados', N'U') IS NULL
BEGIN
    PRINT 'Empleados no existe: no hay nada que indexar.';
END
ELSE IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'Empleados')
      AND name = N'IX_Empleados_CompanyID_FullName'
)
BEGIN
    CREATE NONCLUSTERED INDEX IX_Empleados_CompanyID_FullName
        ON Empleados (CompanyID, FullName)
        INCLUDE (Email);
    PRINT 'Índice IX_Empleados_CompanyID_FullName creado.';
END
ELSE
BEGIN
    PRINT 'IX_Empleados_CompanyID_FullName ya existe: nada que hacer.';
END
GO

-- Respaldo: IX_Empleados_NumeroDocumento se creó con 2026-11-13_empleados_documento_y_convenios.sql,
-- pero si la columna llegó por otra ruta (EnsureCreated en algún ambiente) el índice puede faltar.
IF OBJECT_ID(N'Empleados', N'U') IS NOT NULL
   AND COL_LENGTH(N'Empleados', N'NumeroDocumento') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1
       FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'Empleados')
         AND name = N'IX_Empleados_NumeroDocumento'
   )
BEGIN
    CREATE NONCLUSTERED INDEX IX_Empleados_NumeroDocumento
        ON Empleados (NumeroDocumento);
    PRINT 'Índice IX_Empleados_NumeroDocumento creado.';
END
GO
