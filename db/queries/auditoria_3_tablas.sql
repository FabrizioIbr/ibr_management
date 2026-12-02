-- Auditoría de las 3 tablas del flujo:
--   Solicitudes_Vacaciones -> Vacaciones_Movimientos -> Solicitud_Asignaciones
--
-- Separa dos cosas:
--   PENDIENTE = solicitud aprobada que todavía no tiene Goce (trabajo normal de mapeo)
--   DESCUADRE = ya existe un Goce y algo no cuadra (esto sí es un error)
--
-- @EmployeeID = NULL audita todo. Si quieres revisar a los 57, pásame sus IDs
-- y se agrega el filtro; o ejecuta con un ID específico.

DECLARE @EmployeeID INT = NULL;

WITH EmpleadosConSolicitud AS (
    SELECT DISTINCT EmployeeID
    FROM Solicitudes_Vacaciones
),
Solicitudes AS (
    SELECT s.*
    FROM Solicitudes_Vacaciones s
    JOIN EmpleadosConSolicitud e ON e.EmployeeID = s.EmployeeID
    WHERE @EmployeeID IS NULL OR s.EmployeeID = @EmployeeID
),
Goces AS (
    SELECT m.*
    FROM Vacaciones_Movimientos m
    JOIN EmpleadosConSolicitud e ON e.EmployeeID = m.EmployeeID
    WHERE m.TipoMovimiento = 'Goce'
      AND m.Estado = 'Vigente'
      AND (@EmployeeID IS NULL OR m.EmployeeID = @EmployeeID)
),
Asignaciones AS (
    SELECT a.*
    FROM Solicitud_Asignaciones a
    JOIN Goces g ON g.MovimientoID = a.MovimientoID
),
Problemas AS (
    -- Pendiente: solicitud aprobada sin Goce. No es un descuadre; es trabajo por hacer.
    SELECT s.EmployeeID, s.VacationID, 'PENDIENTE' AS Severidad, 'SolicitudSinGoce' AS Problema,
           CONCAT('Solicitud ', s.VacationID, ' aprobada con ', s.CalendarDays,
                  ' días y sin Goce vigente.') AS Detalle
    FROM Solicitudes s
    WHERE s.Status = 'approved'
      AND s.RequiereAuditoria = 0
      AND NOT EXISTS (
          SELECT 1 FROM Goces g
          WHERE g.EmployeeID = s.EmployeeID
            AND g.ReferenciaTipo = 'Solicitud'
            AND g.ReferenciaID = s.VacationID)

    UNION ALL
    -- Una solicitud no puede tener dos Goces vigentes.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceDuplicado',
           CONCAT('La solicitud ', g.ReferenciaID, ' tiene ', COUNT(*), ' Goces vigentes.')
    FROM Goces g
    WHERE g.ReferenciaTipo = 'Solicitud' AND g.ReferenciaID IS NOT NULL
    GROUP BY g.EmployeeID, g.ReferenciaID
    HAVING COUNT(*) > 1

    UNION ALL
    -- Todo Goce debe tener su detalle en Solicitud_Asignaciones.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSinAsignacion',
           CONCAT('El Goce #', g.MovimientoID, ' no tiene Solicitud_Asignaciones.')
    FROM Goces g
    WHERE NOT EXISTS (
        SELECT 1 FROM Asignaciones a WHERE a.MovimientoID = g.MovimientoID)

    UNION ALL
    -- La suma de asignaciones debe ser igual a los días negativos del Goce.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'AsignacionDescuadrada',
           CONCAT('Goce #', g.MovimientoID, ' tiene ', -g.Dias,
                  ' días y sus asignaciones suman ', ISNULL(x.Total, 0), '.')
    FROM Goces g
    OUTER APPLY (
        SELECT SUM(a.Dias) AS Total
        FROM Asignaciones a
        WHERE a.MovimientoID = g.MovimientoID) x
    WHERE ABS(ISNULL(x.Total, 0) + g.Dias) > 0.01

    UNION ALL
    -- Todo Goce debe apuntar a una solicitud aprobada.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSinSolicitudAprobada',
           CONCAT('El Goce #', g.MovimientoID, ' no apunta a una solicitud aprobada.')
    FROM Goces g
    WHERE g.ReferenciaTipo IS NULL
       OR g.ReferenciaTipo <> 'Solicitud'
       OR g.ReferenciaID IS NULL
       OR NOT EXISTS (
           SELECT 1 FROM Solicitudes s
           WHERE s.VacationID = g.ReferenciaID AND s.Status = 'approved')

    UNION ALL
    -- El Goce debe tener exactamente los días de la solicitud.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'DiasGoceNoCoinciden',
           CONCAT('Goce #', g.MovimientoID, ' tiene ', -g.Dias,
                  ' días y la solicitud ', s.VacationID, ' tiene ', s.CalendarDays, '.')
    FROM Goces g
    JOIN Solicitudes s ON s.VacationID = g.ReferenciaID
    WHERE ABS(-g.Dias - s.CalendarDays) > 0.01

    UNION ALL
    -- El Goce siempre resta.
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSignoIncorrecto',
           CONCAT('El Goce #', g.MovimientoID, ' debería ser negativo y tiene ', g.Dias, '.')
    FROM Goces g
    WHERE g.Dias >= 0

    UNION ALL
    -- Una asignación solo puede colgar de un Goce vigente.
    SELECT m.EmployeeID, a.VacationID, 'DESCUADRE', 'AsignacionSinGoce',
           CONCAT('La asignación #', a.AsignacionID, ' apunta al movimiento #',
                  a.MovimientoID, ' que no es un Goce vigente.')
    FROM Solicitud_Asignaciones a
    JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
    WHERE m.TipoMovimiento <> 'Goce' OR m.Estado <> 'Vigente'

    UNION ALL
    -- Los días de la asignación son una magnitud positiva.
    SELECT a.VacationID, a.VacationID, 'DESCUADRE', 'AsignacionDiasInvalidos',
           CONCAT('La asignación #', a.AsignacionID, ' tiene días ', a.Dias, '.')
    FROM Solicitud_Asignaciones a
    WHERE a.Dias <= 0
)
SELECT Severidad, COUNT(*) AS Problemas, COUNT(DISTINCT EmployeeID) AS Empleados
FROM Problemas
GROUP BY Severidad
ORDER BY Severidad;

WITH EmpleadosConSolicitud AS (
    SELECT DISTINCT EmployeeID
    FROM Solicitudes_Vacaciones
),
Solicitudes AS (
    SELECT s.*
    FROM Solicitudes_Vacaciones s
    JOIN EmpleadosConSolicitud e ON e.EmployeeID = s.EmployeeID
    WHERE @EmployeeID IS NULL OR s.EmployeeID = @EmployeeID
),
Goces AS (
    SELECT m.*
    FROM Vacaciones_Movimientos m
    JOIN EmpleadosConSolicitud e ON e.EmployeeID = m.EmployeeID
    WHERE m.TipoMovimiento = 'Goce'
      AND m.Estado = 'Vigente'
      AND (@EmployeeID IS NULL OR m.EmployeeID = @EmployeeID)
),
Asignaciones AS (
    SELECT a.*
    FROM Solicitud_Asignaciones a
    JOIN Goces g ON g.MovimientoID = a.MovimientoID
),
Problemas AS (
    SELECT s.EmployeeID, s.VacationID, 'PENDIENTE' AS Severidad, 'SolicitudSinGoce' AS Problema,
           CONCAT('Solicitud ', s.VacationID, ' aprobada con ', s.CalendarDays,
                  ' días y sin Goce vigente.') AS Detalle
    FROM Solicitudes s
    WHERE s.Status = 'approved' AND s.RequiereAuditoria = 0
      AND NOT EXISTS (SELECT 1 FROM Goces g WHERE g.EmployeeID = s.EmployeeID
                      AND g.ReferenciaTipo = 'Solicitud' AND g.ReferenciaID = s.VacationID)
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceDuplicado',
           CONCAT('La solicitud ', g.ReferenciaID, ' tiene ', COUNT(*), ' Goces vigentes.')
    FROM Goces g WHERE g.ReferenciaTipo = 'Solicitud' AND g.ReferenciaID IS NOT NULL
    GROUP BY g.EmployeeID, g.ReferenciaID HAVING COUNT(*) > 1
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSinAsignacion',
           CONCAT('El Goce #', g.MovimientoID, ' no tiene Solicitud_Asignaciones.')
    FROM Goces g WHERE NOT EXISTS (SELECT 1 FROM Asignaciones a WHERE a.MovimientoID = g.MovimientoID)
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'AsignacionDescuadrada',
           CONCAT('Goce #', g.MovimientoID, ' tiene ', -g.Dias,
                  ' días y sus asignaciones suman ', ISNULL(x.Total, 0), '.')
    FROM Goces g OUTER APPLY (SELECT SUM(a.Dias) AS Total FROM Asignaciones a WHERE a.MovimientoID = g.MovimientoID) x
    WHERE ABS(ISNULL(x.Total, 0) + g.Dias) > 0.01
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSinSolicitudAprobada',
           CONCAT('El Goce #', g.MovimientoID, ' no apunta a una solicitud aprobada.')
    FROM Goces g
    WHERE g.ReferenciaTipo IS NULL OR g.ReferenciaTipo <> 'Solicitud' OR g.ReferenciaID IS NULL
       OR NOT EXISTS (SELECT 1 FROM Solicitudes s WHERE s.VacationID = g.ReferenciaID AND s.Status = 'approved')
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'DiasGoceNoCoinciden',
           CONCAT('Goce #', g.MovimientoID, ' tiene ', -g.Dias,
                  ' días y la solicitud ', s.VacationID, ' tiene ', s.CalendarDays, '.')
    FROM Goces g JOIN Solicitudes s ON s.VacationID = g.ReferenciaID
    WHERE ABS(-g.Dias - s.CalendarDays) > 0.01
    UNION ALL
    SELECT g.EmployeeID, g.ReferenciaID, 'DESCUADRE', 'GoceSignoIncorrecto',
           CONCAT('El Goce #', g.MovimientoID, ' debería ser negativo y tiene ', g.Dias, '.')
    FROM Goces g WHERE g.Dias >= 0
    UNION ALL
    SELECT m.EmployeeID, a.VacationID, 'DESCUADRE', 'AsignacionSinGoce',
           CONCAT('La asignación #', a.AsignacionID, ' apunta al movimiento #',
                  a.MovimientoID, ' que no es un Goce vigente.')
    FROM Solicitud_Asignaciones a JOIN Vacaciones_Movimientos m ON m.MovimientoID = a.MovimientoID
    WHERE m.TipoMovimiento <> 'Goce' OR m.Estado <> 'Vigente'
    UNION ALL
    SELECT a.VacationID, a.VacationID, 'DESCUADRE', 'AsignacionDiasInvalidos',
           CONCAT('La asignación #', a.AsignacionID, ' tiene días ', a.Dias, '.')
    FROM Solicitud_Asignaciones a WHERE a.Dias <= 0
)
-- Para ver SOLO los descuadres, agrega al final: WHERE p.Severidad = 'DESCUADRE'
SELECT p.Severidad, p.EmployeeID, e.FullName, p.VacationID, p.Problema, p.Detalle
FROM Problemas p
LEFT JOIN Empleados e ON e.EmployeeID = p.EmployeeID
ORDER BY CASE p.Severidad WHEN 'DESCUADRE' THEN 0 ELSE 1 END,
         p.EmployeeID, p.VacationID, p.Problema;



