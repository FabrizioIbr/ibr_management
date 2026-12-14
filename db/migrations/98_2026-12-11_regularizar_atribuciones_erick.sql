-- Regularización manual focalizada de solicitudes Buk de Erick Escalante.
-- Dry-run por defecto: establecer @Aplicar = 1 solo después de revisar el resultado del motor
-- y confirmar que ambas solicitudes siguen pendientes y que cada alternativa es única (Flexible).
-- No se ejecuta desde la aplicación y no modifica Ledger ni solicitudes en Buk.
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @Aplicar bit = 0;
DECLARE @EmployeeID int = 6887;
DECLARE @EarningPeriodID nvarchar(80) = N'2025-2026';
DECLARE @Ahora datetime2(0) = SYSUTCDATETIME();
DECLARE @FilasInsertadas int = 0;

DECLARE @Solicitudes table (VacationID int NOT NULL PRIMARY KEY);
INSERT INTO @Solicitudes (VacationID) VALUES (34350), (37584);

;WITH Planes AS
(
    SELECT p.ID AS PlanID, p.EmployeeID, p.SolicitudID, p.FechaInicioPropuesta,
           p.FechaFinPropuesta, p.DiasPropuestos,
           COUNT(*) OVER (PARTITION BY p.SolicitudID) AS PlanesCoincidentes
    FROM dbo.Planificacion_Vacaciones AS p
    INNER JOIN @Solicitudes AS s ON s.VacationID = p.SolicitudID
    WHERE p.EmployeeID = @EmployeeID
      AND p.DeletedAt IS NULL
      AND p.Origen = N'BukIncorporado'
), Candidatos AS
(
    SELECT r.VacationID, r.EmployeeID, r.StartDate, r.EndDate, r.CalendarDays,
           p.PlanID, pol.VinculoLaboralId, pol.EarningPeriodId,
           COUNT(pol.EmployeeID) OVER (PARTITION BY r.VacationID) AS PoliticasCoincidentes
    FROM @Solicitudes AS s
    INNER JOIN dbo.Solicitudes_Vacaciones AS r ON r.VacationID = s.VacationID
    INNER JOIN Planes AS p ON p.SolicitudID = r.VacationID
    INNER JOIN dbo.Vacaciones_Fraccionamiento_Politica AS pol
        ON pol.EmployeeID = r.EmployeeID
       AND pol.EarningPeriodId = @EarningPeriodID
    WHERE r.EmployeeID = @EmployeeID
      AND ISNULL(r.RequiereAuditoria, 0) = 0
      AND LOWER(LTRIM(RTRIM(r.Status))) IN (N'submitted', N'pre_approved')
      AND r.CalendarDays = 1
      AND p.PlanesCoincidentes = 1
      AND p.FechaInicioPropuesta = r.StartDate
      AND p.FechaFinPropuesta = r.EndDate
      AND p.DiasPropuestos = r.CalendarDays
), Elegibles AS
(
    SELECT c.*
    FROM Candidatos AS c
    WHERE c.PoliticasCoincidentes = 1
      AND NOT EXISTS
      (
          SELECT 1 FROM dbo.Vacaciones_Fraccionamiento_Atribucion AS a
          WHERE a.EmployeeID = c.EmployeeID
            AND a.VinculoLaboralId = c.VinculoLaboralId
            AND a.EarningPeriodId = c.EarningPeriodId
            AND ((a.OrigenTipo = N'Planificacion' AND a.OrigenID = c.PlanID)
              OR (a.OrigenTipo = N'Solicitud' AND a.OrigenID = c.VacationID))
      )
)
SELECT s.VacationID,
       CASE
           WHEN e.VacationID IS NOT NULL THEN N'Única alternativa válida: Flexible / 1 día'
           WHEN EXISTS (SELECT 1 FROM dbo.Vacaciones_Fraccionamiento_Atribucion a
                        WHERE (a.OrigenTipo = N'Planificacion' AND a.OrigenID = p.PlanID)
                           OR (a.OrigenTipo = N'Solicitud' AND a.OrigenID = s.VacationID))
               THEN N'Ya tiene atribución; no se modifica'
           WHEN r.VacationID IS NULL THEN N'Solicitud ausente o pertenece a otro colaborador'
           WHEN LOWER(LTRIM(RTRIM(r.Status))) NOT IN (N'submitted', N'pre_approved')
               THEN N'No pendiente; requiere revisión y trazabilidad'
           WHEN p.PlanID IS NULL THEN N'Sin plan Buk incorporado único; requiere revisión'
           ELSE N'Identidad, política, fechas o alternativa ambiguas; requiere revisión'
       END AS Diagnostico,
       e.PlanID, e.VinculoLaboralId, e.EarningPeriodId
INTO #DiagnosticoRegularizacion
FROM @Solicitudes AS s
LEFT JOIN dbo.Solicitudes_Vacaciones AS r ON r.VacationID = s.VacationID
LEFT JOIN Planes AS p ON p.SolicitudID = s.VacationID AND p.PlanesCoincidentes = 1
LEFT JOIN Elegibles AS e ON e.VacationID = s.VacationID;

SELECT VacationID, Diagnostico, PlanID, VinculoLaboralId, EarningPeriodId
FROM #DiagnosticoRegularizacion
ORDER BY VacationID;

IF @Aplicar = 1
BEGIN
    IF (SELECT COUNT(*) FROM #DiagnosticoRegularizacion) <> 2
       OR EXISTS (SELECT 1 FROM #DiagnosticoRegularizacion
                  WHERE Diagnostico NOT IN
                      (N'Única alternativa válida: Flexible / 1 día', N'Ya tiene atribución; no se modifica'))
        THROW 51000, 'Regularización cancelada: no hay dos candidatos unívocos. Revisar el diagnóstico antes de aplicar.', 1;

    BEGIN TRANSACTION;

    INSERT INTO dbo.Vacaciones_Fraccionamiento_Atribucion
        (EmployeeID, VinculoLaboralId, EarningPeriodId, OrigenTipo, OrigenID,
         Bloque, Dias, Atribucion, EvidenciaJson, CreadoEl)
    SELECT @EmployeeID, d.VinculoLaboralId, d.EarningPeriodId,
           N'Planificacion', d.PlanID, N'Flexible', 1, N'Inferida',
           CONCAT(N'[{"period":"', d.EarningPeriodId,
                  N'","startDate":"', CONVERT(nvarchar(10), r.StartDate, 23),
                  N'","endDate":"', CONVERT(nvarchar(10), r.EndDate, 23),
                  N'","days":1,"block":2,"regularization":"Buk request ',
                  d.VacationID, N'"}]'), @Ahora
    FROM #DiagnosticoRegularizacion AS d
    INNER JOIN dbo.Solicitudes_Vacaciones AS r ON r.VacationID = d.VacationID
    WHERE d.Diagnostico = N'Única alternativa válida: Flexible / 1 día'
      AND NOT EXISTS
      (
          SELECT 1 FROM dbo.Vacaciones_Fraccionamiento_Atribucion AS a
          WHERE a.EmployeeID = @EmployeeID
            AND a.VinculoLaboralId = d.VinculoLaboralId
            AND a.EarningPeriodId = d.EarningPeriodId
            AND a.OrigenTipo = N'Planificacion' AND a.OrigenID = d.PlanID
            AND a.Bloque = N'Flexible'
      );

    SET @FilasInsertadas = @@ROWCOUNT;
    COMMIT TRANSACTION;
    SELECT N'Atribuciones insertadas' AS Resultado, @FilasInsertadas AS Filas;
END;
ELSE
    PRINT N'Dry-run: no se realizaron escrituras. Revisar el diagnóstico y cambiar @Aplicar a 1 para aplicar manualmente.';

DROP TABLE #DiagnosticoRegularizacion;
