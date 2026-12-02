-- Corrección de LedgerFinal: la compensación no puede quedar en Legales_Vencidas.
-- Casos corregidos: 6965 (2023-2024) y 6935 (2023-2024 y 2024-2025).
-- El saldo total no cambia; solo se reclasifica la compensación a Legales.
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

BEGIN TRAN;

-- 6965: 15 compensados en Legales, 10 vencidos tomados.
UPDATE Vacaciones_LedgerFinal
SET Compensadas = 15.00, Vencidas = 10.00, SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6965 AND Periodo = '2023-2024' AND Tipo = 'Legales';

UPDATE Vacaciones_LedgerFinal
SET Ganadas = 10.00, Tomadas = 10.00, Compensadas = 0.00, Vencidas = 0.00,
    SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6965 AND Periodo = '2023-2024' AND Tipo = 'Legales_Vencidas';

-- 6935: 15 compensados por periodo, sin compensación en vencidas.
UPDATE Vacaciones_LedgerFinal
SET Compensadas = 15.00, Vencidas = 15.00, SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6935 AND Periodo = '2023-2024' AND Tipo = 'Legales';

UPDATE Vacaciones_LedgerFinal
SET Ganadas = 15.00, Tomadas = 15.00, Compensadas = 0.00, Vencidas = 0.00,
    SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6935 AND Periodo = '2023-2024' AND Tipo = 'Legales_Vencidas';

UPDATE Vacaciones_LedgerFinal
SET Compensadas = 15.00, Vencidas = 15.00, SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6935 AND Periodo = '2024-2025' AND Tipo = 'Legales';

UPDATE Vacaciones_LedgerFinal
SET Ganadas = 15.00, Tomadas = 15.00, Compensadas = 0.00, Vencidas = 0.00,
    SaldoPendiente = 0.00, CalculadoEl = SYSUTCDATETIME()
WHERE EmployeeID = 6935 AND Periodo = '2024-2025' AND Tipo = 'Legales_Vencidas';

COMMIT;

SELECT EmployeeID, Periodo, Tipo, Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas, SaldoPendiente
FROM Vacaciones_LedgerFinal
WHERE EmployeeID IN (6965, 6935)
  AND Periodo IN ('2023-2024', '2024-2025')
ORDER BY EmployeeID, InicioPeriodo, Tipo;



