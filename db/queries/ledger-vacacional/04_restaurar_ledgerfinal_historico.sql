/* ============================================================================
   Restauración de filas desactivadas desde Vacaciones_LedgerFinal_Historico.

   IMPORTANTE:
     - Restaura EXCLUSIVAMENTE filas históricas con EsVigente = 0.
     - NO modifica filas vigentes.
     - NO restaura Vacaciones_Apertura_Reemplazos.
     - NO reactiva el rollback de la apertura 847.
     - Usa el mismo recurso de bloqueo que el script de mantenimiento:
       Vacaciones_LedgerFinal:Mantenimiento:847.

   Modos:
     DIAGNOSTICO       : solo lectura. Modo por defecto.
     RESTAURAR_LEDGER  : reinserta en Vacaciones_LedgerFinal las filas
                         desactivadas archivadas que ya no existen, preservando
                         LedgerID.

   Requisito:
     RESTAURAR_LEDGER exige @Confirmacion = N'RESTAURAR_LEDGER'.
   ========================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Modo         varchar(30)   = 'DIAGNOSTICO';
DECLARE @Confirmacion nvarchar(60)  = NULL;
DECLARE @EjecutadoPor nvarchar(150) = NULL;
DECLARE @Msg          nvarchar(4000);
DECLARE @LockResult   int;

IF @Modo NOT IN ('DIAGNOSTICO', 'RESTAURAR_LEDGER')
    THROW 51000, 'Modo inválido. Usa DIAGNOSTICO o RESTAURAR_LEDGER.', 1;

IF @Modo = 'RESTAURAR_LEDGER'
   AND ISNULL(@Confirmacion, N'') <> N'RESTAURAR_LEDGER'
    THROW 51000, 'Para restaurar debes asignar @Confirmacion = N''RESTAURAR_LEDGER''.', 1;

IF @Modo = 'RESTAURAR_LEDGER'
   AND (NULLIF(LTRIM(RTRIM(ISNULL(@EjecutadoPor, N''))), N'') IS NULL)
    THROW 51000, 'Debes indicar @EjecutadoPor para restaurar.', 1;

IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal_Historico', N'U') IS NULL
    THROW 51000, 'No existe dbo.Vacaciones_LedgerFinal_Historico. No hay archivo que restaurar.', 1;

/* ============================================================================
   1. Diagnóstico
   ========================================================================== */
IF @Modo = 'DIAGNOSTICO'
BEGIN
    SELECT
        'Archivo Ledger' AS Bloque,
        COUNT_BIG(*) AS FilasArchivadas,
        SUM(CASE WHEN EsVigente = 1 THEN 1 ELSE 0 END) AS ArchivadasVigentes,
        SUM(CASE WHEN EsVigente = 0 THEN 1 ELSE 0 END) AS ArchivadasDesactivadas
    FROM dbo.Vacaciones_LedgerFinal_Historico;

    SELECT
        'Filas desactivadas archivadas ausentes en operación' AS Bloque,
        COUNT_BIG(*) AS Total
    FROM dbo.Vacaciones_LedgerFinal_Historico h
    WHERE h.EsVigente = 0
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_LedgerFinal l
          WHERE l.LedgerID = h.LedgerID
      );

    SELECT
        'Filas vigentes actuales' AS Bloque,
        COUNT_BIG(*) AS FilasVigentes,
        SUM(SaldoPendiente) AS SaldoVigente
    FROM dbo.Vacaciones_LedgerFinal
    WHERE EsVigente = 1;

    SELECT
        'Reemplazos archivados' AS Bloque,
        COUNT_BIG(*) AS FilasArchivadas
    FROM dbo.Vacaciones_Apertura_Reemplazos_Historico;

    RETURN;
END;

/* ============================================================================
   2. Restauración transaccional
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

    DECLARE @LockProbe bigint;
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WITH (TABLOCKX, HOLDLOCK);
    SELECT @LockProbe = COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal_Historico WITH (TABLOCKX, HOLDLOCK);

    /* Snapshot exacto de filas vigentes antes de restaurar. */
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

    DECLARE @MissingBefore int = (
        SELECT COUNT_BIG(*)
        FROM dbo.Vacaciones_LedgerFinal_Historico h
        WHERE h.EsVigente = 0
          AND NOT EXISTS (
              SELECT 1
              FROM dbo.Vacaciones_LedgerFinal l
              WHERE l.LedgerID = h.LedgerID
          ));

    IF @MissingBefore = 0
    BEGIN
        COMMIT TRANSACTION;
        SELECT
            'RESTAURACION' AS Bloque,
            0 AS FilasRestauradas,
            'No hay filas desactivadas archivadas ausentes; nada que restaurar.' AS Resultado;
        RETURN;
    END;

    SET IDENTITY_INSERT dbo.Vacaciones_LedgerFinal ON;

    INSERT INTO dbo.Vacaciones_LedgerFinal
    (
        LedgerID, EmployeeID, Periodo, InicioPeriodo, FinPeriodo, MaximoGoce, Tipo,
        Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Truncas, Acumuladas,
        SaldoPendiente, LoteOrigen, CalculadoEl, EsVigente, VinculoLaboralId,
        EarningPeriodId, OpeningRunId, ReservasAprobadas, Suspense, Confianza
    )
    SELECT
        h.LedgerID, h.EmployeeID, h.Periodo, h.InicioPeriodo, h.FinPeriodo, h.MaximoGoce, h.Tipo,
        h.Ganadas, h.Tomadas, h.Compensadas, h.Adelantadas, h.Vencidas, h.Truncas, h.Acumuladas,
        h.SaldoPendiente, h.LoteOrigen, h.CalculadoEl, h.EsVigente, h.VinculoLaboralId,
        h.EarningPeriodId, h.OpeningRunId, h.ReservasAprobadas, h.Suspense, h.Confianza
    FROM dbo.Vacaciones_LedgerFinal_Historico h
    WHERE h.EsVigente = 0
      AND NOT EXISTS (
          SELECT 1
          FROM dbo.Vacaciones_LedgerFinal l
          WHERE l.LedgerID = h.LedgerID
      );

    SET IDENTITY_INSERT dbo.Vacaciones_LedgerFinal OFF;

    DECLARE @MissingAfter int = (
        SELECT COUNT_BIG(*)
        FROM dbo.Vacaciones_LedgerFinal_Historico h
        WHERE h.EsVigente = 0
          AND NOT EXISTS (
              SELECT 1
              FROM dbo.Vacaciones_LedgerFinal l
              WHERE l.LedgerID = h.LedgerID
          ));

    IF @MissingAfter <> 0
        THROW 51000, 'La restauración no cubrió todas las filas desactivadas archivadas ausentes.', 1;

    /* Comparación exacta de vigentes antes/después. */
    DECLARE @VigentesCountAfter bigint = (
        SELECT COUNT_BIG(*) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1);
    DECLARE @VigentesSaldoAfter decimal(18,2) = (
        SELECT SUM(SaldoPendiente) FROM dbo.Vacaciones_LedgerFinal WHERE EsVigente = 1);

    IF @VigentesCountAfter <> @VigentesCountBefore
       OR ISNULL(@VigentesSaldoAfter, 0) <> ISNULL(@VigentesSaldoBefore, 0)
        THROW 51000, 'El número o el saldo de filas vigentes cambió durante la restauración.', 1;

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
        THROW 51000, 'Las filas vigentes cambiaron durante la restauración. Se revierte la transacción.', 1;

    COMMIT TRANSACTION;

    SELECT
        'RESTAURACION' AS Bloque,
        @MissingBefore AS FilasRestauradas,
        @MissingAfter AS FilasDesactivadasAunAusentes,
        @VigentesCountBefore AS VigentesAntes,
        @VigentesCountAfter AS VigentesDespues,
        @VigentesSaldoBefore AS SaldoVigenteAntes,
        @VigentesSaldoAfter AS SaldoVigenteDespues,
        'Rollback 847 NO reactivado: no se restauró Vacaciones_Apertura_Reemplazos.' AS Nota;
END TRY
BEGIN CATCH
    BEGIN TRY
        IF OBJECT_ID(N'dbo.Vacaciones_LedgerFinal', N'U') IS NOT NULL
            SET IDENTITY_INSERT dbo.Vacaciones_LedgerFinal OFF;
    END TRY
    BEGIN CATCH
        /* Si IDENTITY_INSERT no estaba activo, no hay nada que apagar. */
    END CATCH;

    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    SET @Msg = ERROR_MESSAGE();
    THROW 51000, @Msg, 1;
END CATCH;
