-- Repuebla Vacaciones_Movimientos desde Vacaciones_LedgerFinal.
-- Son movimientos temporales de corte. No crean solicitudes ni asignaciones.
-- Solo periodos con SaldoPendiente <> 0.
-- Se omiten las filas donde aparecen Compensadas o Acumuladas.
-- El Saldo oficial del Ledger se mantiene tal como esta.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;

DECLARE @Aplicar BIT = 0;
DECLARE @Ahora DATETIME2 = SYSUTCDATETIME();
DECLARE @Actor NVARCHAR(100) = N'corte-ledger';

IF OBJECT_ID('tempdb..#Periods') IS NOT NULL DROP TABLE #Periods;
IF OBJECT_ID('tempdb..#Rows') IS NOT NULL DROP TABLE #Rows;

CREATE TABLE #Periods (EmployeeID INT, Periodo NVARCHAR(20), PRIMARY KEY (EmployeeID, Periodo));
INSERT INTO #Periods
SELECT DISTINCT l.EmployeeID, l.Periodo
FROM Vacaciones_LedgerFinal l
WHERE l.EsVigente = 1
  AND l.SaldoPendiente <> 0
  AND l.Tipo IN ('Legales','Legales_Vencidas');

CREATE TABLE #Rows (
    EmployeeID INT, Periodo NVARCHAR(20), Tipo VARCHAR(30),
    Ganadas DECIMAL(10,2), Tomadas DECIMAL(10,2), Compensadas DECIMAL(10,2),
    Adelantadas DECIMAL(10,2), Vencidas DECIMAL(10,2), Acumuladas DECIMAL(10,2),
    SaldoPendiente DECIMAL(10,2),
    InicioPeriodo DATE, FinPeriodo DATE, MaximoGoce DATE
);

INSERT INTO #Rows
SELECT l.EmployeeID,l.Periodo,l.Tipo,l.Ganadas,l.Tomadas,l.Compensadas,l.Adelantadas,l.Vencidas,l.Acumuladas,l.SaldoPendiente,
       l.InicioPeriodo,l.FinPeriodo,l.MaximoGoce
FROM Vacaciones_LedgerFinal l
JOIN #Periods p ON p.EmployeeID=l.EmployeeID AND p.Periodo=l.Periodo
WHERE l.EsVigente=1 AND l.Tipo IN ('Legales','Legales_Vencidas');

BEGIN TRANSACTION;

DELETE FROM Vacaciones_Movimientos WHERE CreadoPor = @Actor;

-- Ganadas de Legales.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Ganadas','Legales',Periodo,
       COALESCE(FinPeriodo,InicioPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Ganadas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales' AND Ganadas>0 AND Compensadas=0 AND Acumuladas=0;

-- Tomadas normales de Legales (sin Adelantadas).
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Tomadas','Legales',Periodo,
       COALESCE(InicioPeriodo,FinPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Tomadas-Adelantadas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales' AND Tomadas>Adelantadas AND Compensadas=0 AND Acumuladas=0;

-- Adelantadas como Tomadas de bolsa Adelantadas.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Tomadas','Adelantadas',Periodo,
       COALESCE(InicioPeriodo,FinPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Adelantadas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales' AND Adelantadas>0 AND Compensadas=0 AND Acumuladas=0;

-- Vencidas de Legales.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Vencidas','Legales',Periodo,
       COALESCE(MaximoGoce,FinPeriodo,InicioPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Vencidas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales' AND Vencidas>0 AND Compensadas=0 AND Acumuladas=0;

-- Ganadas de Legales_Vencidas.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Ganadas','Legales_Vencidas',Periodo,
       COALESCE(MaximoGoce,FinPeriodo,InicioPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Ganadas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales_Vencidas' AND Ganadas>0 AND Compensadas=0 AND Acumuladas=0;

-- Tomadas de Legales_Vencidas.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Tomadas','Legales_Vencidas',Periodo,
       COALESCE(InicioPeriodo,FinPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       Tomadas,'Corte',NULL,N'Corte desde Ledger','Vigente',@Actor,@Ahora
FROM #Rows
WHERE Tipo='Legales_Vencidas' AND Tomadas>0 AND Compensadas=0 AND Acumuladas=0;

-- Saldo de apertura para filas omitidas por Compensadas/Acumuladas.
INSERT INTO Vacaciones_Movimientos
    (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl)
SELECT EmployeeID,'Ganadas',Tipo,Periodo,
       COALESCE(MaximoGoce,FinPeriodo,InicioPeriodo,TRY_CONVERT(date,LEFT(Periodo,4)+'-01-01')),
       SaldoPendiente,'Corte',NULL,N'Saldo de corte','Vigente',@Actor,@Ahora
FROM #Rows
WHERE (Compensadas<>0 OR Acumuladas<>0) AND SaldoPendiente<>0;
UPDATE Solicitudes_Vacaciones
SET EstadoMapeo = 'Corte'
WHERE Status = 'approved';

SELECT COUNT(*) AS FilasOmitidas
FROM #Rows
WHERE Compensadas<>0 OR Acumuladas<>0;

SELECT EmployeeID, Periodo, Tipo, Ganadas, Tomadas, Compensadas, Adelantadas, Vencidas, Acumuladas
FROM #Rows
WHERE Compensadas<>0 OR Acumuladas<>0
ORDER BY EmployeeID, Periodo, Tipo;

SELECT TipoMovimiento, Bolsa, COUNT(*) AS N, SUM(Dias) AS Dias
FROM Vacaciones_Movimientos
WHERE CreadoPor = @Actor
GROUP BY TipoMovimiento, Bolsa
ORDER BY TipoMovimiento, Bolsa;

IF @Aplicar = 1 COMMIT TRANSACTION; ELSE ROLLBACK TRANSACTION;

SELECT CASE WHEN @Aplicar = 1 THEN 'APLICADO' ELSE 'SIMULACION (ROLLBACK)' END AS Modo;

