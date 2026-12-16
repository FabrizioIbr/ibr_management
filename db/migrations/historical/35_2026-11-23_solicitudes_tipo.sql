-- 35: tipo de solicitud en Solicitudes_Vacaciones.
--
--   + TIPO VARCHAR(100) NULL   (texto del tipo tal como lo reporta Buk; puede venir vacío)
--
-- Idempotente y transaccional. La app no migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Solicitudes_Vacaciones', 'TIPO') IS NULL
BEGIN
    ALTER TABLE dbo.Solicitudes_Vacaciones
        ADD TIPO VARCHAR(100) NULL;
END;

COMMIT TRANSACTION;
