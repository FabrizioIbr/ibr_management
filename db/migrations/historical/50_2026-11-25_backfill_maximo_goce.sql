SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

-- Regla: MaximoGoce = FinPeriodo + 1 año.
-- Legales_Vencidas viene del Excel sin FinPeriodo; InicioPeriodo guarda el fin del periodo original.
UPDATE Vacaciones_LedgerFinal
SET MaximoGoce = DATEADD(year, 1, FinPeriodo)
WHERE EsVigente = 1
  AND MaximoGoce IS NULL
  AND FinPeriodo IS NOT NULL;

UPDATE Vacaciones_LedgerFinal
SET MaximoGoce = DATEADD(year, 1, InicioPeriodo)
WHERE EsVigente = 1
  AND MaximoGoce IS NULL
  AND Tipo = 'Legales_Vencidas'
  AND InicioPeriodo IS NOT NULL;
