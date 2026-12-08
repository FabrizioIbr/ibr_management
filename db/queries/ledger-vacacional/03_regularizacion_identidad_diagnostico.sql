/* ============================================================================
   Vacaciones_LedgerFinal - Diagnóstico de identidad incompleta.

   SOLO LECTURA. No actualiza datos.

   Universo: filas vigentes con VinculoLaboralId o EarningPeriodId nulos.

   Fuentes canónicas consultadas:
     - Vacaciones_Movimientos.VinculoLaboralId / EarningPeriodId / OpeningRunId
     - Empleados.HireDate / FechaCese
     - EmpleadoPeriodos.HireDateAnterior / FechaCese / VinculoLaboralId
     - Vacaciones_LedgerFinal_Temp (snapshot de staging de la apertura)

   Tablas y columnas verificadas contra el esquema:
     - dbo.Vacaciones_LedgerFinal
     - dbo.Vacaciones_Movimientos
     - dbo.Empleados
     - dbo.EmpleadoPeriodos
     - dbo.Vacaciones_LedgerFinal_Temp

   La tabla de asignaciones es dbo.Solicitud_Asignaciones. Este script no la
   modifica ni depende de ella.

   OpeningRunId:
     No se propone por procedencia de movimientos. Un movimiento de apertura
     acredita procedencia contable, no necesariamente la procedencia de la
     fila proyectada. Solo se reporta evidencia, sin propuesta de cambio.
   ========================================================================== */
SET NOCOUNT ON;

IF OBJECT_ID('tempdb..#Incompletos') IS NOT NULL DROP TABLE #Incompletos;
IF OBJECT_ID('tempdb..#Links') IS NOT NULL DROP TABLE #Links;
IF OBJECT_ID('tempdb..#VinculoFuentes') IS NOT NULL DROP TABLE #VinculoFuentes;
IF OBJECT_ID('tempdb..#EarningFuentes') IS NOT NULL DROP TABLE #EarningFuentes;
IF OBJECT_ID('tempdb..#OpeningEvidencia') IS NOT NULL DROP TABLE #OpeningEvidencia;
IF OBJECT_ID('tempdb..#VinculoAgg') IS NOT NULL DROP TABLE #VinculoAgg;
IF OBJECT_ID('tempdb..#EarningAgg') IS NOT NULL DROP TABLE #EarningAgg;

SELECT
    l.LedgerID,
    l.EmployeeID,
    l.Periodo,
    l.Tipo,
    l.InicioPeriodo,
    l.FinPeriodo,
    l.VinculoLaboralId,
    l.EarningPeriodId,
    l.OpeningRunId,
    e.HireDate,
    e.FechaCese,
    e.Status
INTO #Incompletos
FROM dbo.Vacaciones_LedgerFinal l
INNER JOIN dbo.Empleados e ON e.EmployeeID = l.EmployeeID
WHERE l.EsVigente = 1
  AND (l.VinculoLaboralId IS NULL OR l.EarningPeriodId IS NULL);

/* Vínculo vigente + vínculos históricos. */
SELECT
    e.EmployeeID,
    CONCAT('BUK:', CONVERT(varchar(20), e.EmployeeID), ':', CONVERT(varchar(10), e.HireDate, 23)) AS VinculoLaboralId,
    e.HireDate AS StartDate,
    e.FechaCese AS EndDate,
    'EmpleadoActual' AS Fuente
INTO #Links
FROM dbo.Empleados e
WHERE e.HireDate IS NOT NULL;

INSERT INTO #Links (EmployeeID, VinculoLaboralId, StartDate, EndDate, Fuente)
SELECT
    ep.EmployeeID,
    COALESCE(
        NULLIF(LTRIM(RTRIM(ep.VinculoLaboralId)), ''),
        CONCAT('BUK:', CONVERT(varchar(20), ep.EmployeeID), ':', CONVERT(varchar(10), ep.HireDateAnterior, 23))
    ),
    ep.HireDateAnterior,
    ep.FechaCese,
    'EmpleadoPeriodos'
FROM dbo.EmpleadoPeriodos ep
WHERE ep.HireDateAnterior IS NOT NULL;

CREATE TABLE #VinculoFuentes
(
    LedgerID          int           NOT NULL,
    VinculoLaboralId  nvarchar(80)  NOT NULL,
    Fuente            varchar(30)   NOT NULL,
    Compatibilidad    varchar(20)   NOT NULL
);

/* Evidencia por vínculo laboral + período completo.
   Se exige que el período del Ledger caiga dentro del vínculo. Si el período
   termina después del cese, se conserva como PARCIAL_CESE para revisión, no
   como coincidencia automática. */
INSERT INTO #VinculoFuentes (LedgerID, VinculoLaboralId, Fuente, Compatibilidad)
SELECT DISTINCT
    i.LedgerID,
    k.VinculoLaboralId,
    k.Fuente,
    CASE
        WHEN pe.PeriodEnd <= COALESCE(k.EndDate, CONVERT(date, '9999-12-31')) THEN 'COMPLETA'
        ELSE 'PARCIAL_CESE'
    END
FROM #Incompletos i
INNER JOIN #Links k ON k.EmployeeID = i.EmployeeID
CROSS APPLY (SELECT TRY_CONVERT(int, LEFT(i.Periodo, 4)) AS StartYear) y
CROSS APPLY (
    SELECT CASE
               WHEN i.InicioPeriodo IS NOT NULL THEN i.InicioPeriodo
               WHEN y.StartYear IS NOT NULL
                    THEN DATEADD(YEAR, y.StartYear - YEAR(k.StartDate), k.StartDate)
           END AS PeriodStart
) ps
CROSS APPLY (
    SELECT CASE
               WHEN i.FinPeriodo IS NOT NULL THEN i.FinPeriodo
               WHEN ps.PeriodStart IS NOT NULL
                    THEN DATEADD(DAY, -1, DATEADD(YEAR, 1, ps.PeriodStart))
           END AS PeriodEnd
) pe
WHERE ps.PeriodStart IS NOT NULL
  AND pe.PeriodEnd IS NOT NULL
  AND ps.PeriodStart >= k.StartDate
  AND ps.PeriodStart <= COALESCE(k.EndDate, CONVERT(date, '9999-12-31'));

/* Evidencia directa desde Vacaciones_Movimientos. */
INSERT INTO #VinculoFuentes (LedgerID, VinculoLaboralId, Fuente, Compatibilidad)
SELECT DISTINCT
    i.LedgerID,
    LTRIM(RTRIM(m.VinculoLaboralId)),
    'Movimiento',
    'DIRECTA'
FROM #Incompletos i
INNER JOIN dbo.Vacaciones_Movimientos m
    ON m.EmployeeID = i.EmployeeID
   AND m.Estado = 'Vigente'
   AND (m.Periodo = i.Periodo OR m.EarningPeriodId = i.Periodo)
   AND m.VinculoLaboralId IS NOT NULL
   AND LTRIM(RTRIM(m.VinculoLaboralId)) <> '';

/* Evidencia desde el staging original de la apertura, si existe. */
IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal_Temp', N'U') IS NOT NULL
BEGIN
    EXEC N'
        INSERT INTO #VinculoFuentes (LedgerID, VinculoLaboralId, Fuente, Compatibilidad)
        SELECT DISTINCT
            i.LedgerID,
            LTRIM(RTRIM(t.VinculoLaboralId)),
            ''LedgerTemp'',
            ''DIRECTA''
        FROM #Incompletos i
        INNER JOIN dbo.Vacaciones_LedgerFinal_Temp t
            ON t.OpeningRunId = i.OpeningRunId
           AND t.EmployeeID = i.EmployeeID
           AND t.Periodo = i.Periodo
           AND t.Tipo = i.Tipo
        WHERE i.OpeningRunId IS NOT NULL
          AND t.VinculoLaboralId IS NOT NULL
          AND LTRIM(RTRIM(t.VinculoLaboralId)) <> '''';';
END;

SELECT
    LedgerID,
    COUNT(DISTINCT VinculoLaboralId) AS VinculosDistintos,
    COUNT(DISTINCT Fuente) AS FuentesDistintas,
    MIN(VinculoLaboralId) AS VinculoPropuesto,
    MAX(CASE WHEN Compatibilidad = 'PARCIAL_CESE' THEN 1 ELSE 0 END) AS TieneCeseParcial,
    MAX(CASE WHEN Compatibilidad = 'COMPLETA' THEN 1 ELSE 0 END) AS TieneCompleta
INTO #VinculoAgg
FROM #VinculoFuentes
GROUP BY LedgerID;

/* EarningPeriodId desde movimientos. */
CREATE TABLE #EarningFuentes
(
    LedgerID         int           NOT NULL,
    EarningPeriodId  nvarchar(40)  NOT NULL,
    Fuente           varchar(30)   NOT NULL
);

INSERT INTO #EarningFuentes (LedgerID, EarningPeriodId, Fuente)
SELECT DISTINCT
    i.LedgerID,
    LTRIM(RTRIM(m.EarningPeriodId)),
    'Movimiento'
FROM #Incompletos i
INNER JOIN dbo.Vacaciones_Movimientos m
    ON m.EmployeeID = i.EmployeeID
   AND m.Estado = 'Vigente'
   AND (m.Periodo = i.Periodo OR m.EarningPeriodId = i.Periodo)
   AND m.EarningPeriodId IS NOT NULL
   AND LTRIM(RTRIM(m.EarningPeriodId)) <> '';

IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal_Temp', N'U') IS NOT NULL
BEGIN
    EXEC N'
        INSERT INTO #EarningFuentes (LedgerID, EarningPeriodId, Fuente)
        SELECT DISTINCT
            i.LedgerID,
            LTRIM(RTRIM(t.EarningPeriodId)),
            ''LedgerTemp''
        FROM #Incompletos i
        INNER JOIN dbo.Vacaciones_LedgerFinal_Temp t
            ON t.OpeningRunId = i.OpeningRunId
           AND t.EmployeeID = i.EmployeeID
           AND t.Periodo = i.Periodo
           AND t.Tipo = i.Tipo
        WHERE i.OpeningRunId IS NOT NULL
          AND t.EarningPeriodId IS NOT NULL
          AND LTRIM(RTRIM(t.EarningPeriodId)) <> '''';';
END;

SELECT
    LedgerID,
    COUNT(DISTINCT EarningPeriodId) AS EarningDistintos,
    COUNT(DISTINCT Fuente) AS FuentesDistintas,
    MIN(EarningPeriodId) AS EarningPropuesto
INTO #EarningAgg
FROM #EarningFuentes
GROUP BY LedgerID;

/* Evidencia de OpeningRunId: solo informativa, sin propuesta. */
SELECT
    i.LedgerID,
    COUNT(DISTINCT m.OpeningRunId) AS OpeningEvidenciasDistintas,
    MIN(m.OpeningRunId) AS OpeningEvidenciaMinima
INTO #OpeningEvidencia
FROM #Incompletos i
INNER JOIN dbo.Vacaciones_Movimientos m
    ON m.EmployeeID = i.EmployeeID
   AND m.Estado = 'Vigente'
   AND (m.Periodo = i.Periodo OR m.EarningPeriodId = i.Periodo)
   AND m.OpeningRunId IS NOT NULL
   AND m.SourceSystem = 'Opening'
GROUP BY i.LedgerID;

/* Detalle. No contiene ninguna sentencia de actualización. */
SELECT
    i.LedgerID,
    i.EmployeeID,
    i.Periodo,
    i.Tipo,
    i.InicioPeriodo,
    i.FinPeriodo,
    i.VinculoLaboralId AS VinculoActual,
    i.EarningPeriodId AS EarningActual,
    i.OpeningRunId AS OpeningActual,
    i.HireDate,
    i.FechaCese,
    i.Status,
    CASE
        WHEN i.VinculoLaboralId IS NOT NULL AND v.VinculosDistintos > 1
            THEN 'CONFLICTO_FUENTES'
        WHEN i.VinculoLaboralId IS NOT NULL
             AND v.VinculosDistintos IS NOT NULL
             AND NOT EXISTS (
                 SELECT 1
                 FROM #VinculoFuentes f
                 WHERE f.LedgerID = i.LedgerID
                   AND f.VinculoLaboralId = i.VinculoLaboralId
             )
            THEN 'CONFLICTO_IDENTIDAD_EXISTENTE'
        WHEN i.VinculoLaboralId IS NOT NULL
            THEN 'YA_PRESENTE'
        WHEN v.VinculosDistintos = 1 AND v.TieneCeseParcial = 1 AND v.TieneCompleta = 0
            THEN 'UNICO_CON_CESE'
        WHEN v.VinculosDistintos = 1 AND v.FuentesDistintas > 1
            THEN 'UNICO_CONSISTENTE'
        WHEN v.VinculosDistintos = 1
            THEN 'UNICO'
        WHEN v.VinculosDistintos > 1 AND v.FuentesDistintas > 1
            THEN 'CONFLICTO_FUENTES'
        WHEN v.VinculosDistintos > 1
            THEN 'AMBIGUO'
        ELSE 'SIN_EVIDENCIA'
    END AS ClasificacionVinculo,
    CASE
        WHEN i.VinculoLaboralId IS NULL
             AND v.VinculosDistintos = 1
            THEN v.VinculoPropuesto
        ELSE NULL
    END AS VinculoPropuesto,
    CASE
        WHEN i.EarningPeriodId IS NOT NULL AND e.EarningDistintos > 1
            THEN 'CONFLICTO_FUENTES'
        WHEN i.EarningPeriodId IS NOT NULL
             AND e.EarningDistintos IS NOT NULL
             AND NOT EXISTS (
                 SELECT 1
                 FROM #EarningFuentes f
                 WHERE f.LedgerID = i.LedgerID
                   AND f.EarningPeriodId = i.EarningPeriodId
             )
            THEN 'CONFLICTO_IDENTIDAD_EXISTENTE'
        WHEN i.EarningPeriodId IS NOT NULL
            THEN 'YA_PRESENTE'
        WHEN e.EarningDistintos = 1 AND e.FuentesDistintas > 1
            THEN 'UNICO_CONSISTENTE'
        WHEN e.EarningDistintos = 1
            THEN 'UNICO'
        WHEN e.EarningDistintos > 1 AND e.FuentesDistintas > 1
            THEN 'CONFLICTO_FUENTES'
        WHEN e.EarningDistintos > 1
            THEN 'AMBIGUO'
        WHEN e.EarningDistintos IS NULL
             AND NULLIF(LTRIM(RTRIM(i.Periodo)), '') IS NOT NULL
            THEN 'FALLBACK_PERIODO'
        ELSE 'SIN_EVIDENCIA'
    END AS ClasificacionEarning,
    CASE
        WHEN i.EarningPeriodId IS NULL
             AND e.EarningDistintos = 1
            THEN e.EarningPropuesto
        WHEN i.EarningPeriodId IS NULL
             AND e.EarningDistintos IS NULL
             AND NULLIF(LTRIM(RTRIM(i.Periodo)), '') IS NOT NULL
            THEN i.Periodo
        ELSE NULL
    END AS EarningPropuesto,
    v.VinculosDistintos,
    v.FuentesDistintas AS VinculoFuentesDistintas,
    v.TieneCeseParcial,
    v.TieneCompleta,
    e.EarningDistintos,
    e.FuentesDistintas AS EarningFuentesDistintas,
    o.OpeningEvidenciasDistintas,
    o.OpeningEvidenciaMinima,
    'No se propone OpeningRunId: la procedencia de movimientos no acredita la procedencia de la fila.' AS NotaOpening
FROM #Incompletos i
LEFT JOIN #VinculoAgg v ON v.LedgerID = i.LedgerID
LEFT JOIN #EarningAgg e ON e.LedgerID = i.LedgerID
LEFT JOIN #OpeningEvidencia o ON o.LedgerID = i.LedgerID
ORDER BY i.EmployeeID, i.Periodo, i.Tipo, i.LedgerID;

/* Resumen de vínculo. */
SELECT
    ClasificacionVinculo,
    COUNT_BIG(*) AS Filas
FROM (
    SELECT
        i.LedgerID,
        CASE
            WHEN i.VinculoLaboralId IS NOT NULL AND v.VinculosDistintos > 1
                THEN 'CONFLICTO_FUENTES'
            WHEN i.VinculoLaboralId IS NOT NULL
                 AND v.VinculosDistintos IS NOT NULL
                 AND NOT EXISTS (
                     SELECT 1
                     FROM #VinculoFuentes f
                     WHERE f.LedgerID = i.LedgerID
                       AND f.VinculoLaboralId = i.VinculoLaboralId
                 )
                THEN 'CONFLICTO_IDENTIDAD_EXISTENTE'
            WHEN i.VinculoLaboralId IS NOT NULL
                THEN 'YA_PRESENTE'
            WHEN v.VinculosDistintos = 1 AND v.TieneCeseParcial = 1 AND v.TieneCompleta = 0
                THEN 'UNICO_CON_CESE'
            WHEN v.VinculosDistintos = 1 AND v.FuentesDistintas > 1
                THEN 'UNICO_CONSISTENTE'
            WHEN v.VinculosDistintos = 1
                THEN 'UNICO'
            WHEN v.VinculosDistintos > 1 AND v.FuentesDistintas > 1
                THEN 'CONFLICTO_FUENTES'
            WHEN v.VinculosDistintos > 1
                THEN 'AMBIGUO'
            ELSE 'SIN_EVIDENCIA'
        END AS ClasificacionVinculo
    FROM #Incompletos i
    LEFT JOIN #VinculoAgg v ON v.LedgerID = i.LedgerID
) x
GROUP BY ClasificacionVinculo
ORDER BY ClasificacionVinculo;

/* Resumen de EarningPeriodId. */
SELECT
    ClasificacionEarning,
    COUNT_BIG(*) AS Filas
FROM (
    SELECT
        i.LedgerID,
        CASE
            WHEN i.EarningPeriodId IS NOT NULL AND e.EarningDistintos > 1
                THEN 'CONFLICTO_FUENTES'
            WHEN i.EarningPeriodId IS NOT NULL
                 AND e.EarningDistintos IS NOT NULL
                 AND NOT EXISTS (
                     SELECT 1
                     FROM #EarningFuentes f
                     WHERE f.LedgerID = i.LedgerID
                       AND f.EarningPeriodId = i.EarningPeriodId
                 )
                THEN 'CONFLICTO_IDENTIDAD_EXISTENTE'
            WHEN i.EarningPeriodId IS NOT NULL
                THEN 'YA_PRESENTE'
            WHEN e.EarningDistintos = 1 AND e.FuentesDistintas > 1
                THEN 'UNICO_CONSISTENTE'
            WHEN e.EarningDistintos = 1
                THEN 'UNICO'
            WHEN e.EarningDistintos > 1 AND e.FuentesDistintas > 1
                THEN 'CONFLICTO_FUENTES'
            WHEN e.EarningDistintos > 1
                THEN 'AMBIGUO'
            WHEN e.EarningDistintos IS NULL
                 AND NULLIF(LTRIM(RTRIM(i.Periodo)), '') IS NOT NULL
                THEN 'FALLBACK_PERIODO'
            ELSE 'SIN_EVIDENCIA'
        END AS ClasificacionEarning
    FROM #Incompletos i
    LEFT JOIN #EarningAgg e ON e.LedgerID = i.LedgerID
) x
GROUP BY ClasificacionEarning
ORDER BY ClasificacionEarning;

/* Filas que no deben actualizarse automáticamente. */
SELECT
    i.LedgerID,
    i.EmployeeID,
    i.Periodo,
    i.Tipo,
    i.VinculoLaboralId AS VinculoActual,
    i.EarningPeriodId AS EarningActual,
    v.VinculosDistintos,
    v.FuentesDistintas AS VinculoFuentesDistintas,
    e.EarningDistintos,
    e.FuentesDistintas AS EarningFuentesDistintas
FROM #Incompletos i
LEFT JOIN #VinculoAgg v ON v.LedgerID = i.LedgerID
LEFT JOIN #EarningAgg e ON e.LedgerID = i.LedgerID
WHERE (i.VinculoLaboralId IS NOT NULL
       AND v.VinculosDistintos IS NOT NULL
       AND NOT EXISTS (
           SELECT 1
           FROM #VinculoFuentes f
           WHERE f.LedgerID = i.LedgerID
             AND f.VinculoLaboralId = i.VinculoLaboralId
       ))
   OR (i.EarningPeriodId IS NOT NULL
       AND e.EarningDistintos IS NOT NULL
       AND NOT EXISTS (
           SELECT 1
           FROM #EarningFuentes f
           WHERE f.LedgerID = i.LedgerID
             AND f.EarningPeriodId = i.EarningPeriodId
       ))
   OR v.VinculosDistintos > 1
   OR (v.TieneCeseParcial = 1 AND v.TieneCompleta = 0)
   OR e.EarningDistintos > 1
ORDER BY i.EmployeeID, i.Periodo, i.Tipo, i.LedgerID;

/* ============================================================================
   Propuesta de regularización (NO ejecutar en este script).

   Reglas sugeridas:
     1. Conservar VinculoLaboralId y EarningPeriodId existentes.
     2. Actualizar VinculoLaboralId solo cuando la fila no tenga valor y la
        clasificación sea UNICO, UNICO_CONSISTENTE o UNICO_CON_CESE.
        UNICO_CON_CESE requiere aprobación funcional.
     3. Actualizar EarningPeriodId solo en UNICO o UNICO_CONSISTENTE.
        FALLBACK_PERIODO requiere aprobación funcional.
     4. AMBIGUO, CONFLICTO_FUENTES, CONFLICTO_IDENTIDAD_EXISTENTE y
        SIN_EVIDENCIA no se actualizan.
     5. OpeningRunId no se actualiza en este proceso.
   ========================================================================== */
