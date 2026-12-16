-- 2026-11-20 (Opción A): desglose FIFO de 4 bolsas en Planificacion_Vacaciones.
--   * DesgloseBolsas NVARCHAR(MAX): JSON con el reparto exacto del plan por bolsa, p. ej.
--     [{"Tipo":"Vencida","Dias":4},{"Tipo":"Disponible","Dias":3}]
--     Vencida (Def-16 sin convenio) → Acumulada (vencidas con convenio) →
--     Disponible (legales normales) → Adelantada (truncas, primer año).
--     Lo escribe el motor al crear/ajustar el plan; el Ledger Final (C4) lo lee para saber
--     de qué bolsa restar cada día sin adivinar.
--   * Limpieza autorizada: se empiezan de cero con la nueva lógica; se borran los planes SIN
--     desglose (toda la data actual en la primera ejecución, ya que la columna acaba de nacer).
--     Re-ejecutar el script NO borra los planes que ya traen DesgloseBolsas (idempotente).
--
-- Ejecutar manualmente:
--   sqlcmd -S <servidor> -d ibr_management -E -C -I -b -i sql\2026-11-20_planificacion_desglose_bolsas.sql

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

IF COL_LENGTH('Planificacion_Vacaciones', 'DesgloseBolsas') IS NULL
    ALTER TABLE Planificacion_Vacaciones ADD DesgloseBolsas NVARCHAR(MAX) NULL;
GO

DECLARE @Borrados INT = 0;

BEGIN TRY
    BEGIN TRANSACTION;

    DELETE FROM Planificacion_Vacaciones WHERE DesgloseBolsas IS NULL;
    SET @Borrados = @@ROWCOUNT;

    COMMIT TRANSACTION;

    PRINT CONCAT('Esquema Opción A listo. Planes sin desglose eliminados: ', @Borrados);
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
