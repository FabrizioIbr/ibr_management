SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('CK_Mov_Tipo', 'C') IS NOT NULL
    ALTER TABLE Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Tipo;
ALTER TABLE Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Tipo CHECK (
    TipoMovimiento IN (
        'Ganadas', 'Tomadas', 'Compensadas', 'Vencidas',
        'Devengo', 'Goce', 'Compensacion', 'Vencimiento',
        'Truncas', 'Ajuste', 'Cierre', 'Traspaso'
    )
);

IF OBJECT_ID('CK_Mov_Bolsa', 'C') IS NOT NULL
    ALTER TABLE Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Bolsa;
ALTER TABLE Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Bolsa CHECK (
    Bolsa IS NULL OR Bolsa IN (
        'Legales', 'Legales_Vencidas', 'Legales_Vencidas_Acumuladas',
        'Acumuladas', 'Truncas', 'Adelantada', 'Adelantadas'
    )
);

IF OBJECT_ID('CK_Mov_Compensacion_Legales', 'C') IS NOT NULL
    ALTER TABLE Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Compensacion_Legales;
ALTER TABLE Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Compensacion_Legales CHECK (
    TipoMovimiento NOT IN ('Compensacion', 'Compensadas')
    OR Bolsa = 'Legales'
);

IF OBJECT_ID('CK_Mov_Goce_Solicitud', 'C') IS NOT NULL
    ALTER TABLE Vacaciones_Movimientos DROP CONSTRAINT CK_Mov_Goce_Solicitud;
ALTER TABLE Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Goce_Solicitud CHECK (
    TipoMovimiento <> 'Goce'
    OR (ReferenciaTipo = 'Solicitud' AND ReferenciaID IS NOT NULL AND Dias < 0)
);

IF OBJECT_ID('CK_Asig_Bolsa', 'C') IS NOT NULL
    ALTER TABLE Solicitud_Asignaciones DROP CONSTRAINT CK_Asig_Bolsa;
ALTER TABLE Solicitud_Asignaciones WITH CHECK ADD CONSTRAINT CK_Asig_Bolsa CHECK (
    Bolsa IN (
        'Legales', 'Legales_Vencidas', 'Legales_Vencidas_Acumuladas',
        'Acumuladas', 'Truncas', 'Adelantada', 'Adelantadas'
    )
);
