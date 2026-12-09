-- Crea las DOS filas estructurales del periodo actual (Legales y Legales_Vencidas)
-- para los colaboradores ACTIVOS que aún no las tienen en Vacaciones_LedgerFinal.
--
-- Reglas (mismas del código: VacationPeriodRollover + VacationPeriodResolver):
--   * Ancla = EmpleadoPeriodos abierto con HireDateAnterior, si existe; si no, Empleados.HireDate.
--   * Periodo actual = ancla + N años, con N tal que hoy cae dentro del periodo.
--   * Etiqueta = YYYY-(YYYY+1) (convención del maestro, también con ancla 1-enero).
--   * Fila Legales: Inicio=period start, Fin=period end, MaximoGoce=Fin+1 año, todo en 0.
--   * Fila Legales_Vencidas: misma estructura, todo en 0.
-- Idempotente: solo inserta lo que falta. No modifica filas existentes.

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @hoy date = CAST(GETDATE() AS date);
DECLARE @insLeg int, @insVenc int;

BEGIN TRANSACTION;

;WITH base AS (
    SELECT e.EmployeeID, COALESCE(op.HireDateAnterior, e.HireDate) AS Ancla
    FROM Empleados e
    OUTER APPLY (
        SELECT TOP 1 p.HireDateAnterior
        FROM EmpleadoPeriodos p
        WHERE p.EmployeeID = e.EmployeeID
          AND p.FechaCese IS NULL
          AND p.HireDateAnterior IS NOT NULL
        ORDER BY p.HireDateAnterior DESC
    ) op
    WHERE e.Status IN ('activo','active')
      AND e.FechaCese IS NULL
      AND COALESCE(op.HireDateAnterior, e.HireDate) IS NOT NULL
),
calc AS (
    SELECT EmployeeID, Ancla,
        CASE WHEN @hoy < DATEADD(YEAR, DATEDIFF(YEAR, Ancla, @hoy), Ancla)
             THEN DATEDIFF(YEAR, Ancla, @hoy) - 1
             ELSE DATEDIFF(YEAR, Ancla, @hoy) END AS N
    FROM base
),
lbl AS (
    SELECT EmployeeID,
           DATEADD(YEAR, N, Ancla) AS Ini,
           DATEADD(DAY, -1, DATEADD(YEAR, N + 1, Ancla)) AS Fin,
           CAST(YEAR(DATEADD(YEAR, N, Ancla)) AS varchar(4)) + '-'
             + CAST(YEAR(DATEADD(YEAR, N, Ancla)) + 1 AS varchar(4)) AS Periodo
    FROM calc
)
INSERT INTO Vacaciones_LedgerFinal
    (EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
     Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
     SaldoPendiente, LoteOrigen, CalculadoEl, EsVigente)
SELECT lbl.EmployeeID, lbl.Periodo, lbl.Ini, lbl.Fin, DATEADD(YEAR, 1, lbl.Fin), 'Legales',
       0, 0, 0, 0, 0, 0, 0,
       0, NULL, SYSDATETIME(), 1
FROM lbl
WHERE NOT EXISTS (
    SELECT 1 FROM Vacaciones_LedgerFinal l
    WHERE l.EmployeeID = lbl.EmployeeID
      AND l.EsVigente = 1
      AND l.Periodo = lbl.Periodo
      AND l.Tipo = 'Legales');
SET @insLeg = @@ROWCOUNT;

;WITH base AS (
    SELECT e.EmployeeID, COALESCE(op.HireDateAnterior, e.HireDate) AS Ancla
    FROM Empleados e
    OUTER APPLY (
        SELECT TOP 1 p.HireDateAnterior
        FROM EmpleadoPeriodos p
        WHERE p.EmployeeID = e.EmployeeID
          AND p.FechaCese IS NULL
          AND p.HireDateAnterior IS NOT NULL
        ORDER BY p.HireDateAnterior DESC
    ) op
    WHERE e.Status IN ('activo','active')
      AND e.FechaCese IS NULL
      AND COALESCE(op.HireDateAnterior, e.HireDate) IS NOT NULL
),
calc AS (
    SELECT EmployeeID, Ancla,
        CASE WHEN @hoy < DATEADD(YEAR, DATEDIFF(YEAR, Ancla, @hoy), Ancla)
             THEN DATEDIFF(YEAR, Ancla, @hoy) - 1
             ELSE DATEDIFF(YEAR, Ancla, @hoy) END AS N
    FROM base
),
lbl AS (
    SELECT EmployeeID,
           DATEADD(YEAR, N, Ancla) AS Ini,
           DATEADD(DAY, -1, DATEADD(YEAR, N + 1, Ancla)) AS Fin,
           CAST(YEAR(DATEADD(YEAR, N, Ancla)) AS varchar(4)) + '-'
             + CAST(YEAR(DATEADD(YEAR, N, Ancla)) + 1 AS varchar(4)) AS Periodo
    FROM calc
)
INSERT INTO Vacaciones_LedgerFinal
    (EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
     Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
     SaldoPendiente, LoteOrigen, CalculadoEl, EsVigente)
SELECT lbl.EmployeeID, lbl.Periodo, lbl.Ini, lbl.Fin, DATEADD(YEAR, 1, lbl.Fin), 'Legales_Vencidas',
       0, 0, 0, 0, 0, 0, 0,
       0, NULL, SYSDATETIME(), 1
FROM lbl
WHERE NOT EXISTS (
    SELECT 1 FROM Vacaciones_LedgerFinal l
    WHERE l.EmployeeID = lbl.EmployeeID
      AND l.EsVigente = 1
      AND l.Periodo = lbl.Periodo
      AND l.Tipo = 'Legales_Vencidas');
SET @insVenc = @@ROWCOUNT;

COMMIT TRANSACTION;

PRINT CONCAT('Filas Legales insertadas: ', @insLeg);
PRINT CONCAT('Filas Legales_Vencidas insertadas: ', @insVenc);
