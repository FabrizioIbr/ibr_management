/*
  INC-04 - Reparación de metadatos de trazabilidad 6.S.10.5.
  NO EJECUTAR sin revisar 01 y 03 y sin respaldo/ventana autorizada.

  Alcance:
  - Motivo de reparación 6.S.10.5 y ReferenciaTipo='Solicitud'.
  - Identifica por patrón los reemplazos creados por la reparación 6.S.10.5.
  - Completa SourceSystem/SourceRecordKey en los ocho reemplazos.
  - Asigna PostingKey únicamente a los reemplazos contablemente efectivos.
  - No modifica días, bolsas, períodos, vínculos, estados, reversos ni MovimientoAnteriorID.
  - Los IDs conocidos solo son control de alcance, no reglas funcionales.

  Concurrencia:
  - Usa la misma cerradura de aplicación que la sincronización del endpoint 3
    (VacationPlanningGate). Mientras corre la reparación, la sincronización espera;
    y esta reparación espera si la sincronización está activa.
  - La selección y las actualizaciones se hacen dentro de una transacción serializable.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock
         @Resource = N'iBr.Management.VacationPlanning.Endpoint3',
         @LockMode = N'Exclusive',
         @LockOwner = N'Transaction',
         @LockTimeout = 60000;
    IF @LockResult < 0
        THROW 51109, 'INC-04: no se pudo bloquear la sincronización del endpoint 3; reintentar.', 1;

    DECLARE @ExpectedIncidentCount int = 8;
    DECLARE @ExpectedNeutralized int = 5;
    DECLARE @Candidate TABLE
    (
        MovementID int NOT NULL PRIMARY KEY,
        VacationID int NULL,
        EmployeeID int NOT NULL,
        Dias decimal(18,4) NOT NULL,
        EsEfectivo bit NOT NULL
    );
    DECLARE @ExpectedEffective TABLE (MovementID int NOT NULL PRIMARY KEY);
    INSERT @ExpectedEffective (MovementID) VALUES (19894), (19895), (19898);

    INSERT @Candidate (MovementID, VacationID, EmployeeID, Dias, EsEfectivo)
    SELECT m.MovimientoID, m.ReferenciaID, m.EmployeeID, m.Dias,
           CASE WHEN m.Estado = 'Vigente'
                 AND NOT EXISTS
                 (
                     SELECT 1 FROM dbo.Vacaciones_Movimientos r
                     WHERE r.ReversalOfMovementId = m.MovimientoID
                       AND r.Estado = 'Vigente'
                 )
                THEN 1 ELSE 0 END
    FROM dbo.Vacaciones_Movimientos m
    WHERE m.TipoMovimiento = 'Goce'
      AND m.ReferenciaTipo = 'Solicitud'
      AND m.Motivo LIKE N'%identidad%'
      AND m.MovimientoAnteriorID IS NOT NULL
      AND ((m.PostingKey IS NULL AND m.SourceSystem IS NULL AND m.SourceRecordKey IS NULL)
           OR (m.SourceSystem = 'IBR'
               AND (m.SourceRecordKey IS NULL OR m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))
               AND (m.PostingKey IS NULL OR m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID))));

    IF (SELECT COUNT(*) FROM @Candidate) <> @ExpectedIncidentCount
        THROW 51101, 'INC-04: el patrón no devuelve exactamente 8 reemplazos. Revisar 01-prevalidacion.sql.', 1;
    IF (SELECT COUNT(*) FROM @Candidate WHERE EsEfectivo = 1) <> 3
        THROW 51102, 'INC-04: no hay exactamente 3 reemplazos efectivos. Revisar reversos/estado.', 1;
    IF (SELECT COUNT(*) FROM @Candidate WHERE EsEfectivo = 0) <> @ExpectedNeutralized
        THROW 51103, 'INC-04: no hay exactamente 5 reemplazos neutralizados. Revisar reversos/estado.', 1;
    IF EXISTS
    (
        SELECT 1 FROM @ExpectedEffective e
        WHERE NOT EXISTS
        (
            SELECT 1 FROM @Candidate c
            WHERE c.MovementID = e.MovementID AND c.EsEfectivo = 1
        )
    )
        THROW 51104, 'INC-04: un ID efectivo conocido no está efectivo o no pertenece al patrón.', 1;
    IF EXISTS
    (
        SELECT 1 FROM @Candidate c
        WHERE c.VacationID IS NULL
           OR NOT EXISTS
              (
                  SELECT 1 FROM dbo.Solicitudes_Vacaciones r
                  WHERE r.VacationID = c.VacationID AND r.EmployeeID = c.EmployeeID
              )
    )
        THROW 51105, 'INC-04: existe un reemplazo sin solicitud/empleado valido.', 1;

    -- Los cinco neutralizados deben estar neutralizados por un único reverso vigente
    -- de igual empleado, tipo Goce y días opuestos. No se acepta un reverso parcial.
    IF EXISTS
    (
        SELECT c.MovementID
        FROM @Candidate c
        LEFT JOIN dbo.Vacaciones_Movimientos r
               ON r.ReversalOfMovementId = c.MovementID
              AND r.Estado = 'Vigente'
        WHERE c.EsEfectivo = 0
        GROUP BY c.MovementID, c.EmployeeID, c.Dias
        HAVING COUNT(r.MovimientoID) <> 1
            OR SUM(CASE WHEN r.EmployeeID = c.EmployeeID
                          AND r.Dias = -c.Dias
                        THEN 1 ELSE 0 END) <> 1
    )
        THROW 51106, 'INC-04: un reemplazo neutralizado no tiene un reverso único y exacto.', 1;

    IF EXISTS
    (
        SELECT 1 FROM dbo.Vacaciones_Movimientos m
        WHERE (m.PostingKey IN
              (
                  SELECT CONCAT('Reparacion6105:Goce:', c.MovementID) FROM @Candidate c WHERE c.EsEfectivo = 1
              )
           OR m.SourceRecordKey IN
              (
                  SELECT CONCAT('Reparacion6105:Goce:', c.MovementID) FROM @Candidate c
              ))
          AND m.MovimientoID NOT IN (SELECT MovementID FROM @Candidate)
    )
        THROW 51107, 'INC-04: ya existe una clave/semantica propuesta en otro movimiento.', 1;

    -- No sobrescribir metadatos incompatibles. El filtro de candidatos ya excluye
    -- SourceSystem/SourceRecordKey distintos; estos controles lo hacen explícito.
    IF EXISTS
    (
        SELECT 1
        FROM @Candidate c
        JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID = c.MovementID
        WHERE (m.SourceSystem IS NOT NULL AND m.SourceSystem <> 'IBR')
           OR (m.SourceRecordKey IS NOT NULL
               AND m.SourceRecordKey <> CONCAT('Reparacion6105:Goce:', c.MovementID))
           OR (m.PostingKey IS NOT NULL
               AND m.PostingKey <> CONCAT('Reparacion6105:Goce:', c.MovementID))
           OR (c.EsEfectivo = 0 AND m.PostingKey IS NOT NULL)
    )
        THROW 51108, 'INC-04: existen metadatos incompatibles; no se sobrescriben.', 1;

    IF EXISTS
    (
        SELECT c.MovementID
        FROM @Candidate c
        LEFT JOIN dbo.Solicitud_Asignaciones sa
               ON sa.VacationID = c.VacationID AND sa.MovimientoID = c.MovementID
        GROUP BY c.MovementID, c.Dias
        HAVING ABS(c.Dias) <> COALESCE(SUM(sa.Dias), 0)
    )
        THROW 51110, 'INC-04: una asignación no coincide con los días del reemplazo.', 1;

    DECLARE @Before TABLE
    (
        VacationID int NOT NULL PRIMARY KEY,
        MovementDays decimal(18,4) NOT NULL,
        AssignmentDays decimal(18,4) NOT NULL
    );
    INSERT @Before (VacationID, MovementDays, AssignmentDays)
    SELECT r.VacationID,
           (SELECT COALESCE(SUM(m.Dias), 0) FROM dbo.Vacaciones_Movimientos m
            WHERE m.ReferenciaTipo = 'Solicitud' AND m.ReferenciaID = r.VacationID
              AND m.Estado = 'Vigente'),
           (SELECT COALESCE(SUM(sa.Dias), 0) FROM dbo.Solicitud_Asignaciones sa
            WHERE sa.VacationID = r.VacationID)
    FROM dbo.Solicitudes_Vacaciones r
    WHERE r.VacationID IN (SELECT VacationID FROM @Candidate WHERE VacationID IS NOT NULL);

    -- Trazabilidad común para los 8 reemplazos. No cambia el hecho contable.
    UPDATE m
    SET m.SourceSystem = 'IBR',
        m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID)
    FROM dbo.Vacaciones_Movimientos m
    INNER JOIN @Candidate c ON c.MovementID = m.MovimientoID;

    -- PostingKey solo para los 3 asientos efectivos. El código de sincronización conserva
    -- una reasignación manual con MovimientoAnteriorID y días equivalentes; esta clave no
    -- replica el patrón BukRequest y no se reutiliza para un hecho nuevo.
    UPDATE m
    SET m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID)
    FROM dbo.Vacaciones_Movimientos m
    INNER JOIN @Candidate c ON c.MovementID = m.MovimientoID
    WHERE c.EsEfectivo = 1;

    IF (SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos m
        JOIN @Candidate c ON c.MovementID = m.MovimientoID
        WHERE m.SourceSystem = 'IBR'
          AND m.SourceRecordKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID)) <> @ExpectedIncidentCount
        THROW 51111, 'INC-04: no se completó la fuente en los 8 reemplazos.', 1;
    IF (SELECT COUNT(*) FROM dbo.Vacaciones_Movimientos m
        JOIN @Candidate c ON c.MovementID = m.MovimientoID
        WHERE c.EsEfectivo = 1
          AND m.PostingKey = CONCAT('Reparacion6105:Goce:', m.MovimientoID)) <> 3
        THROW 51112, 'INC-04: no se asignó PostingKey a los 3 efectivos.', 1;
    IF EXISTS
    (
        SELECT 1 FROM dbo.Vacaciones_Movimientos m
        JOIN @Candidate c ON c.MovementID = m.MovimientoID
        WHERE c.EsEfectivo = 0 AND m.PostingKey IS NOT NULL
    )
        THROW 51113, 'INC-04: un neutralizado recibió PostingKey.', 1;

    DECLARE @After TABLE
    (
        VacationID int NOT NULL PRIMARY KEY,
        MovementDays decimal(18,4) NOT NULL,
        AssignmentDays decimal(18,4) NOT NULL
    );
    INSERT @After (VacationID, MovementDays, AssignmentDays)
    SELECT r.VacationID,
           (SELECT COALESCE(SUM(m.Dias), 0) FROM dbo.Vacaciones_Movimientos m
            WHERE m.ReferenciaTipo = 'Solicitud' AND m.ReferenciaID = r.VacationID
              AND m.Estado = 'Vigente'),
           (SELECT COALESCE(SUM(sa.Dias), 0) FROM dbo.Solicitud_Asignaciones sa
            WHERE sa.VacationID = r.VacationID)
    FROM dbo.Solicitudes_Vacaciones r
    WHERE r.VacationID IN (SELECT VacationID FROM @Candidate WHERE VacationID IS NOT NULL);

    IF EXISTS
    (
        SELECT VacationID, MovementDays, AssignmentDays FROM @Before
        EXCEPT
        SELECT VacationID, MovementDays, AssignmentDays FROM @After
    )
    OR EXISTS
    (
        SELECT VacationID, MovementDays, AssignmentDays FROM @After
        EXCEPT
        SELECT VacationID, MovementDays, AssignmentDays FROM @Before
    )
        THROW 51114, 'INC-04: el saldo efectivo por solicitud cambió; se revierte la reparación.', 1;

    COMMIT TRANSACTION;

    SELECT 'REPARACION_APLICADA' AS Resultado,
           (SELECT COUNT(*) FROM @Candidate) AS Reemplazos,
           (SELECT COUNT(*) FROM @Candidate WHERE EsEfectivo = 1) AS Efectivos,
           (SELECT COUNT(*) FROM @Candidate WHERE EsEfectivo = 0) AS Neutralizados;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
