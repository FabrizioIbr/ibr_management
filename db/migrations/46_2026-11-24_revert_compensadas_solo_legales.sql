SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('CK_Mov_Compensacion_Legales', 'C') IS NOT NULL
    ALTER TABLE Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Compensacion_Legales;

ALTER TABLE Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Compensacion_Legales CHECK (
    TipoMovimiento NOT IN ('Compensacion', 'Compensadas')
    OR Bolsa = 'Legales'
);
