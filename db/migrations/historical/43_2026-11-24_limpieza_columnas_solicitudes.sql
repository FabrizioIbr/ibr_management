SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('DF_Asig_EsReconstruccion', 'D') IS NOT NULL
    ALTER TABLE Solicitud_Asignaciones DROP CONSTRAINT DF_Asig_EsReconstruccion;

IF COL_LENGTH('Solicitud_Asignaciones', 'EsReconstruccion') IS NOT NULL
    ALTER TABLE Solicitud_Asignaciones DROP COLUMN EsReconstruccion;
