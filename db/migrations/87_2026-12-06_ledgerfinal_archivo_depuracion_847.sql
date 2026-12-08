/* ============================================================================
   Vacaciones_LedgerFinal - Cierre de rollback y depuración controlada de la
   apertura 847.

   IMPORTANTE:
     - Este script trabaja EXCLUSIVAMENTE con la apertura 847.
     - ARCHIVAR también cierra la capacidad de rollback de 847, porque retira
       las referencias operativas de Vacaciones_Apertura_Reemplazos, aunque
       todavía no elimine filas de Vacaciones_LedgerFinal.
     - La fotografía original de staging de la apertura no se reconstruye aquí.
       Si se requiere conservarla, debe exportarse desde
       Vacaciones_LedgerFinal_Temp antes de cualquier limpieza futura.
     - Las filas actuales con OpeningRunId = 847 no son la fotografía original;
       pudieron ser actualizadas por sincronizaciones posteriores. Por eso NO
       se archivan como snapshot.

   Modos:
     DIAGNOSTICO : solo lectura. Modo por defecto.
     ARCHIVAR    : archiva desactivados de 847, archiva referencias de 847 y
                   cierra el rollback retirando dichas referencias operativas.
                   No elimina filas del Ledger operativo.
     DEPURAR     : hace ARCHIVAR y además elimina las filas desactivadas de 847
                   que estén archivadas de forma exacta y no tengan otras
                   dependencias de rollback.

   Autorizaciones:
     ARCHIVAR requiere @Confirmacion = N'CERRAR_ROLLBACK_847'
     DEPURAR  requiere @Confirmacion = N'DEPURAR_APERTURA_847'

   Seguridad:
     - SET XACT_ABORT ON.
     - TRY/CATCH con rollback total.
     - Snapshot exacto de vigentes, movimientos y asignaciones; comparación
       bidireccional mediante EXCEPT.
     - Bloqueo en el mismo orden que los escritores de apertura:
       reemplazos -> movimientos -> asignaciones -> LedgerFinal.
     - Idempotente: puede re-ejecutarse sin duplicar archivo ni perder datos.

   Nomenclatura:
     La tabla de asignaciones es dbo.Solicitud_Asignaciones.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @OpeningRunId    int           = 847;
DECLARE @Modo            varchar(20)   = 'DIAGNOSTICO';
DECLARE @Confirmacion    nvarchar(60)  = NULL;
DECLARE @EjecutadoPor    nvarchar(150) = NULL;
DECLARE @BatchSize       int           = 5000;

DECLARE @Now             datetime2(7)  = SYSUTCDATETIME();
DECLARE @Msg             nvarchar(4000);
DECLARE @LockResult      int;
DECLARE @LockProbe       bigint;
DECLARE @OpeningRunLock  nvarchar(255);

IF @OpeningRunId <> 847
    THROW 51000, 'Este script está restringido exclusivamente a la apertura 847.', 1;

IF @Modo NOT IN ('DIAGNOSTICO', 'ARCHIVAR', 'DEPURAR')
    THROW 51000, 'Modo inválido. Usa DIAGNOSTICO, ARCHIVAR o DEPURAR.', 1;

IF @BatchSize <= 0 OR @BatchSize > 50000
    THROW 51000, 'BatchSize inválido. Usa un valor entre 1 y 50000.', 1;

IF @Modo = 'ARCHIVAR'
   AND ISNULL(@Confirmacion, N'') <> N'CERRAR_ROLLBACK_847'
    THROW 51000, 'Para ARCHIVAR debes asignar @Confirmacion = N''CERRAR_ROLLBACK_847''.', 1;

IF @Modo = 'DEPURAR'
   AND ISNULL(@Confirmacion, N'') <> N'DEPURAR_APERTURA_847'
    THROW 51000, 'Para DEPURAR debes asignar @Confirmacion = N''DEPURAR_APERTURA_847''.', 1;

IF @Modo <> 'DIAGNOSTICO'
   AND (NULLIF(LTRIM(RTRIM(ISNULL(@EjecutadoPor, N''))), N'') IS NULL)
    THROW 51000, 'Debes indicar @EjecutadoPor para ejecutar ARCHIVAR o DEPURAR.', 1;

/* ============================================================================
   1. Diagnóstico de solo lectura
   ========================================================================== */
IF @Modo = 'DIAGNOSTICO'
BEGIN
    SELECT
        'LedgerFinal' AS Bloque,
        COUNT_BIG(*) AS Total,
        SUM(CASE WHEN EsVigente = 1 THEN 1 ELSE 0 END) AS Vigentes,
        SUM(CASE WHEN EsVigente = 0 THEN 1 ELSE 0 END) AS Desactivados
    FROM dbo.Vacaciones_LedgerFinal;

    SELECT
        'Reemplazos' AS Bloque,
        COUNT_BIG(*) AS Total,
        SUM(CASE WHEN r.OpeningRunId = @OpeningRunId THEN 1 ELSE 0 END) AS Referencias847,
        COUNT(DISTINCT CASE WHEN r.OpeningRunId = @OpeningRunId
                            THEN COALESCE(l.EmployeeID, m.EmployeeID) END) AS Empleados847
    FROM dbo.Vacaciones_Apertura_Reemplazos r
    LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.LedgerID = r.LedgerID
    LEFT JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID = r.MovimientoID;

    SELECT
        'Desactivados de 847' AS Bloque,
        COUNT_BIG(*) AS Total
    FROM dbo.Vacaciones_LedgerFinal l
    WHERE l.EsVigente = 0
      AND (
          l.OpeningRunId = @OpeningRunId
          OR EXISTS (
              SELECT 1
              FROM dbo.Vacaciones_Apertura_Reemplazos r
              WHERE r.OpeningRunId = @OpeningRunId
                AND r.LedgerID = l.LedgerID
          )
      );

    SELECT
        'Desactivados sin equivalente vigente' AS Bloque,
        COUNT_BIG(*) AS Total
    FROM dbo.Vacaciones_LedgerFinal l
    WHERE l.EsVigente = 0
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_LedgerFinal v
          WHERE v.EmployeeID = l.EmployeeID
            AND v.Periodo = l.Periodo
            AND v.Tipo = l.Tipo
            AND v.EsVigente = 1
      );

    SELECT
        'Vigentes con identidad incompleta' AS Bloque,
        SUM(CASE WHEN VinculoLaboralId IS NULL THEN 1 ELSE 0 END) AS SinVinculo,
        SUM(CASE WHEN EarningPeriodId IS NULL THEN 1 ELSE 0 END) AS SinEarningPeriod,
        SUM(CASE WHEN OpeningRunId IS NULL THEN 1 ELSE 0 END) AS SinOpeningRun,
        COUNT_BIG(*) AS Total
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1
      AND (VinculoLaboralId IS NULL OR EarningPeriodId IS NULL);

    SELECT
        'Desactivados protegidos por otros rollbacks' AS Bloque,
        COUNT_BIG(*) AS Total
    FROM dbo.Vacaciones_LedgerFinal l
    WHERE l.EsVigente = 0
      AND EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_Apertura_Reemplazos r
          WHERE r.LedgerID = l.LedgerID
            AND r.OpeningRunId <> @OpeningRunId
      );

    SELECT
        'Duplicados vigentes' AS Bloque,
        COUNT_BIG(*) AS Total
    FROM (
        SELECT EmployeeID, Periodo, Tipo
        FROM dbo.Vacaciones_LedgerFinal
        WHERE EsVigente = 1
        GROUP BY EmployeeID, Periodo, Tipo
        HAVING COUNT_BIG(*) > 1
    ) d;

    SELECT
        'Saldo vigente' AS Bloque,
        SUM(SaldoPendiente) AS SaldoTotal,
        COUNT_BIG(*) AS FilasVigentes
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1;

    /* Metadatos reales para verificar tipos, longitudes, precisión y nulabilidad. */
    SELECT
        s.name AS Esquema,
        t.name AS Tabla,
        c.name AS Columna,
        ty.name AS Tipo,
        c.max_length AS MaxLength,
        c.precision AS Precision,
        c.scale AS Scale,
        c.is_nullable AS EsNullable,
        c.is_identity AS EsIdentity
    FROM sys.tables t
    INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
    INNER JOIN sys.columns c ON c.object_id = t.object_id
    INNER JOIN sys.types ty ON ty.user_type_id = c.user_type_id
    WHERE t.name IN
    (
        'Vacaciones_LedgerFinal',
        'Vacaciones_Apertura_Reemplazos',
        'Vacaciones_LedgerFinal_Historico',
        'Vacaciones_Apertura_Reemplazos_Historico',
        'Vacaciones_Movimientos',
        'Solicitud_Asignaciones'
    )
    ORDER BY t.name, c.column_id;

    RETURN;
END;

/* ============================================================================
   2. Ejecución transaccional
   ========================================================================== */
SET LOCK_TIMEOUT 15000;
SET DEADLOCK_PRIORITY LOW;

BEGIN TRY
    BEGIN TRANSACTION;

    EXEC @LockResult = sys.sp_getapplock
        @Resource = N'Vacaciones_LedgerFinal:Mantenimiento:847',
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 15000;

    IF @LockResult < 0
        THROW 51000, 'No se pudo adquirir el lock de mantenimiento del LedgerFinal.', 1;

    SET @OpeningRunLock = CONCAT(N'VacationOpeningRun:', @OpeningRunId);
    EXEC @LockResult = sys.sp_getapplock
        @Resource = @OpeningRunLock,
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 15000;

    IF @LockResult < 0
        THROW 51000, 'No se pudo adquirir el lock de la corrida de apertura 847.', 1;

    /* Mismo orden que el promotor de apertura:
       reemplazos -> movimientos -> asignaciones -> LedgerFinal. */
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Vacaciones_Apertura_Reemplazos WITH (TABLOCKX, HOLDLOCK);
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos WITH (TABLOCKX, HOLDLOCK);
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Solicitud_Asignaciones WITH (TABLOCKX, HOLDLOCK);
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WITH (TABLOCKX, HOLDLOCK);

    /* Snapshot exacto de movimientos y asignaciones. */
    IF OBJECT_ID('tempdb..#MovimientosAntes') IS NOT NULL DROP TABLE #MovimientosAntes;
    SELECT
        MovimientoID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
        ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl,
        AnuladoPor, AnuladoEl, MotivoAnulacion, EsAcumulada, MovimientoAnteriorID,
        VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId,
        SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision
    INTO #MovimientosAntes
    FROM dbo.Vacaciones_Movimientos;

    IF OBJECT_ID('tempdb..#AsignacionesAntes') IS NOT NULL DROP TABLE #AsignacionesAntes;
    SELECT
        AsignacionID, VacationID, MovimientoID, Bolsa, Periodo, Dias,
        VinculoLaboralId, EarningPeriodId, CreadoEl
    INTO #AsignacionesAntes
    FROM dbo.Solicitud_Asignaciones;

    /* Snapshot exacto de filas vigentes. */
    IF OBJECT_ID('tempdb..#VigentesAntes') IS NOT NULL DROP TABLE #VigentesAntes;
    SELECT
        LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
        Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
        SaldoPendiente, LoteOrigen, CalculadoEl, VinculoLaboralId, EarningPeriodId,
        OpeningRunId, ReservasAprobadas, Suspense, Confianza
    INTO #VigentesAntes
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1;

    DECLARE @VigentesCountBefore bigint = (SELECT COUNT_BIG(*) FROM #VigentesAntes);
    DECLARE @VigentesSaldoBefore decimal(18,2) = (SELECT SUM(SaldoPendiente) FROM #VigentesAntes);

    DECLARE @RunRefsBefore bigint = (
        SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Apertura_Reemplazos WHERE OpeningRunId = @OpeningRunId);

    /* ========================================================================
       3. Creación idempotente de las tablas de archivo
       ===================================================================== */
    IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal_Historico', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.Vacaciones_LedgerFinal_Historico
        (
            LedgerID          int           NOT NULL,
            EmployeeID        int           NOT NULL,
            Periodo           nvarchar(20)  NOT NULL,
            InicioPeriodo     date          NULL,
            FinPeriodo        date          NULL,
            MaximoGoce        date          NULL,
            Tipo              varchar(30)   NOT NULL,
            Ganadas           decimal(10,2) NOT NULL,
            Tomadas           decimal(10,2) NOT NULL,
            Compensadas       decimal(10,2) NOT NULL,
            Adelantadas       decimal(10,2) NOT NULL,
            Vencidas          decimal(10,2) NOT NULL,
            Truncas           decimal(10,2) NOT NULL,
            Acumuladas        decimal(10,2) NOT NULL,
            SaldoPendiente    decimal(10,2) NOT NULL,
            LoteOrigen        int           NULL,
            CalculadoEl       datetime2(7)  NOT NULL,
            EsVigente         bit           NOT NULL,
            VinculoLaboralId  nvarchar(80)  NULL,
            EarningPeriodId   nvarchar(40)  NULL,
            OpeningRunId      int           NULL,
            ReservasAprobadas decimal(10,2) NOT NULL,
            Suspense          decimal(10,2) NOT NULL,
            Confianza         varchar(10)   NULL,
            ArchivadoEl       datetime2(7)  NOT NULL CONSTRAINT DF_LedgerFinalHistorico_ArchivadoEl DEFAULT (SYSUTCDATETIME()),
            ArchivadoPor      nvarchar(150) NULL,
            MotivoArchivo     varchar(40)   NOT NULL,
            CONSTRAINT PK_Vacaciones_LedgerFinal_Historico PRIMARY KEY CLUSTERED (LedgerID)
        );

        CREATE INDEX IX_LedgerFinalHistorico_EmpleadoPeriodoTipo
            ON dbo.Vacaciones_LedgerFinal_Historico (EmployeeID, Periodo, Tipo);

        CREATE INDEX IX_LedgerFinalHistorico_OpeningRun
            ON dbo.Vacaciones_LedgerFinal_Historico (OpeningRunId, EsVigente);
    END;

    IF OBJECT_ID(N'dbo.Vacaciones_Apertura_Reemplazos_Historico', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.Vacaciones_Apertura_Reemplazos_Historico
        (
            ReemplazoID   int           NOT NULL,
            OpeningRunId  int           NOT NULL,
            MovimientoID  int           NULL,
            LedgerID      int           NULL,
            Tipo          varchar(20)   NOT NULL,
            CreadoEl      datetime2(7)  NOT NULL,
            ArchivadoEl   datetime2(7)  NOT NULL CONSTRAINT DF_AperturaReemplazosHistorico_ArchivadoEl DEFAULT (SYSUTCDATETIME()),
            ArchivadoPor  nvarchar(150) NULL,
            MotivoArchivo varchar(40)   NOT NULL,
            CONSTRAINT PK_Vacaciones_Apertura_Reemplazos_Historico PRIMARY KEY CLUSTERED (ReemplazoID)
        );

        CREATE INDEX IX_AperturaReemplazosHistorico_Run
            ON dbo.Vacaciones_Apertura_Reemplazos_Historico (OpeningRunId, Tipo);

        CREATE INDEX IX_AperturaReemplazosHistorico_Ledger
            ON dbo.Vacaciones_Apertura_Reemplazos_Historico (LedgerID);
    END;

    /* Conteos del alcance 847 (después de crear el archivo, para poder
       reconocer una ejecución previa). */
    DECLARE @TargetDisabledBefore bigint = (
        SELECT COUNT_BIG(*)
        FROM dbo.Vacaciones_LedgerFinal l
        WHERE l.EsVigente = 0
          AND (
              l.OpeningRunId = @OpeningRunId
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_Apertura_Reemplazos r
                  WHERE r.OpeningRunId = @OpeningRunId
                    AND r.LedgerID = l.LedgerID
              )
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              )
          ));

    DECLARE @OtherRunLockedTarget bigint = (
        SELECT COUNT_BIG(*)
        FROM dbo.Vacaciones_LedgerFinal l
        WHERE l.EsVigente = 0
          AND (
              l.OpeningRunId = @OpeningRunId
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_Apertura_Reemplazos r
                  WHERE r.OpeningRunId = @OpeningRunId
                    AND r.LedgerID = l.LedgerID
              )
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              )
          )
          AND EXISTS (
              SELECT 1
              FROM dbo.Vacaciones_Apertura_Reemplazos r
              WHERE r.LedgerID = l.LedgerID
                AND r.OpeningRunId <> @OpeningRunId
          ));

    /* ========================================================================
       4. Archivo exclusivo de desactivados de 847
       ===================================================================== */
    INSERT INTO dbo.Vacaciones_LedgerFinal_Historico
    (
        LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
        Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
        SaldoPendiente, LoteOrigen, CalculadoEl, EsVigente, VinculoLaboralId,
        EarningPeriodId, OpeningRunId, ReservasAprobadas, Suspense, Confianza,
        ArchivadoEl, ArchivadoPor, MotivoArchivo
    )
    SELECT
        l.LedgerID, l.EmployeeID, l.Periodo, l.InicioPeriodo, l.FinPeriodo, l.MaximoGoce, l.Tipo,
        l.Ganadas, l.Tomadas, l.Compensadas, l.Adelantadas, l.Vencidas, l.Truncas, l.Acumuladas,
        l.SaldoPendiente, l.LoteOrigen, l.CalculadoEl, l.EsVigente, l.VinculoLaboralId,
        l.EarningPeriodId, l.OpeningRunId, l.ReservasAprobadas, l.Suspense, l.Confianza,
        @Now, @EjecutadoPor, 'DEPURACION_847'
    FROM dbo.Vacaciones_LedgerFinal l
    WHERE l.EsVigente = 0
      AND (
          l.OpeningRunId = @OpeningRunId
          OR EXISTS (
              SELECT 1
              FROM dbo.Vacaciones_Apertura_Reemplazos r
              WHERE r.OpeningRunId = @OpeningRunId
                AND r.LedgerID = l.LedgerID
          )
      )
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_LedgerFinal_Historico h
          WHERE h.LedgerID = l.LedgerID
      );

    INSERT INTO dbo.Vacaciones_Apertura_Reemplazos_Historico
    (
        ReemplazoID, OpeningRunId, MovimientoID, LedgerID, Tipo, CreadoEl,
        ArchivadoEl, ArchivadoPor, MotivoArchivo
    )
    SELECT
        r.ReemplazoID, r.OpeningRunId, r.MovimientoID, r.LedgerID, r.Tipo, r.CreadoEl,
        @Now, @EjecutadoPor, 'APERTURA_847'
    FROM dbo.Vacaciones_Apertura_Reemplazos r
    WHERE r.OpeningRunId = @OpeningRunId
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_Apertura_Reemplazos_Historico h
          WHERE h.ReemplazoID = r.ReemplazoID
      );

    /* ========================================================================
       5. Validación exacta de cobertura antes de borrar
       ===================================================================== */
    IF EXISTS (
        SELECT 1
        FROM dbo.Vacaciones_LedgerFinal l
        WHERE l.EsVigente = 0
          AND (
              l.OpeningRunId = @OpeningRunId
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_Apertura_Reemplazos r
                  WHERE r.OpeningRunId = @OpeningRunId
                    AND r.LedgerID = l.LedgerID
              )
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              )
          )
          AND NOT EXISTS (
              SELECT
                  l.LedgerID, l.EmployeeID, l.Periodo, l.InicioPeriodo, l.FinPeriodo,
                  l.MaximoGoce, l.Tipo, l.Ganadas, l.Tomadas, l.Compensadas,
                  l.Adelantadas, l.Vencidas, l.Truncas, l.Acumuladas, l.SaldoPendiente,
                  l.LoteOrigen, l.CalculadoEl, l.EsVigente, l.VinculoLaboralId,
                  l.EarningPeriodId, l.OpeningRunId, l.ReservasAprobadas, l.Suspense,
                  l.Confianza
              EXCEPT
              SELECT
                  h.LedgerID, h.EmployeeID, h.Periodo, h.InicioPeriodo, h.FinPeriodo,
                  h.MaximoGoce, h.Tipo, h.Ganadas, h.Tomadas, h.Compensadas,
                  h.Adelantadas, h.Vencidas, h.Truncas, h.Acumuladas, h.SaldoPendiente,
                  h.LoteOrigen, h.CalculadoEl, h.EsVigente, h.VinculoLaboralId,
                  h.EarningPeriodId, h.OpeningRunId, h.ReservasAprobadas, h.Suspense,
                  h.Confianza
              FROM dbo.Vacaciones_LedgerFinal_Historico h
              WHERE h.LedgerID = l.LedgerID
                AND h.MotivoArchivo = 'DEPURACION_847'
          )
    )
        THROW 51000, 'Hay filas desactivadas de 847 sin copia histórica exacta. No se elimina nada.', 1;

    IF EXISTS (
        SELECT 1
        FROM dbo.Vacaciones_Apertura_Reemplazos r
        WHERE r.OpeningRunId = @OpeningRunId
          AND NOT EXISTS (
              SELECT
                  r.ReemplazoID, r.OpeningRunId, r.MovimientoID, r.LedgerID, r.Tipo, r.CreadoEl
              EXCEPT
              SELECT
                  h.ReemplazoID, h.OpeningRunId, h.MovimientoID, h.LedgerID, h.Tipo, h.CreadoEl
              FROM dbo.Vacaciones_Apertura_Reemplazos_Historico h
              WHERE h.ReemplazoID = r.ReemplazoID
          )
    )
        THROW 51000, 'Hay referencias de reemplazo de 847 sin copia histórica exacta. No se elimina nada.', 1;

    /* ========================================================================
       6. Cierre del rollback de 847
       ===================================================================== */
    DELETE r
    FROM dbo.Vacaciones_Apertura_Reemplazos r
    WHERE r.OpeningRunId = @OpeningRunId;

    IF EXISTS (SELECT 1 FROM dbo.Vacaciones_Apertura_Reemplazos WHERE OpeningRunId = @OpeningRunId)
        THROW 51000, 'No se pudieron retirar todas las referencias operativas de la apertura 847.', 1;

    /* ========================================================================
       7. Depuración controlada (solo modo DEPURAR)
       ===================================================================== */
    IF @Modo = 'DEPURAR'
    BEGIN
        WHILE 1 = 1
        BEGIN
            DELETE TOP (@BatchSize) l
            FROM dbo.Vacaciones_LedgerFinal l
            WHERE l.EsVigente = 0
              AND EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_Apertura_Reemplazos r
                  WHERE r.LedgerID = l.LedgerID
              )
              AND NOT EXISTS (
                  SELECT
                      l.LedgerID, l.EmployeeID, l.Periodo, l.InicioPeriodo, l.FinPeriodo,
                      l.MaximoGoce, l.Tipo, l.Ganadas, l.Tomadas, l.Compensadas,
                      l.Adelantadas, l.Vencidas, l.Truncas, l.Acumuladas, l.SaldoPendiente,
                      l.LoteOrigen, l.CalculadoEl, l.EsVigente, l.VinculoLaboralId,
                      l.EarningPeriodId, l.OpeningRunId, l.ReservasAprobadas, l.Suspense,
                      l.Confianza
                  EXCEPT
                  SELECT
                      h.LedgerID, h.EmployeeID, h.Periodo, h.InicioPeriodo, h.FinPeriodo,
                      h.MaximoGoce, h.Tipo, h.Ganadas, h.Tomadas, h.Compensadas,
                      h.Adelantadas, h.Vencidas, h.Truncas, h.Acumuladas, h.SaldoPendiente,
                      h.LoteOrigen, h.CalculadoEl, h.EsVigente, h.VinculoLaboralId,
                      h.EarningPeriodId, h.OpeningRunId, h.ReservasAprobadas, h.Suspense,
                      h.Confianza
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              );

            IF @@ROWCOUNT = 0 BREAK;
        END;
    END;

    /* ========================================================================
       8. Comparaciones exactas posteriores
       ===================================================================== */
    DECLARE @VigentesCountAfter bigint = (
        SELECT COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1);
    DECLARE @VigentesSaldoAfter decimal(18,2) = (
        SELECT SUM(SaldoPendiente) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1);

    IF @VigentesCountAfter <> @VigentesCountBefore
       OR ISNULL(@VigentesSaldoAfter, 0) <> ISNULL(@VigentesSaldoBefore, 0)
        THROW 51000, 'El número o el saldo de filas vigentes cambió durante el mantenimiento.', 1;

    IF EXISTS (
        SELECT
            LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
            Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
            SaldoPendiente, LoteOrigen, CalculadoEl, VinculoLaboralId, EarningPeriodId,
            OpeningRunId, ReservasAprobadas, Suspense, Confianza
        FROM #VigentesAntes
        EXCEPT
        SELECT
            LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
            Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
            SaldoPendiente, LoteOrigen, CalculadoEl, VinculoLaboralId, EarningPeriodId,
            OpeningRunId, ReservasAprobadas, Suspense, Confianza
        FROM dbo.Vacaciones_LedgerFinal
        WHERE EsVigente = 1
    )
    OR EXISTS (
        SELECT
            LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
            Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
            SaldoPendiente, LoteOrigen, CalculadoEl, VinculoLaboralId, EarningPeriodId,
            OpeningRunId, ReservasAprobadas, Suspense, Confianza
        FROM dbo.Vacaciones_LedgerFinal
        WHERE EsVigente = 1
        EXCEPT
        SELECT
            LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
            Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
            SaldoPendiente, LoteOrigen, CalculadoEl, VinculoLaboralId, EarningPeriodId,
            OpeningRunId, ReservasAprobadas, Suspense, Confianza
        FROM #VigentesAntes
    )
        THROW 51000, 'Los registros vigentes cambiaron. Se revierte toda la transacción.', 1;

    IF EXISTS (
        SELECT
            MovimientoID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
            ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl,
            AnuladoPor, AnuladoEl, MotivoAnulacion, EsAcumulada, MovimientoAnteriorID,
            VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId,
            SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision
        FROM #MovimientosAntes
        EXCEPT
        SELECT
            MovimientoID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
            ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl,
            AnuladoPor, AnuladoEl, MotivoAnulacion, EsAcumulada, MovimientoAnteriorID,
            VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId,
            SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision
        FROM dbo.Vacaciones_Movimientos
    )
    OR EXISTS (
        SELECT
            MovimientoID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
            ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl,
            AnuladoPor, AnuladoEl, MotivoAnulacion, EsAcumulada, MovimientoAnteriorID,
            VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId,
            SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision
        FROM dbo.Vacaciones_Movimientos
        EXCEPT
        SELECT
            MovimientoID, EmployeeID, TipoMovimiento, Bolsa, Periodo, Fecha, Dias,
            ReferenciaTipo, ReferenciaID, Motivo, Estado, CreadoPor, CreadoEl,
            AnuladoPor, AnuladoEl, MotivoAnulacion, EsAcumulada, MovimientoAnteriorID,
            VinculoLaboralId, EarningPeriodId, PostingKey, ReversalOfMovementId,
            SourceSystem, SourceRecordKey, SourceHash, OpeningRunId, Confianza, EstadoRevision
        FROM #MovimientosAntes
    )
        THROW 51000, 'Vacaciones_Movimientos cambió durante el mantenimiento. Se revierte la transacción.', 1;

    IF EXISTS (
        SELECT
            AsignacionID, VacationID, MovimientoID, Bolsa, Periodo, Dias,
            VinculoLaboralId, EarningPeriodId, CreadoEl
        FROM #AsignacionesAntes
        EXCEPT
        SELECT
            AsignacionID, VacationID, MovimientoID, Bolsa, Periodo, Dias,
            VinculoLaboralId, EarningPeriodId, CreadoEl
        FROM dbo.Solicitud_Asignaciones
    )
    OR EXISTS (
        SELECT
            AsignacionID, VacationID, MovimientoID, Bolsa, Periodo, Dias,
            VinculoLaboralId, EarningPeriodId, CreadoEl
        FROM dbo.Solicitud_Asignaciones
        EXCEPT
        SELECT
            AsignacionID, VacationID, MovimientoID, Bolsa, Periodo, Dias,
            VinculoLaboralId, EarningPeriodId, CreadoEl
        FROM #AsignacionesAntes
    )
        THROW 51000, 'Solicitud_Asignaciones cambió durante el mantenimiento. Se revierte la transacción.', 1;

    DECLARE @TargetDisabledAfter bigint = (
        SELECT COUNT_BIG(*)
        FROM dbo.Vacaciones_LedgerFinal l
        WHERE l.EsVigente = 0
          AND (
              l.OpeningRunId = @OpeningRunId
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_Apertura_Reemplazos r
                  WHERE r.OpeningRunId = @OpeningRunId
                    AND r.LedgerID = l.LedgerID
              )
              OR EXISTS (
                  SELECT 1
                  FROM dbo.Vacaciones_LedgerFinal_Historico h
                  WHERE h.LedgerID = l.LedgerID
                    AND h.MotivoArchivo = 'DEPURACION_847'
              )
          ));

    DECLARE @RunRefsAfter bigint = (
        SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Apertura_Reemplazos WHERE OpeningRunId = @OpeningRunId);

    COMMIT TRANSACTION;

    SELECT
        'RESULTADO' AS Bloque,
        @Modo AS Modo,
        @OpeningRunId AS OpeningRunId,
        @TargetDisabledBefore AS Desactivados847Antes,
        (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal_Historico WHERE MotivoArchivo = 'DEPURACION_847') AS Archivados847,
        @TargetDisabledAfter AS Desactivados847Despues,
        @RunRefsBefore AS Referencias847Antes,
        @RunRefsAfter AS Referencias847Despues,
        @OtherRunLockedTarget AS Desactivados847ConOtroRollback,
        @VigentesCountBefore AS VigentesAntes,
        @VigentesCountAfter AS VigentesDespues,
        @VigentesSaldoBefore AS SaldoVigenteAntes,
        @VigentesSaldoAfter AS SaldoVigenteDespues,
        (SELECT COUNT_BIG(*) FROM #MovimientosAntes) AS MovimientosAntes,
        (SELECT COUNT_BIG(*) FROM dbo.Vacaciones_Movimientos) AS MovimientosDespues,
        (SELECT COUNT_BIG(*) FROM #AsignacionesAntes) AS AsignacionesAntes,
        (SELECT COUNT_BIG(*) FROM dbo.Solicitud_Asignaciones) AS AsignacionesDespues;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    SET @Msg = ERROR_MESSAGE();
    THROW 51000, @Msg, 1;
END CATCH;
