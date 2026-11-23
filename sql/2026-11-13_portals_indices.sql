-- 2026-11-13: Índice de acceso a portales por usuario.
--   GetPortalsAsync filtra UserPortals por UserID y busca su PortalID. Si la tabla ya tiene un
--   índice cuyos dos primeros campos son (UserID, PortalID) —por ejemplo la PK_UserPortals— no se
--   crea un duplicado. Idempotente: se puede volver a ejecutar sin efecto.

IF OBJECT_ID(N'UserPortals', N'U') IS NULL
BEGIN
    PRINT 'UserPortals no existe: no hay nada que indexar.';
END
ELSE IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes AS i
    WHERE i.object_id = OBJECT_ID(N'UserPortals')
      AND i.type > 0
      AND (
            SELECT COUNT(*)
            FROM sys.index_columns AS ic
            WHERE ic.object_id = i.object_id
              AND ic.index_id = i.index_id
              AND ic.key_ordinal > 0
          ) >= 2
      AND EXISTS (
            SELECT 1
            FROM sys.index_columns AS ic
            INNER JOIN sys.columns AS c
                ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ic.object_id = i.object_id
              AND ic.index_id = i.index_id
              AND ic.key_ordinal = 1
              AND c.name = N'UserID'
          )
      AND EXISTS (
            SELECT 1
            FROM sys.index_columns AS ic
            INNER JOIN sys.columns AS c
                ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ic.object_id = i.object_id
              AND ic.index_id = i.index_id
              AND ic.key_ordinal = 2
              AND c.name = N'PortalID'
          )
)
BEGIN
    CREATE NONCLUSTERED INDEX IX_UserPortals_UserID_PortalID
        ON UserPortals (UserID, PortalID);
    PRINT 'Índice IX_UserPortals_UserID_PortalID creado.';
END
ELSE
BEGIN
    PRINT 'UserPortals ya tiene cobertura por (UserID, PortalID): no se crea un duplicado.';
END
