-- 2026-11-14: consolidación de periodos solapados creados por la actualización masiva de Buk
-- (filas Def-16 creadas el 2026-11-13 y 2026-11-14, y algunas del primer sync 2026-10-28).
--
-- Hallazgos de la auditoría (13 empleados del reporte):
--   * 70 pares de periodos casi idénticos del mismo empleado; 64 entre Def-8 (normales) y
--     Def-16 (vencidas), desplazados exactamente 1 día en AMBAS fechas (58 a +1, 5 a -1, 1 a +2).
--   * Los días devengados están DOBLEMENTE contabilizados: el sync insertó la fila Def-16 que
--     Buk emitió al reclasificar la ventana como vencida, sin descontar esos días de la fila
--     Def-8 original (ninguna gemela quedó marcada como Compensated).
--   * Suma local (Caja A + Caja B - consumo) excede el saldo real de Buk en +338.67 días
--     (Julio Cesar), +363.67 (6801), etc. Ese descuadre es lo que el motor absorbe con los
--     "ajustes masivos" negativos y vuelca a la Caja B.
--   * SaldoActualBuk = SaldoLegalesBuk + SaldoLegalesVencidasBuk se cumple en los 13.
--
-- Reglas de este script:
--   1) HUÉRFANAS: Def-16 positivas sin gémelo normal cuyo excedente sobre SaldoLegalesVencidasBuk
--      cuadra con filas completas (se compensan de más reciente a más antiguo hasta cuadrar B).
--   2) GÉMELOS 8<->16: se descuentan del periodo normal los días transferidos a la Def-16
--      (min de ambos) y se alinea la ventana de la Def-16 a la fecha real de la Def-8, de modo
--      que el FIFO lee la ventana como UN solo bloque (tramo normal + tramo vencido, sin
--      duplicar días) conservando la distinción de bolsas.
--   3) SOLO REPORTAN (no se tocan): solapamientos Def-8<->Def-8 (cadenas con ancla 31-dic/1-ene,
--      ver 6710/6843/6887), filas límite que no caben enteras en el excedente y casos donde
--      Buk ya no reconoce la fila gémela (16137). Requieren decisión de RRHH contra Buk.
--
-- Idempotente: las compensaciones solo afectan a filas con Compensated = 0 y el objetivo es el
-- saldo vivo de Buk; el descuento de gémelos solo se aplica a pares cuyas ventanas AÚN difieren
-- (el alineado de fechas es el marcador de "ya procesado"). Las solicitudes, los periodos
-- negativos (ajustes CAD/regularización) y los periodos ya compensados nunca se modifican.
--
-- Historial: antes de aplicar se crea una vez la tabla de respaldo
-- dbo.Vacaciones_Periodos_Bak_20261114 con la copia íntegra de Vacaciones_Periodos.
--
-- USO: ejecutar primero con @Simular = 1 (revisa las salidas de verificación y advertencias),
-- luego cambiar a @Simular = 0 y volver a ejecutar. Si algo huele mal: ROLLBACK está implícito
-- porque todo va en una transacción, o restaurar desde la tabla de respaldo.

SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @Simular BIT = 1;  -- 1 = solo simular y deshacer; 0 = aplicar los cambios.

-- Alcance: empleados del reporte de auditoría. Para extender a toda la empresa, reemplazar el
-- INSERT por un SELECT de los EmployeeID con filas Def-16 (430 filas, 7040.40 días en total).
DECLARE @Alcance TABLE (EmployeeID INT PRIMARY KEY);
INSERT INTO @Alcance (EmployeeID)
VALUES (6701), (6704), (6710), (6740), (6752), (6761), (6801), (6843),
       (6868), (6887), (6910), (6983), (16137);

BEGIN TRAN;

IF OBJECT_ID(N'dbo.Vacaciones_Periodos_Bak_20261114', N'U') IS NULL
    SELECT * INTO dbo.Vacaciones_Periodos_Bak_20261114 FROM dbo.Vacaciones_Periodos;

------------------------------------------------------------------------
-- 1) Huerfanas Def-16 sin gémelo normal: compensar el excedente sobre Buk B.
------------------------------------------------------------------------
CREATE TABLE #Huerfanas (
    PeriodID   INT PRIMARY KEY,
    EmployeeID INT NOT NULL,
    Dias       DECIMAL(10,2) NOT NULL,
    Acum       DECIMAL(10,2) NOT NULL,   -- acumulado de más reciente a más antiguo
    Excedente  DECIMAL(10,2) NOT NULL    -- Σ Def-16 vivas - SaldoLegalesVencidasBuk
);

;WITH VivasAll AS (
    SELECT p.PeriodID, p.EmployeeID, p.EarnedDays
    FROM dbo.Vacaciones_Periodos p
    JOIN @Alcance a ON a.EmployeeID = p.EmployeeID
    WHERE p.VacationDefinitionID = 16 AND p.EarnedDays > 0 AND p.Compensated = 0
),
Huerfanas AS (
    SELECT v.PeriodID, v.EmployeeID, v.EarnedDays,
           CONVERT(DECIMAL(10,2), SUM(v.EarnedDays) OVER (
               PARTITION BY v.EmployeeID
               ORDER BY p.PeriodStartDate DESC, v.PeriodID DESC)) AS Acum
    FROM VivasAll v
    JOIN dbo.Vacaciones_Periodos p ON p.PeriodID = v.PeriodID
    -- sin ningún periodo normal que solape sus ventanas con <=2 dias de desfase en ambos bordes
    WHERE NOT EXISTS (
        SELECT 1
        FROM dbo.Vacaciones_Periodos n
        WHERE n.EmployeeID = v.EmployeeID
          AND ISNULL(n.VacationDefinitionID, 0) <> 16
          AND n.EarnedDays > 0
          AND n.PeriodStartDate <= p.PeriodEndDate
          AND p.PeriodStartDate <= n.PeriodEndDate
          AND ABS(DATEDIFF(DAY, n.PeriodStartDate, p.PeriodStartDate)) <= 2
          AND ABS(DATEDIFF(DAY, n.PeriodEndDate,   p.PeriodEndDate)) <= 2)
),
Totales AS (
    SELECT v.EmployeeID,
           CONVERT(DECIMAL(10,2), SUM(v.EarnedDays)) AS SumB,
           CONVERT(DECIMAL(10,2), MAX(e.SaldoLegalesVencidasBuk)) AS BukB
    FROM VivasAll v
    JOIN dbo.Empleados e ON e.EmployeeID = v.EmployeeID
    GROUP BY v.EmployeeID
)
INSERT INTO #Huerfanas (PeriodID, EmployeeID, Dias, Acum, Excedente)
SELECT h.PeriodID, h.EmployeeID, h.EarnedDays, h.Acum,
       CASE WHEN t.SumB > t.BukB THEN t.SumB - t.BukB ELSE 0 END
FROM Huerfanas h
JOIN Totales t ON t.EmployeeID = h.EmployeeID;

UPDATE p
SET p.Compensated = 1
FROM dbo.Vacaciones_Periodos p
JOIN #Huerfanas h ON h.PeriodID = p.PeriodID
WHERE h.Acum <= h.Excedente;   -- solo filas completas que caben en el excedente

------------------------------------------------------------------------
-- 2) Gemelos 8<->16 supervivientes: descontar lo transferido y alinear ventana.
------------------------------------------------------------------------
CREATE TABLE #Gemelos (
    Vid INT PRIMARY KEY,      -- fila Def-16
    Nid INT NOT NULL,         -- fila normal (Def-8/9/10/12/13/NULL)
    Dup DECIMAL(10,2) NOT NULL
);

;WITH Cand AS (
    SELECT v.EmployeeID AS E, v.PeriodID AS Vid, n.PeriodID AS Nid,
           CONVERT(DECIMAL(10,2), CASE WHEN v.EarnedDays < n.EarnedDays
                                       THEN v.EarnedDays ELSE n.EarnedDays END) AS Dup,
           ROW_NUMBER() OVER (PARTITION BY v.PeriodID
               ORDER BY ABS(DATEDIFF(DAY, n.PeriodStartDate, v.PeriodStartDate)), n.PeriodID) AS RnV,
           ROW_NUMBER() OVER (PARTITION BY n.PeriodID
               ORDER BY ABS(DATEDIFF(DAY, n.PeriodStartDate, v.PeriodStartDate)), v.PeriodID) AS RnN
    FROM dbo.Vacaciones_Periodos v
    JOIN @Alcance a ON a.EmployeeID = v.EmployeeID
    JOIN dbo.Vacaciones_Periodos n
      ON n.EmployeeID = v.EmployeeID
     AND ISNULL(n.VacationDefinitionID, 0) <> 16
     AND n.EarnedDays > 0 AND n.Compensated = 0
    WHERE v.VacationDefinitionID = 16 AND v.EarnedDays > 0 AND v.Compensated = 0
      AND n.PeriodStartDate <= v.PeriodEndDate AND v.PeriodStartDate <= n.PeriodEndDate
      AND ABS(DATEDIFF(DAY, n.PeriodStartDate, v.PeriodStartDate)) <= 2
      AND ABS(DATEDIFF(DAY, n.PeriodEndDate,   v.PeriodEndDate))   <= 2
      -- marcador de idempotencia: solo pares cuyas ventanas TODAVIA difieren
      AND (DATEDIFF(DAY, n.PeriodStartDate, v.PeriodStartDate) <> 0
        OR DATEDIFF(DAY, n.PeriodEndDate,   v.PeriodEndDate)   <> 0)
)
INSERT INTO #Gemelos (Vid, Nid, Dup)
SELECT Vid, Nid, Dup FROM Cand WHERE RnV = 1 AND RnN = 1;

-- El tramo transferido a vencidas deja de contar como devengo normal (ventana = un solo bloque:
-- tramo normal en Def-8 + tramo vencido en Def-16, misma ventana, sin solapar días).
UPDATE n
SET n.EarnedDays = CASE WHEN n.EarnedDays - g.Dup < 0 THEN 0
                        ELSE CONVERT(DECIMAL(10,2), n.EarnedDays - g.Dup) END
FROM dbo.Vacaciones_Periodos n
JOIN #Gemelos g ON g.Nid = n.PeriodID;

-- Alinear la ventana del gémelo Def-16 a la ventana real del periodo normal.
UPDATE v
SET v.PeriodStartDate = n.PeriodStartDate,
    v.PeriodEndDate   = n.PeriodEndDate
FROM dbo.Vacaciones_Periodos v
JOIN #Gemelos g ON g.Vid = v.PeriodID
JOIN dbo.Vacaciones_Periodos n ON n.PeriodID = g.Nid;

------------------------------------------------------------------------
-- 3) Verificación por empleado (estimación tras el script vs Buk).
------------------------------------------------------------------------
;WITH Cons AS (
    SELECT s.EmployeeID, CONVERT(DECIMAL(10,2), SUM(s.CalendarDays)) AS C
    FROM dbo.Solicitudes_Vacaciones s
    JOIN @Alcance a ON a.EmployeeID = s.EmployeeID
    WHERE s.Status = 'approved' AND ISNULL(s.RequiereAuditoria, 0) = 0
      AND s.CalendarDays > 0 AND ISNULL(s.VacationTypeCode, 'legales') = 'legales'
    GROUP BY s.EmployeeID
), Est AS (
    SELECT e.EmployeeID, e.FullName,
           CONVERT(DECIMAL(10,2), e.SaldoLegalesBuk) AS BukA,
           CONVERT(DECIMAL(10,2), e.SaldoLegalesVencidasBuk) AS BukB,
           CONVERT(DECIMAL(10,2), e.SaldoActualBuk) AS BukTotal,
           ISNULL(c.C, 0) AS Consumo,
           CONVERT(DECIMAL(10,2), (SELECT SUM(p.EarnedDays) FROM dbo.Vacaciones_Periodos p
                                   WHERE p.EmployeeID = e.EmployeeID
                                     AND ISNULL(p.VacationDefinitionID, 0) <> 16)) AS GanadoA,
           CONVERT(DECIMAL(10,2), (SELECT SUM(p.EarnedDays) FROM dbo.Vacaciones_Periodos p
                                   WHERE p.EmployeeID = e.EmployeeID
                                     AND p.VacationDefinitionID = 16
                                     AND p.EarnedDays > 0 AND p.Compensated = 0)) AS CajaB
    FROM dbo.Empleados e
    JOIN @Alcance a ON a.EmployeeID = e.EmployeeID
    LEFT JOIN Cons c ON c.EmployeeID = e.EmployeeID
)
SELECT EmployeeID, FullName,
       CONVERT(DECIMAL(10,2), GanadoA - Consumo) AS CajaA_est, BukA,
       CONVERT(DECIMAL(10,2), GanadoA - Consumo) - BukA AS DeltaA,
       ISNULL(CajaB, 0) AS CajaB_est, BukB, ISNULL(CajaB, 0) - BukB AS DeltaB,
       CONVERT(DECIMAL(10,2), GanadoA - Consumo + ISNULL(CajaB, 0)) - BukTotal AS DeltaTotal
FROM Est
ORDER BY EmployeeID;

------------------------------------------------------------------------
-- 4) Advertencias para revisión manual (NO se modifican en este script).
------------------------------------------------------------------------
-- 4a) Def-16 vivas cuyo total no cuadra con Buk B ni aun compensando huérfanas completas:
SELECT e.EmployeeID, e.FullName,
       CONVERT(DECIMAL(10,2), MAX(e.SaldoLegalesVencidasBuk)) AS BukB,
       CONVERT(DECIMAL(10,2), SUM(p.EarnedDays)) AS Def16VivaRestante
FROM dbo.Empleados e
JOIN @Alcance a ON a.EmployeeID = e.EmployeeID
JOIN dbo.Vacaciones_Periodos p ON p.EmployeeID = e.EmployeeID
WHERE p.VacationDefinitionID = 16 AND p.EarnedDays > 0 AND p.Compensated = 0
GROUP BY e.EmployeeID, e.FullName
HAVING SUM(p.EarnedDays) <> MAX(e.SaldoLegalesVencidasBuk)
ORDER BY e.EmployeeID;

-- 4b) Solapamientos Def-8 <-> Def-8 (doble cadena de anclas 31-dic/1-ene: 6710, 6843, 6887):
SELECT n1.EmployeeID, n1.PeriodID AS IdA, n2.PeriodID AS IdB,
       n1.PeriodStartDate AS IniA, n1.PeriodEndDate AS FinA, n1.EarnedDays AS DA,
       n2.PeriodStartDate AS IniB, n2.PeriodEndDate AS FinB, n2.EarnedDays AS DB
FROM dbo.Vacaciones_Periodos n1
JOIN @Alcance a ON a.EmployeeID = n1.EmployeeID
JOIN dbo.Vacaciones_Periodos n2
  ON n2.EmployeeID = n1.EmployeeID AND n2.PeriodID > n1.PeriodID
WHERE ISNULL(n1.VacationDefinitionID, 0) <> 16 AND ISNULL(n2.VacationDefinitionID, 0) <> 16
  AND n1.EarnedDays > 0 AND n2.EarnedDays > 0
  AND n1.PeriodStartDate <= n2.PeriodEndDate AND n2.PeriodStartDate <= n1.PeriodEndDate
  AND ABS(DATEDIFF(DAY, n1.PeriodStartDate, n2.PeriodStartDate)) <= 2
  AND ABS(DATEDIFF(DAY, n1.PeriodEndDate,   n2.PeriodEndDate))   <= 2
ORDER BY n1.EmployeeID, n1.PeriodStartDate;

DROP TABLE #Huerfanas;
DROP TABLE #Gemelos;

IF @Simular = 1
    ROLLBACK TRAN;   -- simulación: ninguna fila cambia
ELSE
    COMMIT TRAN;
