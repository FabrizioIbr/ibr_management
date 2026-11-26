SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('CK_Solicitudes_EstadoMapeo', 'C') IS NOT NULL
    ALTER TABLE Solicitudes_Vacaciones DROP CONSTRAINT CK_Solicitudes_EstadoMapeo;

ALTER TABLE Solicitudes_Vacaciones WITH CHECK ADD CONSTRAINT CK_Solicitudes_EstadoMapeo CHECK (
    EstadoMapeo IN ('Pendiente','Corte','Mapeada_Temp','Mapeada','Ignorada')
);
