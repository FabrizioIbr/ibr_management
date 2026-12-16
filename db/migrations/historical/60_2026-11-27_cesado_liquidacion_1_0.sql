-- 2026-11-27: Liquidacion como indicador 1/0 para ceses importados del Excel.
-- El texto del combo se retira de ComentariosRemuneraciones.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRANSACTION;

UPDATE dbo.CesadoProceso
SET Liquidacion = CASE
        WHEN ComentariosRemuneraciones LIKE N'%NO CUENTA CON LIQUIDACI%' THEN 0
        WHEN ComentariosRemuneraciones LIKE N'%CUENTA CON LIQUIDACI%' THEN 1
        ELSE Liquidacion
    END
WHERE Origen = N'Excel'
  AND ComentariosRemuneraciones LIKE N'%CUENTA CON LIQUIDACI%';

UPDATE dbo.CesadoProceso
SET ComentariosRemuneraciones = NULL
WHERE Origen = N'Excel'
  AND ComentariosRemuneraciones IS NOT NULL;

COMMIT TRANSACTION;
