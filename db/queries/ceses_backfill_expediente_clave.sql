-- =============================================================================
-- Query:      ceses_backfill_expediente_clave.sql
-- Objetivo:   Diagnóstico y backfill OPCIONAL de CesadoProceso para preservar
--             expedientes históricos importados desde Excel.
-- Autor:      Equipo IBR
-- Fecha:      2026-11-30
-- Aplica a:   SQL Server / Azure SQL Database
-- -----------------------------------------------------------------------------
-- NO EJECUTAR sin backup y sin aprobación del negocio.
-- Este archivo NO es una migración: se ejecuta a mano después de los scripts
-- 70–74 y solo si el negocio aprueba la normalización de expedientes.
-- =============================================================================

SET NOCOUNT ON;

/* -----------------------------------------------------------------------------
   1) Diagnóstico: posibles duplicados por vínculo + fechas.
   Un mismo empleado puede tener varios ceses (reingresos), por eso la clave
   incluye FechaIngreso y FechaCese; NO se usa solo EmployeeID ni DNI.
----------------------------------------------------------------------------- */
SELECT
    EmployeeID,
    FechaIngreso,
    FechaCese,
    COUNT(*) AS Expedientes
FROM dbo.CesadoProceso
WHERE FechaIngreso IS NOT NULL
  AND FechaCese IS NOT NULL
GROUP BY EmployeeID, FechaIngreso, FechaCese
HAVING COUNT(*) > 1
ORDER BY EmployeeID, FechaCese DESC;

/* -----------------------------------------------------------------------------
   2) Diagnóstico: filas sin fotografía laboral (no se pueden deduplicar aún).
----------------------------------------------------------------------------- */
SELECT
    CesadoProcesoID,
    EmployeeID,
    Periodo,
    Origen,
    FechaIngreso,
    FechaCese,
    SeguimientoActivo
FROM dbo.CesadoProceso
WHERE FechaIngreso IS NULL
   OR FechaCese IS NULL
ORDER BY EmployeeID, CesadoProcesoID;

/* -----------------------------------------------------------------------------
   3) Backfill de fotografía laboral desde Empleados (solo si está vacío).
   No pisa valores ya informados.
----------------------------------------------------------------------------- */
UPDATE cp
SET
    FechaIngreso = COALESCE(cp.FechaIngreso, e.HireDate),
    FechaCese    = COALESCE(cp.FechaCese, e.FechaCese),
    CompanyID    = COALESCE(cp.CompanyID, e.CompanyID),
    MotivoCese   = COALESCE(cp.MotivoCese, e.MotivoCese)
FROM dbo.CesadoProceso cp
JOIN dbo.Empleados e ON e.EmployeeID = cp.EmployeeID
WHERE (cp.FechaIngreso IS NULL AND e.HireDate IS NOT NULL)
   OR (cp.FechaCese IS NULL AND e.FechaCese IS NOT NULL)
   OR (cp.CompanyID IS NULL AND e.CompanyID IS NOT NULL)
   OR (cp.MotivoCese IS NULL AND e.MotivoCese IS NOT NULL);

/* -----------------------------------------------------------------------------
   4) Backfill de VinculoLaboralId y ExpedienteClave.
   Solo para expedientes con EmployeeID + FechaIngreso + FechaCese y SOLO si la
   clave calculada es única en este momento. Si hay duplicados, no se escribe
   nada: primero se resuelven con el negocio (sección 5).
   SHA-256 de: EmployeeID | FechaIngreso | FechaCese | CompanyID.
----------------------------------------------------------------------------- */
;WITH Base AS
(
    SELECT
        CesadoProcesoID,
        EmployeeID,
        FechaIngreso,
        FechaCese,
        CompanyID,
        CONVERT(NVARCHAR(80), CONCAT(
            'BUK:',
            CONVERT(NVARCHAR(20), EmployeeID),
            ':',
            CONVERT(CHAR(10), FechaIngreso, 23))) AS VinculoCalculado,
        CONVERT(CHAR(64), HASHBYTES(
            'SHA2_256',
            CONCAT(
                CONVERT(NVARCHAR(20), EmployeeID), '|',
                CONVERT(CHAR(10), FechaIngreso, 23), '|',
                CONVERT(CHAR(10), FechaCese, 23), '|',
                CONVERT(NVARCHAR(20), ISNULL(CompanyID, 0)))), 2) AS ClaveCalculada
    FROM dbo.CesadoProceso
    WHERE EmployeeID IS NOT NULL
      AND FechaIngreso IS NOT NULL
      AND FechaCese IS NOT NULL
      AND ExpedienteClave IS NULL
),
Conteo AS
(
    SELECT *,
           COUNT(*) OVER (PARTITION BY ClaveCalculada) AS Repeticiones
    FROM Base
)
UPDATE cp
SET
    VinculoLaboralId = c.VinculoCalculado,
    ExpedienteClave = c.ClaveCalculada
FROM dbo.CesadoProceso cp
JOIN Conteo c ON c.CesadoProcesoID = cp.CesadoProcesoID
WHERE c.Repeticiones = 1;

/* -----------------------------------------------------------------------------
   5) Diagnóstico posterior: duplicados exactos de ExpedienteClave.
   Si aparece más de una fila, NO borrar: revisar con el negocio y decidir cuál
   es el expediente vigente. La aplicación debe marcar el resto como Anulado
   y registrar el motivo en CesadoProcesoHistorial.
----------------------------------------------------------------------------- */
SELECT
    ExpedienteClave,
    COUNT(*) AS Filas,
    MIN(CesadoProcesoID) AS PrimerCesadoProcesoID,
    MAX(CesadoProcesoID) AS UltimoCesadoProcesoID
FROM dbo.CesadoProceso
WHERE ExpedienteClave IS NOT NULL
GROUP BY ExpedienteClave
HAVING COUNT(*) > 1;

/* -----------------------------------------------------------------------------
   6) Plantilla OPCIONAL para desactivar duplicados (NO ejecutar a ciegas).
   Reemplazar <CesadoProcesoID> por el expediente que el negocio decida anular.
----------------------------------------------------------------------------- */
-- UPDATE dbo.CesadoProceso
-- SET SeguimientoActivo = 0,
--     EstadoGeneral = N'Anulado',
--     DesactivadoEl = SYSUTCDATETIME(),
--     DesactivadoPor = N'Backfill ExpedienteClave',
--     MotivoDesactivacion = N'Duplicado del expediente <CesadoProcesoID>'
-- WHERE CesadoProcesoID = <CesadoProcesoID>;
