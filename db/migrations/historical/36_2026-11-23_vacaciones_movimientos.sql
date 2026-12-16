-- 36: libro de movimientos de vacaciones, detalle de asignacion y cierres por empleado.
--
-- Nuevo diseno:
--   * Solicitudes_Vacaciones = EVIDENCIA (no se toca).
--   * Saldos = CALCULADOS desde Vacaciones_Movimientos.
--   * El Excel viejo (ReporteExcel/LedgerFinal/ApiBuk/Stg) queda solo como referencia.
--
-- Semantica de Vacaciones_Movimientos:
--   * Una solicitud genera UN SOLO movimiento 'Goce'
--     (ReferenciaTipo='Solicitud', ReferenciaID=VacationID). El reparto por bolsa/periodo
--     (incluida la clasificacion 'Adelantada') vive en Solicitud_Asignaciones, enlazado por
--     MovimientoID: el movimiento es el ASIENTO, la asignacion es el DETALLE. Una sola fuente
--     de dias: el movimiento; el detalle solo explica el origen.
--   * 'Adelanto' NO es un tipo restador. Lo adelantado se clasifica con Bolsa='Adelantada' y
--     el Periodo correspondiente; no genera una segunda resta.
--   * 'Traspaso' genera SIEMPRE DOS filas con la misma referencia
--     (ReferenciaTipo/ReferenciaID): una resta en la bolsa/periodo origen y otra suma en el
--     destino. Neto = 0. Nunca se registra un traspaso de una sola fila.
--   * 'Compensacion' solo se admite en Bolsa='Legales' (una compensacion sobre
--     Legales_Vencidas/otra bolsa es rechazada por CHECK).
--   * Anulacion logica: Estado='Anulado' + AnuladoPor/AnuladoEl/MotivoAnulacion. NUNCA DELETE.
--   * Idempotencia: indice unico por
--     (ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo) filtrado a filas vigentes
--     con referencia. Esto impide un segundo Goce para la misma solicitud y permite las dos
--     filas de un mismo traspaso (distinta Bolsa/Periodo).
--
-- Validacion funcional esperada (se comprueba al conectar el motor, no en este script):
--   1. Traspaso: SUM(Dias) por referencia = 0 (total constante).
--   2. Compensacion con Bolsa<>'Legales' => CHECK rechaza (error 547).
--   3. Reproduccion Erick (30 y 25) y Minaya (29) contra los saldos vigentes.
--
-- Idempotente y transaccional. La app NO migra sola: ejecutar a mano antes del build.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
GO

BEGIN TRANSACTION;
GO

-- ===========================================================================
-- 1. Vacaciones_Movimientos  (asiento del libro)
-- ===========================================================================
IF OBJECT_ID(N'dbo.Vacaciones_Movimientos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Movimientos
    (
        MovimientoID    INT            IDENTITY(1, 1) NOT NULL,
        EmployeeID      INT            NOT NULL,
        TipoMovimiento  VARCHAR(20)    NOT NULL,
        Bolsa           VARCHAR(20)    NULL,
        Periodo         NVARCHAR(20)   NULL,
        Fecha           DATE           NOT NULL,
        Dias            DECIMAL(10, 2) NOT NULL,
        ReferenciaTipo  VARCHAR(20)    NULL,
        ReferenciaID    INT            NULL,
        Motivo          NVARCHAR(500)  NULL,
        Estado          VARCHAR(15)    NOT NULL
            CONSTRAINT DF_Mov_Estado DEFAULT ('Vigente'),
        CreadoPor       NVARCHAR(150)  NULL,
        CreadoEl        DATETIME2      NOT NULL
            CONSTRAINT DF_Mov_CreadoEl DEFAULT (SYSUTCDATETIME()),
        AnuladoPor      NVARCHAR(150)  NULL,
        AnuladoEl       DATETIME2      NULL,
        MotivoAnulacion NVARCHAR(500)  NULL,
        CONSTRAINT PK_Vacaciones_Movimientos PRIMARY KEY CLUSTERED (MovimientoID)
    );
END;
GO

-- Tipos permitidos: sin 'Adelanto' (es clasificacion por bolsa/periodo, no resta).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Tipo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Tipo CHECK
        (TipoMovimiento IN (''Devengo'', ''Goce'', ''Compensacion'', ''Vencimiento'',
                            ''Truncas'', ''Ajuste'', ''Cierre'', ''Traspaso''));');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Estado'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Estado CHECK (Estado IN (''Vigente'', ''Anulado''));');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Bolsa'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Bolsa CHECK
        (Bolsa IS NULL OR Bolsa IN (''Legales'', ''Legales_Vencidas'', ''Acumuladas'',
                                    ''Truncas'', ''Adelantada''));');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Dias_NoCero'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Dias_NoCero CHECK (Dias <> 0);');

-- Compensacion SOLO en bolsa Legales.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Compensacion_Legales'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Compensacion_Legales CHECK
        (TipoMovimiento <> ''Compensacion'' OR (Bolsa IS NOT NULL AND Bolsa = ''Legales''));');

-- Un Goce siempre cuelga de una solicitud y resta.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Goce_Solicitud'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Goce_Solicitud CHECK
        (TipoMovimiento <> ''Goce'' OR
         (ReferenciaTipo = ''Solicitud'' AND ReferenciaID IS NOT NULL AND Dias < 0));');

-- Un Devengo siempre suma.
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Devengo_Positivo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Devengo_Positivo CHECK
        (TipoMovimiento <> ''Devengo'' OR Dias > 0);');

-- Traspaso: exige referencia y bolsa (dos filas, misma referencia, bolsas/periodos distintos).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Traspaso_Referencia'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Traspaso_Referencia CHECK
        (TipoMovimiento <> ''Traspaso'' OR
         (ReferenciaTipo IS NOT NULL AND ReferenciaID IS NOT NULL AND Bolsa IS NOT NULL));');

-- Anulacion logica coherente (nunca borrado fisico).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Mov_Anulacion'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT CK_Mov_Anulacion CHECK
        ((Estado = ''Vigente'' AND AnuladoPor IS NULL AND AnuladoEl IS NULL AND MotivoAnulacion IS NULL)
         OR
         (Estado = ''Anulado'' AND AnuladoPor IS NOT NULL AND AnuladoEl IS NOT NULL AND MotivoAnulacion IS NOT NULL));');

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Mov_Empleados'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK
        ADD CONSTRAINT FK_Mov_Empleados FOREIGN KEY (EmployeeID)
        REFERENCES dbo.Empleados (EmployeeID);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Mov_Empleado_Fecha'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Mov_Empleado_Fecha
        ON dbo.Vacaciones_Movimientos (EmployeeID, Fecha);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Mov_Empleado_Bolsa_Periodo'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Mov_Empleado_Bolsa_Periodo
        ON dbo.Vacaciones_Movimientos (EmployeeID, Bolsa, Periodo);');

-- Idempotencia: un solo asiento vigente por referencia+tipo+bolsa+periodo.
-- Filtrado: un Goce con Bolsa/Periodo NULL queda unico por solicitud.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'UX_Mov_Idempotencia'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Movimientos'))
    EXEC(N'CREATE UNIQUE NONCLUSTERED INDEX UX_Mov_Idempotencia
        ON dbo.Vacaciones_Movimientos
           (ReferenciaTipo, ReferenciaID, TipoMovimiento, Bolsa, Periodo)
        WHERE ReferenciaID IS NOT NULL AND Estado = ''Vigente'';');

-- ===========================================================================
-- 2. Solicitud_Asignaciones  (detalle bolsa/periodo de una solicitud)
-- ===========================================================================
IF OBJECT_ID(N'dbo.Solicitud_Asignaciones', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Solicitud_Asignaciones
    (
        AsignacionID INT            IDENTITY(1, 1) NOT NULL,
        VacationID   INT            NOT NULL,
        MovimientoID INT            NOT NULL,
        Bolsa        VARCHAR(20)    NOT NULL,
        Periodo      NVARCHAR(20)   NULL,
        Dias         DECIMAL(10, 2) NOT NULL,
        CreadoEl     DATETIME2      NOT NULL
            CONSTRAINT DF_Asig_CreadoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Solicitud_Asignaciones PRIMARY KEY CLUSTERED (AsignacionID)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Asig_Dias_Positivo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK
        ADD CONSTRAINT CK_Asig_Dias_Positivo CHECK (Dias > 0);');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_Asig_Bolsa'
                 AND parent_object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK
        ADD CONSTRAINT CK_Asig_Bolsa CHECK
        (Bolsa IN (''Legales'', ''Legales_Vencidas'', ''Acumuladas'', ''Truncas'', ''Adelantada''));');

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Asig_Solicitud'
                 AND parent_object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK
        ADD CONSTRAINT FK_Asig_Solicitud FOREIGN KEY (VacationID)
        REFERENCES dbo.Solicitudes_Vacaciones (VacationID);');

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Asig_Movimiento'
                 AND parent_object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK
        ADD CONSTRAINT FK_Asig_Movimiento FOREIGN KEY (MovimientoID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Asig_Vacation'
                 AND object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Asig_Vacation
        ON dbo.Solicitud_Asignaciones (VacationID);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Asig_Movimiento'
                 AND object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Asig_Movimiento
        ON dbo.Solicitud_Asignaciones (MovimientoID);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'UX_Asig_Detalle'
                 AND object_id = OBJECT_ID(N'dbo.Solicitud_Asignaciones'))
    EXEC(N'CREATE UNIQUE NONCLUSTERED INDEX UX_Asig_Detalle
        ON dbo.Solicitud_Asignaciones (VacationID, MovimientoID, Bolsa, Periodo);');

-- ===========================================================================
-- 3. Vacaciones_Cierres  (cierre por empleado / periodo laboral)
-- ===========================================================================
IF OBJECT_ID(N'dbo.Vacaciones_Cierres', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Vacaciones_Cierres
    (
        CierreID          INT            IDENTITY(1, 1) NOT NULL,
        EmployeeID        INT            NOT NULL,
        EmpleadoPeriodoID INT            NULL,
        Periodo           NVARCHAR(20)   NULL,
        FechaCorte        DATE           NOT NULL,
        DiasDevengados    DECIMAL(10, 2) NOT NULL
            CONSTRAINT DF_Cierre_Devengados DEFAULT (0),
        DiasGozados       DECIMAL(10, 2) NOT NULL
            CONSTRAINT DF_Cierre_Gozados DEFAULT (0),
        DiasCompensados   DECIMAL(10, 2) NOT NULL
            CONSTRAINT DF_Cierre_Compensados DEFAULT (0),
        SaldoCierre       DECIMAL(10, 2) NOT NULL
            CONSTRAINT DF_Cierre_Saldo DEFAULT (0),
        MovimientoID      INT            NULL,
        CerradoPor        NVARCHAR(150)  NULL,
        CerradoEl         DATETIME2      NOT NULL
            CONSTRAINT DF_Cierre_CerradoEl DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_Vacaciones_Cierres PRIMARY KEY CLUSTERED (CierreID)
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Cierre_Empleados'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Cierres'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Cierres WITH CHECK
        ADD CONSTRAINT FK_Cierre_Empleados FOREIGN KEY (EmployeeID)
        REFERENCES dbo.Empleados (EmployeeID);');

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Cierre_EmpleadoPeriodo'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Cierres'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Cierres WITH CHECK
        ADD CONSTRAINT FK_Cierre_EmpleadoPeriodo FOREIGN KEY (EmpleadoPeriodoID)
        REFERENCES dbo.EmpleadoPeriodos (PeriodoID);');

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_Cierre_Movimiento'
                 AND parent_object_id = OBJECT_ID(N'dbo.Vacaciones_Cierres'))
    EXEC(N'ALTER TABLE dbo.Vacaciones_Cierres WITH CHECK
        ADD CONSTRAINT FK_Cierre_Movimiento FOREIGN KEY (MovimientoID)
        REFERENCES dbo.Vacaciones_Movimientos (MovimientoID);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'UX_Cierre_Empleado_Fecha'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Cierres'))
    EXEC(N'CREATE UNIQUE NONCLUSTERED INDEX UX_Cierre_Empleado_Fecha
        ON dbo.Vacaciones_Cierres (EmployeeID, FechaCorte);');

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = N'IX_Cierre_EmpleadoPeriodo'
                 AND object_id = OBJECT_ID(N'dbo.Vacaciones_Cierres'))
    EXEC(N'CREATE NONCLUSTERED INDEX IX_Cierre_EmpleadoPeriodo
        ON dbo.Vacaciones_Cierres (EmpleadoPeriodoID);');

COMMIT TRANSACTION;
GO

PRINT '36 aplicado: Vacaciones_Movimientos + Solicitud_Asignaciones + Vacaciones_Cierres.';
GO

-- ---------------------------------------------------------------------------
-- Validacion manual (solo lectura; NO forma parte de la migracion).
-- Ejecutar cuando el motor ya haya generado movimientos:
--
--   -- 1) Traspaso neto cero por referencia:
--   SELECT ReferenciaTipo, ReferenciaID, SUM(Dias) AS Neto, COUNT(*) AS Filas
--   FROM dbo.Vacaciones_Movimientos
--   WHERE TipoMovimiento = 'Traspaso' AND Estado = 'Vigente'
--   GROUP BY ReferenciaTipo, ReferenciaID
--   HAVING SUM(Dias) <> 0 OR COUNT(*) <> 2;   -- debe devolver 0 filas
--
--   -- 2) Compensacion sobre vencidas: debe fallar por CK_Mov_Compensacion_Legales
--   --    INSERT ... TipoMovimiento='Compensacion', Bolsa='Legales_Vencidas' ...
--
--   -- 3) Saldo calculado por colaborador (contrastar Erick 30/25 y Minaya 29):
--   SELECT e.EmployeeID, e.FullName,
--          SUM(CASE WHEN m.Estado='Vigente' THEN m.Dias ELSE 0 END) AS SaldoCalculado
--   FROM dbo.Empleados e
--   LEFT JOIN dbo.Vacaciones_Movimientos m ON m.EmployeeID = e.EmployeeID
--   WHERE e.FullName LIKE '%Erick%' OR e.FullName LIKE '%Minaya%'
--   GROUP BY e.EmployeeID, e.FullName;
-- ---------------------------------------------------------------------------
