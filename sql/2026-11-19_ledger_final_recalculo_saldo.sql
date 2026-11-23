-- 2026-11-19: Mantenimiento del Saldo en C4 (Vacaciones_LedgerFinal). [fórmula corregida]
--   Adelantadas y Tomadas son el MISMO consumo físico (el Excel solo las separa para la bolsa
--   trunca), así que Adelantadas NO se resta: restarla dos veces descuadra (p. ej. Truncas 26.50
--   con Saldo 16.50 en vez de ~21.50 en la pasada inicial de este script).
--   Reglas:
--     Legales:          Saldo = (Ganadas - Tomadas - Compensadas - Vencidas) + Truncas
--     Legales_Vencidas: Saldo = (Ganadas - Tomadas - Compensadas) + Acumuladas
--   'Legales_Acumuladas' no existe en la data actual; si llegara a usarse, se respeta su Saldo.
-- Idempotente: solo actualiza las filas cuyo Saldo ya no cuadra; re-ejecutar es barato.
-- La app NO aplica este script: se corre a mano (igual que el resto de sql/).

SET NOCOUNT ON;

IF OBJECT_ID(N'Vacaciones_LedgerFinal', N'U') IS NULL
BEGIN
    PRINT 'Vacaciones_LedgerFinal no existe: nada que recalcular.';
    RETURN;
END

UPDATE dbo.[Vacaciones_LedgerFinal]
SET    [SaldoPendiente] = CASE [Tipo]
                              WHEN 'Legales'          THEN [Ganadas] - [Tomadas] - [Compensadas] - [Vencidas] + [Truncas]
                              WHEN 'Legales_Vencidas' THEN [Ganadas] - [Tomadas] - [Compensadas] + [Acumuladas]
                          END,
       [CalculadoEl]    = SYSUTCDATETIME()
WHERE  [Tipo] IN ('Legales', 'Legales_Vencidas')
  AND  [SaldoPendiente] <> CASE [Tipo]
                               WHEN 'Legales'          THEN [Ganadas] - [Tomadas] - [Compensadas] - [Vencidas] + [Truncas]
                               WHEN 'Legales_Vencidas' THEN [Ganadas] - [Tomadas] - [Compensadas] + [Acumuladas]
                           END;

PRINT CONCAT('C4 · Saldo recalculado (Legales y Legales_Vencidas). Filas corregidas: ', @@ROWCOUNT);

-- Verificación: ningún Legales/Legales_Vencidas debe quedar fuera de su fórmula.
SELECT COUNT(*) AS [Descuadres_Restantes]
FROM   dbo.[Vacaciones_LedgerFinal]
WHERE  [Tipo] IN ('Legales', 'Legales_Vencidas')
  AND  [SaldoPendiente] <> CASE [Tipo]
                               WHEN 'Legales'          THEN [Ganadas] - [Tomadas] - [Compensadas] - [Vencidas] + [Truncas]
                               WHEN 'Legales_Vencidas' THEN [Ganadas] - [Tomadas] - [Compensadas] + [Acumuladas]
                           END;

-- Muestra del periodo 2026-2027 (los casos Truncas 26.5 deben leer 26.5 menos lo realmente tomado).
SELECT TOP 10 [EmployeeID], [Periodo], [Ganadas], [Tomadas], [Compensadas], [Adelantadas], [Vencidas], [Truncas], [SaldoPendiente]
FROM   dbo.[Vacaciones_LedgerFinal]
WHERE  [Tipo] = 'Legales' AND [Periodo] LIKE '2026%'
ORDER  BY [Truncas] DESC;
