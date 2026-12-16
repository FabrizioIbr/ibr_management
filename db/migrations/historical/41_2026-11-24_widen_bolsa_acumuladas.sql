SET NOCOUNT ON;
SET XACT_ABORT ON;

IF COL_LENGTH('Vacaciones_Movimientos', 'Bolsa') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns
       WHERE object_id = OBJECT_ID('Vacaciones_Movimientos')
         AND name = 'Bolsa'
         AND max_length < 30
   )
BEGIN
    ALTER TABLE Vacaciones_Movimientos ALTER COLUMN Bolsa VARCHAR(30) NULL;
END;

IF COL_LENGTH('Solicitud_Asignaciones', 'Bolsa') IS NOT NULL
   AND EXISTS (
       SELECT 1
       FROM sys.columns
       WHERE object_id = OBJECT_ID('Solicitud_Asignaciones')
         AND name = 'Bolsa'
         AND max_length < 30
   )
BEGIN
    ALTER TABLE Solicitud_Asignaciones ALTER COLUMN Bolsa VARCHAR(30) NOT NULL;
END;
