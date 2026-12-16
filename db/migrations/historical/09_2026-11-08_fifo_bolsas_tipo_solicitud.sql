-- 2026-11-08: separación de bolsas FIFO (Caja A legales / Caja B legales vencidas).
--   Solicitudes_Vacaciones.VacationTypeCode  guarda el campo "type" del feed de Buk
--                                           (legales, legales_vencidas, dias_administrativos…).
--                                           Sin él no se puede saber qué bolsa consume cada solicitud.
--   Vacaciones_Periodos.Compensated          marca los días que Buk ya compensó; no son saldo disponible.
--   Vacaciones_Periodos.EarnedAt             base de la regla max(earned_at + 12 meses, 2026-04-30).
--   Empleados.SaldoLegalesBuk                stock exacto de la bolsa "legales" de vacations_available.
--   Empleados.SaldoLegalesVencidasBuk        stock exacto de "legales_vencidas" (Caja B manda).
-- Idempotente: se puede volver a ejecutar sin efecto.

IF COL_LENGTH('Solicitudes_Vacaciones', 'VacationTypeCode') IS NULL
    ALTER TABLE Solicitudes_Vacaciones ADD VacationTypeCode VARCHAR(100) NULL;
GO

IF COL_LENGTH('Vacaciones_Periodos', 'Compensated') IS NULL
    ALTER TABLE Vacaciones_Periodos ADD Compensated BIT NOT NULL CONSTRAINT DF_Vacaciones_Periodos_Compensated DEFAULT 0;
GO

IF COL_LENGTH('Vacaciones_Periodos', 'EarnedAt') IS NULL
    ALTER TABLE Vacaciones_Periodos ADD EarnedAt DATE NULL;
GO

IF COL_LENGTH('Empleados', 'SaldoLegalesBuk') IS NULL
    ALTER TABLE Empleados ADD SaldoLegalesBuk DECIMAL(10,2) NULL;
GO

IF COL_LENGTH('Empleados', 'SaldoLegalesVencidasBuk') IS NULL
    ALTER TABLE Empleados ADD SaldoLegalesVencidasBuk DECIMAL(10,2) NULL;
GO
