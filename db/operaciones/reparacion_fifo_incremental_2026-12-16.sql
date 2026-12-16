/*
  Reparacion focalizada y append-only del FIFO incremental.
  PREPARACION: @Aplicar=0. Manifiesto contrastado con los CSV 01-08 del preflight de 16/12.
  Los 19 casos antes bloqueados quedan clasificados: 13 reatribuciones ejecutables y seis
  atribuciones legítimas que se preservan (cinco incrementos Truncas y la solicitud 36929).

  Referencia: fotografia conciliada posterior al corte 14/12 seleccionada por el preflight.
  No usar Backup_Corte20261214 como saldo posterior al corte. No tocar LedgerFinal,
  apertura 847, corte 100, Indicadores ni Motor de Correo.

  Una atribucion en la misma dimension cuyo unico cambio sea
  el incremento de dias no se repara: se conserva el movimiento y la reproyeccion refleja
  el incremento. Cambios entre Legales y Truncas requieren confirmar efecto en la cuenta,
  derechos y earning period; no inferir que son equivalentes.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Aplicar bit = 0; -- Interruptor de escritura, deshabilitado por defecto.
DECLARE @Actor nvarchar(150) = N'ReparacionFIFO_20261216';
DECLARE @Motivo nvarchar(500) = N'Reatribucion focalizada aprobada contra la fotografia conciliada posterior al corte 14/12.';

/*
  Manifiesto completo del preflight. Los casos BLOQUEADA/NUEVA/INCREMENTO_MISMA_DIMENSION
  no alimentan @Plan. Todo saldo y cuenta se identifica explicitamente; NULL no es cero.
  SaldoAntes/Despues son por cuenta (Employee, vinculo, earning period, periodo y bolsa).
*/
DECLARE @Manifiesto TABLE
(
    EmployeeID int NOT NULL,
    VacationID int NOT NULL,
    Estado varchar(40) NOT NULL,
    ClasificacionOrigen nvarchar(50) NOT NULL,
    MovimientoIncorrectoVigente int NOT NULL,
    TempMovimientoReferenciaCorte int NULL,
    DiasVigentes decimal(12,4) NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodMovimiento nvarchar(40) NULL,
    Evidencia nvarchar(1000) NOT NULL,
    PRIMARY KEY (EmployeeID, VacationID),
    UNIQUE (MovimientoIncorrectoVigente)
);

DECLARE @Plan TABLE
(
    EmployeeID int NOT NULL,
    VacationID int NOT NULL,
    OriginalMovementID int NOT NULL,
    ExpectedOriginalDays decimal(12,4) NOT NULL,
    ReplacementDays decimal(12,4) NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    MovementEarningPeriodId nvarchar(40) NULL,
    NewPostingKey nvarchar(200) NOT NULL,
    ReversalPostingKey nvarchar(200) NOT NULL,
    Reason nvarchar(500) NOT NULL,
    PRIMARY KEY (EmployeeID, VacationID),
    UNIQUE (OriginalMovementID),
    UNIQUE (NewPostingKey),
    UNIQUE (ReversalPostingKey)
);

DECLARE @Asignaciones TABLE
(
    AsignacionRowID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    VacationID int NOT NULL,
    Bolsa varchar(20) NOT NULL,
    Periodo nvarchar(20) NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NULL,
    Dias decimal(12,4) NOT NULL
);

DECLARE @AsignacionOrigen TABLE
(
    SourceRowID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    VacationID int NOT NULL,
    Bolsa varchar(20) NOT NULL,
    Periodo nvarchar(20) NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NULL,
    Dias decimal(12,4) NOT NULL
);

DECLARE @SaldosEsperados TABLE
(
    SaldoRowID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    EmployeeID int NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NULL,
    Periodo nvarchar(20) NOT NULL,
    Bolsa varchar(20) NOT NULL,
    SaldoAntes decimal(12,4) NOT NULL,
    SaldoDespues decimal(12,4) NOT NULL,
    ReservasAntes decimal(12,4) NOT NULL,
    ReservasDespues decimal(12,4) NOT NULL,
    TruncasAntes decimal(12,4) NOT NULL,
    TruncasDespues decimal(12,4) NOT NULL,
    Evidencia nvarchar(500) NOT NULL
);

DECLARE @NegativosPreflight TABLE
(
    NegativoRowID int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    EmployeeID int NOT NULL,
    VacationID int NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NOT NULL,
    Periodo nvarchar(20) NOT NULL,
    TipoLedger varchar(30) NOT NULL,
    SaldoActual decimal(12,4) NOT NULL,
    AdelantadasActuales decimal(12,4) NOT NULL,
    Estado varchar(30) NOT NULL,
    Evidencia nvarchar(300) NOT NULL
);

/*
  Evidencia de control y clasificación recibida del preflight (no son filas ejecutables):
  54 solicitudes / 52 colaboradores; 18 reatribuciones de igual total, 11 incrementos con
  diferencia de asignacion, 22 nuevas, 3 reprocesos sin cambio. 20 periodos negativos
  posteriores al corte; 4 negativos previos por adelantos excluidos salvo evidencia.
  Conteos conciliados con CSV 01: 54 solicitudes / 52 colaboradores; 18 reatribuciones,
  11 incrementos con diferencias, 22 nuevas y 3 reprocesos sin cambio. CSV 04: 20 cuentas
  negativas posteriores al corte, todas con AdelantadasActuales=0. Los cuatro negativos
  preexistentes por adelantos no forman parte de estas 20 filas y se excluyen.

  Estados del manifiesto: REPARABLE, BLOQUEADA, CORRECTA, INCREMENTO_MISMA_DIMENSION,
  NUEVA, REPROCESO_SIN_CAMBIO, EXCLUIDA_ADELANTO. Solo REPARABLE puede alimentar @Plan.
  Casos conocidos: Bianco 13664/35604 (21454 movimiento temporal del corte; 27418 vigente,
  Legal 2025-2026 -> Legal 2024-2025, 2 dias); Erick 6887/34350 preservar (saldo 21).
  Fanny 6694/37821, Tula 13571/33163 y Michelle 13675/33162 son casos focales REPARABLES:
  CSV 03 acredita asignacion efectiva; CSV 04 acredita cuentas fuente/destino existentes.
  El detalle 05-08 valida ahora los trece casos negativos restantes; los incrementos de
  15066/18006/18085/19477/19906 y 16335/36929 se conservan sin reatribucion. No convertir
  incrementos de dias calendario en dias efectivos ni tratar Legales y Truncas como equivalentes.
  Joselyn 12484/37023: el goce 27528 se reatribuye 6.6666 a Legales 2025-2026 y 1.3334 a
  Truncas 2026-2027. El negativo 2024-2025 de 1.3334 procede exclusivamente de 27450,
  totalmente revertido por 27527, y requiere SOLO_REPROYECCION. Los cambios Legales/Truncas incluidos en el plan restauran
  dimensiones acreditadas por la asignacion conciliada del corte; no se consideran bolsas
  equivalentes: la proyeccion debe actualizar SaldoPendiente y Truncas por separado.

  Los INSERT del manifiesto, plan, origen, propuesta, cuentas y negativos están poblados abajo.
*/

  INSERT @Manifiesto (EmployeeID,VacationID,Estado,ClasificacionOrigen,MovimientoIncorrectoVigente,TempMovimientoReferenciaCorte,DiasVigentes,VinculoLaboralId,EarningPeriodMovimiento,Evidencia) VALUES
(6694,37821,N'REPARABLE',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29259,21522,14,N'BUK:6694:2023-06-14',N'2023-2024',N'Incremento total 14; destino Legal 2025-2026; saldo proyectado 4.9167'),
(6706,36924,N'REPARABLE',N'SOLICITUD_NUEVA',27522,NULL,9,N'BUK:6706:2019-09-10',N'2020-2021',N'Goce efectivo 9; FIFO elegible 2025-2026, saldo 12.9167 antes y 3.9167 despues; cuentas vencidas agotadas.'),
(6731,36365,N'REPARABLE',N'SOLICITUD_NUEVA',29266,NULL,1,N'BUK:6731:2020-10-01',N'2021-2022',N'Goce efectivo 1; FIFO elegible 2025-2026, saldo 26.3333 antes y 25.3333 despues. Preservar 1 contabilizado, no los 19 dias calendario.'),
(6796,37221,N'REPARABLE',N'SOLICITUD_NUEVA',27532,NULL,1,N'BUK:6796:2019-01-03',N'2022-2023',N'Goce efectivo 1; FIFO elegible 2025-2026, saldo 8 antes y 7 despues; cuentas vencidas agotadas.'),
(6838,37980,N'REPARABLE',N'SOLICITUD_NUEVA',27546,NULL,1,N'BUK:6838:2013-08-09',N'2014-2015',N'Goce efectivo 1; FIFO elegible 2025-2026, saldo 9 antes y 8 despues.'),
(6887,34350,N'CORRECTA',N'SOLICITUD_NUEVA',27518,NULL,1,N'BUK:6887:2020-01-01',N'2025-2026',N'SOLICITUD_NUEVA: Erick control; preservar asignacion y saldo 21'),
(6959,37749,N'REPARABLE',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29257,21519,3,N'BUK:6959:2017-11-01',N'2018-2019',N'Goce efectivo 3; restaurar Legales_Vencidas/2024-2025 del corte; saldo 14 antes y 11 despues. Preservar 3 contabilizados.'),
(6986,36957,N'REPARABLE',N'SOLICITUD_NUEVA',29245,NULL,3,N'BUK:6986:2021-07-08',N'2024-2025',N'Goce efectivo 3; el lote Legales_Vencidas/2021-2022 tiene MaxUseDate 2023-07-07 y queda excluido. Asignar los 3 a Legales/2025-2026; también excluir Legal 2024-2025 por MaxUseDate vencida.'),
(7061,37419,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27462,21516,2,N'BUK:7061:2021-05-17',N'2021-2022',N'Goce efectivo 2; destino Legales_Vencidas/2024-2025/EP2024-2025, saldo 9 antes y 7 despues. El EP2025-2026 del temp no corresponde a la cuenta vigente.'),
(7069,37719,N'REPARABLE',N'SOLICITUD_NUEVA',27542,NULL,4,N'BUK:7069:2021-04-06',N'2022-2023',N'Goce efectivo 4; FIFO elegible 2025-2026, saldo 8.8334 antes y 4.8334 despues.'),
(12243,37552,N'NUEVA',N'SOLICITUD_NUEVA',29253,NULL,3,N'BUK:12243:2021-11-02',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(12484,37023,N'REPARABLE',N'SOLICITUD_NUEVA',27528,NULL,8,N'BUK:12484:2022-02-01',N'2022-2023',N'Goce efectivo 8: 6.6666 Legal/2025-2026 y 1.3334 Truncas/2026-2027, ambos vigentes al 02/12; EP mixtos implican MovementEarningPeriodId NULL. 27450 fue revertido totalmente por 27527; residual 1.3334 se limpia en reproyeccion.'),
(12680,37553,N'REPARABLE',N'SOLICITUD_NUEVA',29254,NULL,1,N'BUK:12680:2024-02-26',N'2024-2025',N'Goce efectivo 1, no los 8 dias calendario. FIFO elegible Truncas/2026-2027 al 16/12; Legal 2024-2025 vencido y 2025-2026 agotado. Es derecho proporcional reconocido, no adelanto.'),
(12829,34713,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27414,21420,9,N'BUK:12829:2022-04-01',N'2024-2025',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(12843,37824,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27479,21523,3,N'BUK:12843:2022-04-01',N'2023-2024',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(13068,36928,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27444,21509,1,N'BUK:13068:2022-07-01',N'2022-2023',N'Goce efectivo 1; destino Legales_Vencidas/2024-2025/EP2024-2025, saldo 5 antes y 4 despues. El EP2025-2026 del temp no corresponde; 19839 Anulado se excluye y 27444 es la fuente efectiva.'),
(13399,38014,N'REPARABLE',N'SOLICITUD_NUEVA',27550,NULL,1,N'BUK:13399:2022-09-29',N'2023-2024',N'Goce efectivo 1; FIFO elegible 2025-2026, saldo 3.25 antes y 2.25 despues.'),
(13571,33163,N'REPARABLE',N'SOLICITUD_NUEVA',29232,NULL,10,N'BUK:13571:2023-01-02',N'2023-2024',N'10 dias conservados; aplicar 2025-2026 Legal con 27 dias proximos a vencer; saldo proyectado 17'),
(13664,35604,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27418,21454,2,N'BUK:13664:2023-01-19',N'2024-2025',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(13675,33162,N'REPARABLE',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29230,21366,3,N'BUK:13675:2023-01-23',N'2023-2024',N'Incremento total 3 conservado; destino Legal 2025-2026; saldo proyectado 11'),
(13879,36370,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27430,21482,9,N'BUK:13879:2026-04-09',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(14113,37089,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27452,21512,1,N'BUK:14113:2026-08-01',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(14372,37683,N'REPARABLE',N'SOLICITUD_NUEVA',29268,NULL,1,N'BUK:14372:2023-08-23',N'2023-2024',N'Goce efectivo 1; FIFO elegible 2025-2026, saldo 19 antes y 18 despues.'),
(14915,28443,N'CORRECTA',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION',27407,21314,13,N'BUK:14915:2025-09-25',N'2025-2026',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION: REPROCESO_SIN_CAMBIO_DE_ASIGNACION'),
(14948,37188,N'NUEVA',N'SOLICITUD_NUEVA',29251,NULL,2,N'BUK:14948:2024-02-26',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(15066,36759,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29239,21500,3,N'BUK:15066:2025-03-13',N'2026-2027',N'Conservar 3 efectivos en Truncas/2026-2027: derecho proporcional vigente y sin devengo Legal 2026-2027; no convertir bolsas por equivalencia de saldo.'),
(15169,37353,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27460,21515,5,N'BUK:15169:2026-08-01',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(16165,36898,N'NUEVA',N'SOLICITUD_NUEVA',27520,NULL,1,N'BUK:16165:2024-10-16',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(16335,36929,N'CORRECTA',N'REATRIBUCION_MISMO_TOTAL',27524,14016,1,N'BUK:16335:2024-12-11',N'2025-2026',N'Conservar Legales/2025-2026: derecho Legal positivo con movimiento fechado 30/11, previo al goce 02/12; saldo Legal 26 y Truncas 0. La transicion posterior al corte fue legitima.'),
(16612,36893,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29241,21504,16,N'BUK:16612:2025-02-04',N'2025-2026',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION: INCREMENTO_Y_CAMBIO_DE_ATRIBUCION'),
(16661,37287,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27458,21514,7,N'BUK:16661:2025-02-21',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(16680,36299,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27428,21477,6,N'BUK:16680:2025-02-27',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(17082,32438,N'NUEVA',N'SOLICITUD_NUEVA',29264,NULL,1,N'BUK:17082:2025-06-02',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(17109,37551,N'CORRECTA',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION',27466,21518,3,N'BUK:17109:2025-11-01',N'2025-2026',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION: REPROCESO_SIN_CAMBIO_DE_ASIGNACION'),
(17115,38178,N'NUEVA',N'SOLICITUD_NUEVA',29270,NULL,1,N'BUK:17115:2025-06-13',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(17119,36895,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29243,21505,16,N'BUK:17119:2025-06-16',N'2025-2026',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION: INCREMENTO_Y_CAMBIO_DE_ATRIBUCION'),
(17389,36298,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29236,21476,3,N'BUK:17389:2025-08-08',N'2025-2026',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION: INCREMENTO_Y_CAMBIO_DE_ATRIBUCION'),
(17715,36529,N'CORRECTA',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION',27432,21488,8,N'BUK:17715:2025-11-11',N'2025-2026',N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION: REPROCESO_SIN_CAMBIO_DE_ASIGNACION'),
(17760,38013,N'NUEVA',N'SOLICITUD_NUEVA',29261,NULL,6,N'BUK:17760:2025-11-19',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(17955,37881,N'NUEVA',N'SOLICITUD_NUEVA',27544,NULL,2,N'BUK:17955:2025-12-19',N'2025-2026',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(17995,32008,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27409,21334,5,N'BUK:17995:2026-01-07',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(18006,36965,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29247,21510,3,N'BUK:18006:2026-01-15',N'2026-2027',N'Conservar 3 efectivos en Truncas/2026-2027: derecho proporcional vigente y sin devengo Legal en el periodo.'),
(18022,35968,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27420,21465,1,N'BUK:18022:2026-01-26',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(18022,36001,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27422,21467,1,N'BUK:18022:2026-01-26',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(18085,36297,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',27424,21475,15,N'BUK:18085:2026-02-10',N'2026-2027',N'Conservar 15 efectivos en Truncas/2026-2027: unico derecho positivo elegible al inicio 01/12; sin derecho Legal del periodo.'),
(18288,37819,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27475,21521,1,N'BUK:18288:2026-03-10',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(19377,36927,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27442,21508,6,N'BUK:19377:2026-04-28',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(19410,37452,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27464,21517,8,N'BUK:19410:2026-04-28',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(19477,36990,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29249,21511,16,N'BUK:19477:2026-04-29',N'2026-2027',N'Conservar 16 efectivos en Truncas/2026-2027: derecho proporcional disponible y sin devengo Legal; no reemplazar por los 17 dias calendario.'),
(19906,35571,N'INCREMENTO_MISMA_DIMENSION',N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',29234,21453,3,N'BUK:19906:2026-05-18',N'2026-2027',N'Conservar 3 efectivos en Truncas/2026-2027: derecho proporcional disponible y sin devengo Legal; no reemplazar por los 14 dias calendario.'),
(20336,37122,N'REPARABLE',N'REATRIBUCION_MISMO_TOTAL',27454,21513,1,N'BUK:20336:2026-06-03',N'2026-2027',N'REATRIBUCION_MISMO_TOTAL: REATRIBUCION_MISMO_TOTAL'),
(21820,37652,N'NUEVA',N'SOLICITUD_NUEVA',27540,NULL,1,N'BUK:21820:2026-08-05',N'2026-2027',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(24756,37650,N'NUEVA',N'SOLICITUD_NUEVA',27536,NULL,1,N'BUK:24756:2026-11-02',N'2026-2027',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado'),
(24756,37651,N'NUEVA',N'SOLICITUD_NUEVA',27538,NULL,1,N'BUK:24756:2026-11-02',N'2026-2027',N'SOLICITUD_NUEVA: Posterior al corte; sin defecto demostrado');
INSERT @NegativosPreflight (EmployeeID,VacationID,VinculoLaboralId,EarningPeriodId,Periodo,TipoLedger,SaldoActual,AdelantadasActuales,Estado,Evidencia) VALUES
(6694,37821,N'BUK:6694:2023-06-14',N'2023-2024',N'2023-2024',N'Legales',-14.0000,0.0000,N'EN_PLAN',N'Fanny 37821: traslado de 14 dias a 2025-2026 sustentado por CSV04'),
(6706,36924,N'BUK:6706:2019-09-10',N'2020-2021',N'2020-2021',N'Legales',-9.0000,0.0000,N'EN_PLAN',N'Solicitud 36924: liberar cuenta fuente y atribuir FIFO a 2025-2026.'),
(6731,36365,N'BUK:6731:2020-10-01',N'2021-2022',N'2021-2022',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 36365: conservar 1 dia efectivo; atribuir FIFO a 2025-2026.'),
(6796,37221,N'BUK:6796:2019-01-03',N'2022-2023',N'2022-2023',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 37221: liberar cuenta fuente y atribuir FIFO a 2025-2026.'),
(6838,37980,N'BUK:6838:2013-08-09',N'2014-2015',N'2014-2015',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 37980: liberar cuenta fuente y atribuir FIFO a 2025-2026.'),
(6959,37749,N'BUK:6959:2017-11-01',N'2018-2019',N'2018-2019',N'Legales',-3.0000,0.0000,N'EN_PLAN',N'Solicitud 37749: liberar cuenta fuente y consumir 3 en Legales_Vencidas 2024-2025.'),
(6986,36957,N'BUK:6986:2021-07-08',N'2024-2025',N'2024-2025',N'Legales',-3.0000,0.0000,N'EN_PLAN',N'Solicitud 36957: liberar cuenta fuente; no consumir 0.08 vencidos (MaxUseDate 2023-07-07). Consumir 3 en Legales 2025-2026.'),
(7061,37419,N'BUK:7061:2021-05-17',N'2021-2022',N'2021-2022',N'Legales',-2.0000,0.0000,N'EN_PLAN',N'Solicitud 37419: liberar cuenta fuente y consumir 2 en cuenta legal vencida 2024-2025.'),
(7069,37719,N'BUK:7069:2021-04-06',N'2022-2023',N'2022-2023',N'Legales',-4.0000,0.0000,N'EN_PLAN',N'Solicitud 37719: liberar cuenta fuente y atribuir FIFO a 2025-2026.'),
(12484,37023,N'BUK:12484:2022-02-01',N'2022-2023',N'2022-2023',N'Legales',-8.0000,0.0000,N'EN_PLAN',N'Solicitud 37023: 6.6666 a Legales 2025-2026 y 1.3334 a Truncas 2026-2027.'),
(12484,37023,N'BUK:12484:2022-02-01',N'2024-2025',N'2024-2025',N'Legales',-1.3334,0.0000,N'SOLO_REPROYECCION',N'27450 asigno 1.3334 a 2024-2025 y fue revertido totalmente por 27527; proyector oficial debe limpiar esta dimension huerfana tras la reparacion de 37023.'),
(12680,37553,N'BUK:12680:2024-02-26',N'2024-2025',N'2024-2025',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 37553: reatribuir 1 dia efectivo a Truncas proporcionales 2026-2027.'),
(12829,34713,N'BUK:12829:2022-04-01',N'2024-2025',N'2024-2025',N'Legales',-9.0000,0.0000,N'EN_PLAN',N'Solicitud 34713 vinculada por asignacion efectiva'),
(12843,37824,N'BUK:12843:2022-04-01',N'2023-2024',N'2023-2024',N'Legales',-3.0000,0.0000,N'EN_PLAN',N'Solicitud 37824 vinculada por asignacion efectiva'),
(13068,36928,N'BUK:13068:2022-07-01',N'2022-2023',N'2022-2023',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 36928 vigente 27444; excluir 19839 Anulado.'),
(13399,38014,N'BUK:13399:2022-09-29',N'2023-2024',N'2023-2024',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 38014: liberar cuenta fuente y atribuir FIFO a 2025-2026.'),
(13571,33163,N'BUK:13571:2023-01-02',N'2023-2024',N'2023-2024',N'Legales',-10.0000,0.0000,N'EN_PLAN',N'Tula 33163: traslado de 10 dias a 2025-2026 sustentado por CSV04'),
(13664,35604,N'BUK:13664:2023-01-19',N'2024-2025',N'2024-2025',N'Legales',-2.0000,0.0000,N'EN_PLAN',N'Solicitud 35604 vinculada por asignacion efectiva'),
(13675,33162,N'BUK:13675:2023-01-23',N'2023-2024',N'2023-2024',N'Legales',-3.0000,0.0000,N'EN_PLAN',N'Michelle 33162: traslado de 3 dias a 2025-2026 sustentado por CSV04'),
(14372,37683,N'BUK:14372:2023-08-23',N'2023-2024',N'2023-2024',N'Legales',-1.0000,0.0000,N'EN_PLAN',N'Solicitud 37683: liberar cuenta fuente y atribuir FIFO a 2025-2026.');
INSERT @Plan (EmployeeID,VacationID,OriginalMovementID,ExpectedOriginalDays,ReplacementDays,VinculoLaboralId,MovementEarningPeriodId,NewPostingKey,ReversalPostingKey,Reason) VALUES
(12829,34713,27414,9.0000,9.0000,N'BUK:12829:2022-04-01',N'2025-2026',N'FIFORepair:20261216:34713',N'FIFORepair:20261216:34713:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(6694,37821,29259,14.0000,14.0000,N'BUK:6694:2023-06-14',N'2025-2026',N'FIFORepair:20261216:37821',N'FIFORepair:20261216:37821:REV',N'Reatribuir los 14 dias efectivos a Legales 2025-2026: incluye los 12 del corte y 2 adicionales; saldo destino proyectado 4.9167.'),
(13571,33163,29232,10.0000,10.0000,N'BUK:13571:2023-01-02',N'2025-2026',N'FIFORepair:20261216:33163',N'FIFORepair:20261216:33163:REV',N'Reatribuir los 10 dias efectivos a Legales 2025-2026 con saldo existente 27; conservar Truncas del periodo 2026-2027.'),
(13675,33162,29230,3.0000,3.0000,N'BUK:13675:2023-01-23',N'2025-2026',N'FIFORepair:20261216:33162',N'FIFORepair:20261216:33162:REV',N'Reatribuir los 3 dias efectivos a Legales 2025-2026: incluye el dia del corte y 2 adicionales; saldo destino proyectado 11.'),
(12843,37824,27479,3.0000,3.0000,N'BUK:12843:2022-04-01',N'2025-2026',N'FIFORepair:20261216:37824',N'FIFORepair:20261216:37824:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(13664,35604,27418,2.0000,2.0000,N'BUK:13664:2023-01-19',N'2025-2026',N'FIFORepair:20261216:35604',N'FIFORepair:20261216:35604:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(13879,36370,27430,9.0000,9.0000,N'BUK:13879:2026-04-09',N'2026-2027',N'FIFORepair:20261216:36370',N'FIFORepair:20261216:36370:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(14113,37089,27452,1.0000,1.0000,N'BUK:14113:2026-08-01',N'2026-2027',N'FIFORepair:20261216:37089',N'FIFORepair:20261216:37089:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(15169,37353,27460,5.0000,5.0000,N'BUK:15169:2026-08-01',N'2026-2027',N'FIFORepair:20261216:37353',N'FIFORepair:20261216:37353:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(16661,37287,27458,7.0000,7.0000,N'BUK:16661:2025-02-21',N'2026-2027',N'FIFORepair:20261216:37287',N'FIFORepair:20261216:37287:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(16680,36299,27428,6.0000,6.0000,N'BUK:16680:2025-02-27',N'2026-2027',N'FIFORepair:20261216:36299',N'FIFORepair:20261216:36299:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(17995,32008,27409,5.0000,5.0000,N'BUK:17995:2026-01-07',N'2026-2027',N'FIFORepair:20261216:32008',N'FIFORepair:20261216:32008:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(18022,35968,27420,1.0000,1.0000,N'BUK:18022:2026-01-26',N'2026-2027',N'FIFORepair:20261216:35968',N'FIFORepair:20261216:35968:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(18022,36001,27422,1.0000,1.0000,N'BUK:18022:2026-01-26',N'2026-2027',N'FIFORepair:20261216:36001',N'FIFORepair:20261216:36001:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(18288,37819,27475,1.0000,1.0000,N'BUK:18288:2026-03-10',N'2026-2027',N'FIFORepair:20261216:37819',N'FIFORepair:20261216:37819:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(19377,36927,27442,6.0000,6.0000,N'BUK:19377:2026-04-28',N'2026-2027',N'FIFORepair:20261216:36927',N'FIFORepair:20261216:36927:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(19410,37452,27464,8.0000,8.0000,N'BUK:19410:2026-04-28',N'2026-2027',N'FIFORepair:20261216:37452',N'FIFORepair:20261216:37452:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(20336,37122,27454,1.0000,1.0000,N'BUK:20336:2026-06-03',N'2026-2027',N'FIFORepair:20261216:37122',N'FIFORepair:20261216:37122:REV',N'Restaurar la dimension conciliada del corte; conservar total efectivo.'),
(6706,36924,27522,9.0000,9.0000,N'BUK:6706:2019-09-10',N'2025-2026',N'FIFORepair:20261216:36924',N'FIFORepair:20261216:36924:REV',N'FIFO por cuenta neta: Legales 2025-2026; saldos vencidos previos agotados.'),
(6731,36365,29266,1.0000,1.0000,N'BUK:6731:2020-10-01',N'2025-2026',N'FIFORepair:20261216:36365',N'FIFORepair:20261216:36365:REV',N'Conservar el goce efectivo de 1 día y asignarlo a Legales 2025-2026; no sustituirlo por CalendarDays.'),
(6796,37221,27532,1.0000,1.0000,N'BUK:6796:2019-01-03',N'2025-2026',N'FIFORepair:20261216:37221',N'FIFORepair:20261216:37221:REV',N'FIFO por saldo neto disponible: Legales 2025-2026.'),
(6838,37980,27546,1.0000,1.0000,N'BUK:6838:2013-08-09',N'2025-2026',N'FIFORepair:20261216:37980',N'FIFORepair:20261216:37980:REV',N'FIFO por saldo neto disponible: Legales 2025-2026.'),
(6959,37749,29257,3.0000,3.0000,N'BUK:6959:2017-11-01',N'2024-2025',N'FIFORepair:20261216:37749',N'FIFORepair:20261216:37749:REV',N'Reatribuir el total efectivo de 3 días a Legales_Vencidas 2024-2025; saldo proyectado 11.'),
(6986,36957,29245,3.0000,3.0000,N'BUK:6986:2021-07-08',N'2025-2026',N'FIFORepair:20261216:36957',N'FIFORepair:20261216:36957:REV',N'Excluir Legales_Vencidas/2021-2022: MaxUseDate 2023-07-07. Los 3 días van a Legales 2025-2026; un solo earning period.'),
(7061,37419,27462,2.0000,2.0000,N'BUK:7061:2021-05-17',N'2024-2025',N'FIFORepair:20261216:37419',N'FIFORepair:20261216:37419:REV',N'Reatribuir a la cuenta real Legales_Vencidas 2024-2025/EP2024-2025; evitar el EP incongruente del movimiento temporal.'),
(7069,37719,27542,4.0000,4.0000,N'BUK:7069:2021-04-06',N'2025-2026',N'FIFORepair:20261216:37719',N'FIFORepair:20261216:37719:REV',N'FIFO por saldo neto disponible: Legales 2025-2026.'),
(12484,37023,27528,8.0000,8.0000,N'BUK:12484:2022-02-01',NULL,N'FIFORepair:20261216:37023',N'FIFORepair:20261216:37023:REV',N'Reatribuir 6.6666 a Legales 2025-2026 y 1.3334 a Truncas 2026-2027; EP multiperiodo, NULL.'),
(12680,37553,29254,1.0000,1.0000,N'BUK:12680:2024-02-26',N'2026-2027',N'FIFORepair:20261216:37553',N'FIFORepair:20261216:37553:REV',N'Reatribuir el único día efectivo a Truncas proporcional 2026-2027; no generar adelanto.'),
(13068,36928,27444,1.0000,1.0000,N'BUK:13068:2022-07-01',N'2024-2025',N'FIFORepair:20261216:36928',N'FIFORepair:20261216:36928:REV',N'Reatribuir a Legales_Vencidas 2024-2025/EP2024-2025; excluir movimiento 19839 Anulado.'),
(13399,38014,27550,1.0000,1.0000,N'BUK:13399:2022-09-29',N'2025-2026',N'FIFORepair:20261216:38014',N'FIFORepair:20261216:38014:REV',N'FIFO por saldo neto disponible: Legales 2025-2026.'),
(14372,37683,29268,1.0000,1.0000,N'BUK:14372:2023-08-23',N'2025-2026',N'FIFORepair:20261216:37683',N'FIFORepair:20261216:37683:REV',N'FIFO por saldo neto disponible: Legales 2025-2026.');
INSERT @AsignacionOrigen (VacationID,Bolsa,Periodo,VinculoLaboralId,EarningPeriodId,Dias) VALUES
(34713,N'Legales',N'2024-2025',N'BUK:12829:2022-04-01',N'2024-2025',9.0000),
(37821,N'Legales',N'2023-2024',N'BUK:6694:2023-06-14',N'2023-2024',14.0000),
(33163,N'Legales',N'2023-2024',N'BUK:13571:2023-01-02',N'2023-2024',10.0000),
(33162,N'Legales',N'2023-2024',N'BUK:13675:2023-01-23',N'2023-2024',3.0000),
(37824,N'Legales',N'2023-2024',N'BUK:12843:2022-04-01',N'2023-2024',3.0000),
(35604,N'Legales',N'2024-2025',N'BUK:13664:2023-01-19',N'2024-2025',2.0000),
(36370,N'Truncas',N'2026-2027',N'BUK:13879:2026-04-09',N'2026-2027',9.0000),
(37089,N'Truncas',N'2026-2027',N'BUK:14113:2026-08-01',N'2026-2027',1.0000),
(37353,N'Truncas',N'2026-2027',N'BUK:15169:2026-08-01',N'2026-2027',5.0000),
(37287,N'Truncas',N'2026-2027',N'BUK:16661:2025-02-21',N'2026-2027',7.0000),
(36299,N'Truncas',N'2026-2027',N'BUK:16680:2025-02-27',N'2026-2027',6.0000),
(32008,N'Truncas',N'2026-2027',N'BUK:17995:2026-01-07',N'2026-2027',5.0000),
(35968,N'Truncas',N'2026-2027',N'BUK:18022:2026-01-26',N'2026-2027',1.0000),
(36001,N'Truncas',N'2026-2027',N'BUK:18022:2026-01-26',N'2026-2027',1.0000),
(37819,N'Truncas',N'2026-2027',N'BUK:18288:2026-03-10',N'2026-2027',1.0000),
(36927,N'Truncas',N'2026-2027',N'BUK:19377:2026-04-28',N'2026-2027',6.0000),
(37452,N'Truncas',N'2026-2027',N'BUK:19410:2026-04-28',N'2026-2027',8.0000),
(37122,N'Truncas',N'2026-2027',N'BUK:20336:2026-06-03',N'2026-2027',1.0000),
(36924,N'Legales',N'2020-2021',N'BUK:6706:2019-09-10',N'2020-2021',9.0000),
(36365,N'Legales',N'2021-2022',N'BUK:6731:2020-10-01',N'2021-2022',1.0000),
(37221,N'Legales',N'2022-2023',N'BUK:6796:2019-01-03',N'2022-2023',1.0000),
(37980,N'Legales',N'2014-2015',N'BUK:6838:2013-08-09',N'2014-2015',1.0000),
(37749,N'Legales',N'2018-2019',N'BUK:6959:2017-11-01',N'2018-2019',3.0000),
(36957,N'Legales',N'2024-2025',N'BUK:6986:2021-07-08',N'2024-2025',3.0000),
(37419,N'Legales',N'2021-2022',N'BUK:7061:2021-05-17',N'2021-2022',2.0000),
(37719,N'Legales',N'2022-2023',N'BUK:7069:2021-04-06',N'2022-2023',4.0000),
(37023,N'Legales',N'2022-2023',N'BUK:12484:2022-02-01',N'2022-2023',8.0000),
(37553,N'Legales',N'2024-2025',N'BUK:12680:2024-02-26',N'2024-2025',1.0000),
(36928,N'Legales',N'2022-2023',N'BUK:13068:2022-07-01',N'2022-2023',1.0000),
(38014,N'Legales',N'2023-2024',N'BUK:13399:2022-09-29',N'2023-2024',1.0000),
(37683,N'Legales',N'2023-2024',N'BUK:14372:2023-08-23',N'2023-2024',1.0000);
INSERT @Asignaciones (VacationID,Bolsa,Periodo,VinculoLaboralId,EarningPeriodId,Dias) VALUES
(34713,N'Legales',N'2025-2026',N'BUK:12829:2022-04-01',N'2025-2026',9.0000),
(37821,N'Legales',N'2025-2026',N'BUK:6694:2023-06-14',N'2025-2026',14.0000),
(33163,N'Legales',N'2025-2026',N'BUK:13571:2023-01-02',N'2025-2026',10.0000),
(33162,N'Legales',N'2025-2026',N'BUK:13675:2023-01-23',N'2025-2026',3.0000),
(37824,N'Legales',N'2025-2026',N'BUK:12843:2022-04-01',N'2025-2026',3.0000),
(35604,N'Legales',N'2025-2026',N'BUK:13664:2023-01-19',N'2025-2026',2.0000),
(36370,N'Legales',N'2026-2027',N'BUK:13879:2026-04-09',N'2026-2027',9.0000),
(37089,N'Legales',N'2026-2027',N'BUK:14113:2026-08-01',N'2026-2027',1.0000),
(37353,N'Legales',N'2026-2027',N'BUK:15169:2026-08-01',N'2026-2027',5.0000),
(37287,N'Legales',N'2026-2027',N'BUK:16661:2025-02-21',N'2026-2027',7.0000),
(36299,N'Legales',N'2026-2027',N'BUK:16680:2025-02-27',N'2026-2027',6.0000),
(32008,N'Legales',N'2026-2027',N'BUK:17995:2026-01-07',N'2026-2027',5.0000),
(35968,N'Legales',N'2026-2027',N'BUK:18022:2026-01-26',N'2026-2027',1.0000),
(36001,N'Legales',N'2026-2027',N'BUK:18022:2026-01-26',N'2026-2027',1.0000),
(37819,N'Legales',N'2026-2027',N'BUK:18288:2026-03-10',N'2026-2027',1.0000),
(36927,N'Legales',N'2026-2027',N'BUK:19377:2026-04-28',N'2026-2027',6.0000),
(37452,N'Legales',N'2026-2027',N'BUK:19410:2026-04-28',N'2026-2027',8.0000),
(37122,N'Legales',N'2026-2027',N'BUK:20336:2026-06-03',N'2026-2027',1.0000),
(36924,N'Legales',N'2025-2026',N'BUK:6706:2019-09-10',N'2025-2026',9.0000),
(36365,N'Legales',N'2025-2026',N'BUK:6731:2020-10-01',N'2025-2026',1.0000),
(37221,N'Legales',N'2025-2026',N'BUK:6796:2019-01-03',N'2025-2026',1.0000),
(37980,N'Legales',N'2025-2026',N'BUK:6838:2013-08-09',N'2025-2026',1.0000),
(37749,N'Legales_Vencidas',N'2024-2025',N'BUK:6959:2017-11-01',N'2024-2025',3.0000),

(36957,N'Legales',N'2025-2026',N'BUK:6986:2021-07-08',N'2025-2026',3.0000),
(37419,N'Legales_Vencidas',N'2024-2025',N'BUK:7061:2021-05-17',N'2024-2025',2.0000),
(37719,N'Legales',N'2025-2026',N'BUK:7069:2021-04-06',N'2025-2026',4.0000),
(37023,N'Legales',N'2025-2026',N'BUK:12484:2022-02-01',N'2025-2026',6.6666),
(37023,N'Truncas',N'2026-2027',N'BUK:12484:2022-02-01',N'2026-2027',1.3334),
(37553,N'Truncas',N'2026-2027',N'BUK:12680:2024-02-26',N'2026-2027',1.0000),
(36928,N'Legales_Vencidas',N'2024-2025',N'BUK:13068:2022-07-01',N'2024-2025',1.0000),
(38014,N'Legales',N'2025-2026',N'BUK:13399:2022-09-29',N'2025-2026',1.0000),
(37683,N'Legales',N'2025-2026',N'BUK:14372:2023-08-23',N'2025-2026',1.0000);
INSERT @SaldosEsperados (EmployeeID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa,SaldoAntes,SaldoDespues,ReservasAntes,ReservasDespues,TruncasAntes,TruncasDespues,Evidencia) VALUES
(12829,N'BUK:12829:2022-04-01',N'2024-2025',N'2024-2025',N'Legales',-9.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(6694,N'BUK:6694:2023-06-14',N'2023-2024',N'2023-2024',N'Legales',-14.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta fuente de Fanny liberada'),
(6694,N'BUK:6694:2023-06-14',N'2025-2026',N'2025-2026',N'Legales',18.9167,4.9167,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta destino Fanny y saldo proyectado'),
(13571,N'BUK:13571:2023-01-02',N'2023-2024',N'2023-2024',N'Legales',-10.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta fuente Tula liberada'),
(13571,N'BUK:13571:2023-01-02',N'2025-2026',N'2025-2026',N'Legales',27.0000,17.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta destino Tula y saldo proyectado; no alterar truncas 2026-2027'),
(13675,N'BUK:13675:2023-01-23',N'2023-2024',N'2023-2024',N'Legales',-3.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta fuente Michelle liberada'),
(13675,N'BUK:13675:2023-01-23',N'2025-2026',N'2025-2026',N'Legales',14.0000,11.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; cuenta destino Michelle y saldo proyectado'),
(12829,N'BUK:12829:2022-04-01',N'2025-2026',N'2025-2026',N'Legales',19.3333,10.3333,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(12843,N'BUK:12843:2022-04-01',N'2023-2024',N'2023-2024',N'Legales',-3.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(12843,N'BUK:12843:2022-04-01',N'2025-2026',N'2025-2026',N'Legales',12.7500,9.7500,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(13664,N'BUK:13664:2023-01-19',N'2024-2025',N'2024-2025',N'Legales',-2.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(13664,N'BUK:13664:2023-01-19',N'2025-2026',N'2025-2026',N'Legales',2.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV04; saldo actual + asignacion fuente liberada - propuesta'),
(13879,N'BUK:13879:2026-04-09',N'2026-2027',N'2026-2027',N'Legales',11.6700,11.6700,0.0000,0.0000,20.6700,20.6700,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(14113,N'BUK:14113:2026-08-01',N'2026-2027',N'2026-2027',N'Legales',10.3300,10.3300,0.0000,0.0000,11.3300,11.3300,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(15169,N'BUK:15169:2026-08-01',N'2026-2027',N'2026-2027',N'Legales',6.0800,6.0800,0.0000,0.0000,11.0800,11.0800,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(16661,N'BUK:16661:2025-02-21',N'2026-2027',N'2026-2027',N'Legales',17.6700,17.6700,0.0000,0.0000,24.6700,24.6700,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(16680,N'BUK:16680:2025-02-27',N'2026-2027',N'2026-2027',N'Legales',16.0033,16.0033,0.0000,0.0000,24.1700,24.1700,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(17995,N'BUK:17995:2026-01-07',N'2026-2027',N'2026-2027',N'Legales',23.3300,23.3300,0.0000,0.0000,28.3300,28.3300,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(18022,N'BUK:18022:2026-01-26',N'2026-2027',N'2026-2027',N'Legales',18.7500,18.7500,0.0000,0.0000,26.7500,26.7500,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(18288,N'BUK:18288:2026-03-10',N'2026-2027',N'2026-2027',N'Legales',21.0800,21.0800,0.0000,0.0000,22.0800,22.0800,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(19377,N'BUK:19377:2026-04-28',N'2026-2027',N'2026-2027',N'Legales',12.9100,12.9100,0.0000,0.0000,18.9100,18.9100,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(19410,N'BUK:19410:2026-04-28',N'2026-2027',N'2026-2027',N'Legales',11.0800,11.0800,0.0000,0.0000,19.0800,19.0800,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(20336,N'BUK:20336:2026-06-03',N'2026-2027',N'2026-2027',N'Legales',10.1700,10.1700,0.0000,0.0000,16.1700,16.1700,N'CSV04; Truncas es el derecho reconocido bruto; reasignar el goce no altera ese componente'),
(6706,N'BUK:6706:2019-09-10',N'2020-2021',N'2020-2021',N'Legales',-9.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 9 del movimiento 27522'),
(6706,N'BUK:6706:2019-09-10',N'2025-2026',N'2025-2026',N'Legales',12.9167,3.9167,0.0000,0.0000,0.0000,0.0000,N'CSV08; FIFO elegible; saldo propuesto 3.9167'),
(6731,N'BUK:6731:2020-10-01',N'2021-2022',N'2021-2022',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 29266'),
(6731,N'BUK:6731:2020-10-01',N'2025-2026',N'2025-2026',N'Legales',26.3333,25.3333,0.0000,0.0000,0.0000,0.0000,N'CSV08; FIFO elegible; saldo propuesto 25.3333'),
(6796,N'BUK:6796:2019-01-03',N'2022-2023',N'2022-2023',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 27532'),
(6796,N'BUK:6796:2019-01-03',N'2025-2026',N'2025-2026',N'Legales',8.0000,7.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; FIFO elegible; saldo propuesto 7'),
(6838,N'BUK:6838:2013-08-09',N'2014-2015',N'2014-2015',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 27546'),
(6838,N'BUK:6838:2013-08-09',N'2025-2026',N'2025-2026',N'Legales',9.0000,8.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; FIFO elegible; saldo propuesto 8'),
(6959,N'BUK:6959:2017-11-01',N'2018-2019',N'2018-2019',N'Legales',-3.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 3 del movimiento 29257'),
(6959,N'BUK:6959:2017-11-01',N'2024-2025',N'2024-2025',N'Legales_Vencidas',14.0000,11.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; derecho Carry elegible y saldo propuesto 11'),
(6986,N'BUK:6986:2021-07-08',N'2024-2025',N'2024-2025',N'Legales',-3.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 3 del movimiento 29245'),
(6986,N'BUK:6986:2021-07-08',N'2021-2022',N'2021-2022',N'Legales_Vencidas',0.0800,0.0800,0.0000,0.0000,0.0000,0.0000,N'CSV07/08; conservar 0.08: MaxUseDate 2023-07-07 vencido al goce'),
(6986,N'BUK:6986:2021-07-08',N'2025-2026',N'2025-2026',N'Legales',29.6666,26.6666,0.0000,0.0000,0.0000,0.0000,N'CSV07/08; consumir 3; ambos lotes vencidos excluidos por MaxUseDate'),
(13571,N'BUK:13571:2023-01-02',N'2026-2027',N'2026-2027',N'Legales',28.7500,28.7500,0.0000,0.0000,28.7500,28.7500,N'CSV04; cuenta Tula preservada, truncas posteriores sin cambio'),
(13664,N'BUK:13664:2023-01-19',N'2026-2027',N'2026-2027',N'Legales',27.2500,27.2500,0.0000,0.0000,27.2500,27.2500,N'Control Bianco; saldo oficial y Truncas 27.25 sin cambio'),
(7061,N'BUK:7061:2021-05-17',N'2021-2022',N'2021-2022',N'Legales',-2.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 2 del movimiento 27462'),
(7061,N'BUK:7061:2021-05-17',N'2024-2025',N'2024-2025',N'Legales_Vencidas',9.0000,7.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; saldo propuesta 7'),
(7069,N'BUK:7069:2021-04-06',N'2022-2023',N'2022-2023',N'Legales',-4.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 4 del movimiento 27542'),
(7069,N'BUK:7069:2021-04-06',N'2025-2026',N'2025-2026',N'Legales',8.8334,4.8334,0.0000,0.0000,0.0000,0.0000,N'CSV08; saldo propuesta 4.8334'),
(12484,N'BUK:12484:2022-02-01',N'2022-2023',N'2022-2023',N'Legales',-8.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar los 8 del movimiento efectivo 27528'),
(12484,N'BUK:12484:2022-02-01',N'2025-2026',N'2025-2026',N'Legales',6.6666,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; consumir 6.6666 legales elegibles'),
(12484,N'BUK:12484:2022-02-01',N'2026-2027',N'2026-2027',N'Legales',26.2500,24.9166,0.0000,0.0000,26.2500,26.2500,N'CSV08; consumir 1.3334 de Truncas; no modificar el derecho bruto'),
(12680,N'BUK:12680:2024-02-26',N'2024-2025',N'2024-2025',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 29254'),
(12680,N'BUK:12680:2024-02-26',N'2026-2027',N'2026-2027',N'Legales',22.9967,21.9967,0.0000,0.0000,24.0800,24.0800,N'CSV08; consumir 1 de Truncas reconocidas; saldo total 21.9967'),
(13068,N'BUK:13068:2022-07-01',N'2022-2023',N'2022-2023',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento vigente 27444'),
(13068,N'BUK:13068:2022-07-01',N'2024-2025',N'2024-2025',N'Legales_Vencidas',5.0000,4.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; saldo propuesta 4'),
(13399,N'BUK:13399:2022-09-29',N'2023-2024',N'2023-2024',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 27550'),
(13399,N'BUK:13399:2022-09-29',N'2025-2026',N'2025-2026',N'Legales',3.2500,2.2500,0.0000,0.0000,0.0000,0.0000,N'CSV08; saldo propuesta 2.25'),
(14372,N'BUK:14372:2023-08-23',N'2023-2024',N'2023-2024',N'Legales',-1.0000,0.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; liberar 1 del movimiento 29268'),
(14372,N'BUK:14372:2023-08-23',N'2025-2026',N'2025-2026',N'Legales',19.0000,18.0000,0.0000,0.0000,0.0000,0.0000,N'CSV08; saldo propuesta 18');

IF (SELECT COUNT_BIG(*) FROM @Manifiesto)<>54
    THROW 51228, 'El manifiesto no concilia con las 54 solicitudes del preflight.', 1;
IF (SELECT COUNT(DISTINCT EmployeeID) FROM @Manifiesto)<>52
    THROW 51229, 'El manifiesto no concilia con los 52 colaboradores del preflight.', 1;
IF (SELECT COUNT_BIG(*) FROM @NegativosPreflight)<>20
    THROW 51232, 'El detalle no concilia con los 20 periodos negativos posteriores al corte.', 1;
IF (SELECT COUNT_BIG(*) FROM @Plan)<>31
    THROW 51233, 'El plan debe contener las 18 reparaciones previas y las 13 reparaciones focalizadas de los CSV 05-08.', 1;
IF EXISTS
(
    SELECT 1 FROM (VALUES
      (N'REATRIBUCION_MISMO_TOTAL',18),(N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',11),
      (N'SOLICITUD_NUEVA',22),(N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION',3)
    ) v(Clase,Esperadas)
    WHERE (SELECT COUNT_BIG(*) FROM @Manifiesto m WHERE m.ClasificacionOrigen=v.Clase)<>v.Esperadas
)
    THROW 51230, 'Las clasificaciones por fila no concilian con el resumen del preflight.', 1;
IF EXISTS
(
    SELECT 1 FROM (VALUES
      (N'REATRIBUCION_MISMO_TOTAL',18),(N'INCREMENTO_Y_CAMBIO_DE_ATRIBUCION',11),
      (N'SOLICITUD_NUEVA',22),(N'REPROCESO_SIN_CAMBIO_DE_ASIGNACION',3)
    ) v(Clase,Esperadas)
    WHERE (SELECT COUNT_BIG(*) FROM @Manifiesto m WHERE m.ClasificacionOrigen=v.Clase)<>v.Esperadas
)
    THROW 51231, 'Falta una clasificacion del resumen o hay filas duplicadas.', 1;

IF EXISTS (SELECT 1 FROM @Manifiesto WHERE Estado NOT IN
    ('REPARABLE','BLOQUEADA','CORRECTA','INCREMENTO_MISMA_DIMENSION','NUEVA','REPROCESO_SIN_CAMBIO','EXCLUIDA_ADELANTO'))
    THROW 51200, 'Estado de manifiesto no reconocido.', 1;

IF EXISTS (SELECT 1 FROM @Plan p LEFT JOIN @Manifiesto m
    ON m.EmployeeID=p.EmployeeID AND m.VacationID=p.VacationID
    WHERE m.Estado IS NULL OR m.Estado <> 'REPARABLE'
       OR m.MovimientoIncorrectoVigente <> p.OriginalMovementID)
    THROW 51201, 'El plan incluye un caso no marcado REPARABLE o no coincide con su evidencia.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p LEFT JOIN @Asignaciones a ON a.VacationID=p.VacationID
    GROUP BY p.EmployeeID,p.VacationID,p.ReplacementDays
    HAVING SUM(ISNULL(a.Dias,0)) <> p.ReplacementDays
)
    THROW 51202, 'Las asignaciones propuestas no suman ReplacementDays.', 1;

IF EXISTS (SELECT 1 FROM @Plan WHERE ReplacementDays<>ExpectedOriginalDays)
    THROW 51220, 'Una reparación de atribución no puede cambiar los días efectivos gozados; tramitar incrementos aparte.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    CROSS APPLY
    (
        SELECT COUNT(DISTINCT EarningPeriodId) AS PeriodosDevengo,
               MIN(EarningPeriodId) AS EarningPeriodUnico
        FROM @Asignaciones a WHERE a.VacationID=p.VacationID
    ) destino
    WHERE (destino.PeriodosDevengo=1 AND
              (p.MovementEarningPeriodId IS NULL OR p.MovementEarningPeriodId<>destino.EarningPeriodUnico))
       OR (destino.PeriodosDevengo>1 AND p.MovementEarningPeriodId IS NOT NULL)
       OR destino.PeriodosDevengo=0
)
    THROW 51236, 'MovementEarningPeriodId debe coincidir con el destino unico o ser NULL en una atribucion multiperiodo.', 1;

IF EXISTS
(
    SELECT VacationID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa
    FROM @Asignaciones
    GROUP BY VacationID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa
    HAVING COUNT_BIG(*)>1
)
    THROW 51221, 'La propuesta contiene dimensiones duplicadas; consolidar días por cuenta.', 1;

IF EXISTS (SELECT 1 FROM @Asignaciones
           WHERE Dias<=0 OR Bolsa NOT IN ('Legales','Legales_Vencidas','Truncas','Adelantada'))
    THROW 51203, 'Asignacion no positiva o bolsa no admitida.', 1;

IF EXISTS (SELECT 1 FROM @Plan p JOIN @Asignaciones a ON a.VacationID=p.VacationID
           WHERE a.VinculoLaboralId<>p.VinculoLaboralId)
    THROW 51217, 'La asignacion propuesta cruza el vinculo laboral de la solicitud.', 1;

IF EXISTS (SELECT 1 FROM @Plan p WHERE NOT EXISTS
           (SELECT 1 FROM @Asignaciones a WHERE a.VacationID=p.VacationID))
    THROW 51204, 'Cada solicitud reparable requiere detalle de asignacion.', 1;
IF EXISTS (SELECT 1 FROM @Plan p WHERE NOT EXISTS
           (SELECT 1 FROM @AsignacionOrigen a WHERE a.VacationID=p.VacationID))
    THROW 51224, 'Falta la atribucion efectiva vigente a retirar del manifiesto.', 1;

IF EXISTS
(
    SELECT VacationID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa
    FROM @AsignacionOrigen
    GROUP BY VacationID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa
    HAVING COUNT_BIG(*)>1
)
    THROW 51225, 'La atribucion vigente del manifiesto tiene dimensiones duplicadas.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    LEFT JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID=p.OriginalMovementID
    OUTER APPLY (SELECT COUNT_BIG(*) Reversos
                 FROM dbo.Vacaciones_Movimientos r
                 WHERE r.ReversalOfMovementId=p.OriginalMovementID AND r.Estado='Vigente') rv
    OUTER APPLY (SELECT SUM(a.Dias) DiasAsignados
                 FROM dbo.Solicitud_Asignaciones a WHERE a.MovimientoID=p.OriginalMovementID) aa
    WHERE m.MovimientoID IS NULL OR m.Estado<>'Vigente' OR m.Dias<>-p.ExpectedOriginalDays
       OR m.EmployeeID<>p.EmployeeID OR m.ReferenciaID<>p.VacationID
       OR m.VinculoLaboralId<>p.VinculoLaboralId OR rv.Reversos<>0
       OR ABS(ISNULL(aa.DiasAsignados,0)-p.ExpectedOriginalDays)>0.00005
)
    THROW 51219, 'La fuente no es un goce efectivo completo y vigente; revisar reversos/asignaciones.', 1;

IF EXISTS
(
    SELECT p.VacationID
    FROM @Plan p
    FULL JOIN @AsignacionOrigen x ON x.VacationID=p.VacationID
    FULL JOIN (SELECT p2.VacationID,a.Bolsa,a.Periodo,a.VinculoLaboralId,a.EarningPeriodId,SUM(a.Dias) Dias
               FROM @Plan p2 JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID=p2.OriginalMovementID
               GROUP BY p2.VacationID,a.Bolsa,a.Periodo,a.VinculoLaboralId,a.EarningPeriodId) live
      ON live.VacationID=x.VacationID AND live.Bolsa=x.Bolsa AND live.Periodo=x.Periodo
     AND live.VinculoLaboralId=x.VinculoLaboralId
     AND (live.EarningPeriodId=x.EarningPeriodId OR (live.EarningPeriodId IS NULL AND x.EarningPeriodId IS NULL))
    GROUP BY p.VacationID
    HAVING SUM(CASE WHEN x.VacationID IS NOT NULL AND live.VacationID IS NOT NULL
                    THEN ABS(x.Dias-live.Dias) ELSE 0 END)>0.00005
       OR COUNT(x.SourceRowID)<>(SELECT COUNT(*) FROM @AsignacionOrigen xo WHERE xo.VacationID=p.VacationID)
       OR COUNT(live.VacationID)<>(SELECT COUNT(*) FROM @AsignacionOrigen xo WHERE xo.VacationID=p.VacationID)
)
    THROW 51226, 'La atribucion fuente ya difiere de la fotografia que sustenta el manifiesto.', 1;

IF EXISTS (SELECT 1 FROM @Plan p WHERE NOT EXISTS
           (SELECT 1 FROM @SaldosEsperados s WHERE s.EmployeeID=p.EmployeeID
             AND s.VinculoLaboralId=p.VinculoLaboralId))
    THROW 51205, 'Falta evidencia de saldo por cuenta para una solicitud; NULL/ausencia no equivale a cero.', 1;

IF EXISTS
(
    SELECT 1 FROM @Asignaciones a JOIN @Plan p ON p.VacationID=a.VacationID
    WHERE NOT EXISTS (SELECT 1 FROM @SaldosEsperados s
       WHERE s.EmployeeID=p.EmployeeID AND s.VinculoLaboralId=a.VinculoLaboralId
         AND (s.EarningPeriodId=a.EarningPeriodId OR (s.EarningPeriodId IS NULL AND a.EarningPeriodId IS NULL))
         AND s.Periodo=a.Periodo
         AND s.Bolsa=CASE WHEN a.Bolsa='Truncas' THEN 'Legales' ELSE a.Bolsa END)
)
    THROW 51206, 'La asignacion propuesta no tiene cuenta y saldo verificados en el manifiesto.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID=p.OriginalMovementID
    WHERE NOT EXISTS (SELECT 1 FROM @SaldosEsperados s
       WHERE s.EmployeeID=p.EmployeeID AND s.VinculoLaboralId=a.VinculoLaboralId
         AND s.Periodo=a.Periodo
         AND s.Bolsa=CASE WHEN a.Bolsa='Truncas' THEN 'Legales' ELSE a.Bolsa END
         AND (s.EarningPeriodId=a.EarningPeriodId OR (s.EarningPeriodId IS NULL AND a.EarningPeriodId IS NULL)))
)
    THROW 51218, 'Falta saldo/cuenta verificada para una dimension de origen que se liberara.', 1;

IF EXISTS (SELECT 1 FROM @SaldosEsperados WHERE SaldoDespues<0 OR ReservasDespues<0 OR TruncasDespues<0)
    THROW 51207, 'El saldo proyectado, reservas o truncas quedarian negativos.', 1;

/* Saldo proyectado = saldo actual + asignacion efectiva a liberar - propuesta nueva.
   Esto conserva consumos posteriores ajenos a la solicitud y no recalcula reservas/truncas. */
IF EXISTS
(
    SELECT 1 FROM @SaldosEsperados s
    OUTER APPLY
    (
        SELECT SUM(a.Dias) AS DiasNuevos
        FROM @Plan p JOIN @Asignaciones a ON a.VacationID=p.VacationID
        WHERE p.EmployeeID=s.EmployeeID AND a.VinculoLaboralId=s.VinculoLaboralId
          AND a.Periodo=s.Periodo
          AND CASE WHEN a.Bolsa='Truncas' THEN 'Legales' ELSE a.Bolsa END=s.Bolsa
          AND (a.EarningPeriodId=s.EarningPeriodId OR (a.EarningPeriodId IS NULL AND s.EarningPeriodId IS NULL))
    ) n
    OUTER APPLY
    (
        SELECT SUM(e.DiasEfectivos) AS DiasActuales
        FROM @Plan p JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID=p.OriginalMovementID
        CROSS APPLY
        (
            SELECT CASE WHEN ISNULL(rv.DiasRevertidos,0)>=ABS(m.Dias) THEN 0
                        WHEN ISNULL(rv.DiasRevertidos,0)=0 THEN a.Dias
                        ELSE 0 END AS DiasEfectivos
            FROM dbo.Vacaciones_Movimientos m
            OUTER APPLY (SELECT SUM(ABS(r.Dias)) DiasRevertidos
                         FROM dbo.Vacaciones_Movimientos r
                         WHERE r.ReversalOfMovementId=m.MovimientoID AND r.Estado='Vigente') rv
            WHERE m.MovimientoID=p.OriginalMovementID
        ) e
        WHERE p.EmployeeID=s.EmployeeID AND a.VinculoLaboralId=s.VinculoLaboralId
          AND a.Periodo=s.Periodo
          AND CASE WHEN a.Bolsa='Truncas' THEN 'Legales' ELSE a.Bolsa END=s.Bolsa
          AND (a.EarningPeriodId=s.EarningPeriodId OR (a.EarningPeriodId IS NULL AND s.EarningPeriodId IS NULL))
    ) o
    WHERE ABS(s.SaldoDespues-(s.SaldoAntes+ISNULL(o.DiasActuales,0)-ISNULL(n.DiasNuevos,0)))>0.00005
)
    THROW 51208, 'SaldoDespues no cuadra con saldo actual + atribucion efectiva liberada - propuesta.', 1;

/* Dry-run con cuenta exacta existente; incluye cuentas usadas y origenes que se liberan. */
SELECT @Aplicar AS Aplicar, p.EmployeeID,p.VacationID,m.Estado AS EstadoManifiesto,
       p.OriginalMovementID,p.ExpectedOriginalDays,p.ReplacementDays,p.NewPostingKey,p.ReversalPostingKey,
       a.Bolsa,a.Periodo,a.VinculoLaboralId,a.EarningPeriodId,a.Dias,
       s.SaldoAntes,s.SaldoDespues,s.ReservasAntes,s.ReservasDespues,s.TruncasAntes,s.TruncasDespues
FROM @Plan p JOIN @Manifiesto m ON m.EmployeeID=p.EmployeeID AND m.VacationID=p.VacationID
JOIN @Asignaciones a ON a.VacationID=p.VacationID
JOIN @SaldosEsperados s ON s.EmployeeID=p.EmployeeID AND s.VinculoLaboralId=a.VinculoLaboralId
 AND s.Periodo=a.Periodo
 AND s.Bolsa=CASE WHEN a.Bolsa='Truncas' THEN 'Legales' ELSE a.Bolsa END
 AND (s.EarningPeriodId=a.EarningPeriodId OR (s.EarningPeriodId IS NULL AND a.EarningPeriodId IS NULL))
ORDER BY p.EmployeeID,p.VacationID,a.Periodo,a.Bolsa;

SELECT Estado,ClasificacionOrigen,COUNT_BIG(*) AS Solicitudes,COUNT(DISTINCT EmployeeID) AS Colaboradores
FROM @Manifiesto GROUP BY Estado,ClasificacionOrigen ORDER BY Estado,ClasificacionOrigen;
SELECT * FROM @Manifiesto WHERE Estado='BLOQUEADA' ORDER BY EmployeeID,VacationID;
SELECT * FROM @NegativosPreflight ORDER BY EmployeeID,Periodo,TipoLedger;

IF NOT EXISTS (SELECT 1 FROM @Plan) THROW 51209, 'Plan vacio; se cancela.', 1;
IF EXISTS (SELECT 1 FROM @Manifiesto WHERE Estado='BLOQUEADA' AND VacationID IN (SELECT VacationID FROM @Plan))
    THROW 51210, 'El plan contiene una solicitud bloqueada.', 1;

IF OBJECT_ID(N'dbo.Vacaciones_Movimientos',N'U') IS NULL OR OBJECT_ID(N'dbo.Solicitud_Asignaciones',N'U') IS NULL
   OR OBJECT_ID(N'dbo.Vacaciones_LedgerFinal',N'U') IS NULL
    THROW 51211, 'Faltan tablas operativas.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p JOIN dbo.Solicitudes_Vacaciones s ON s.VacationID=p.VacationID
    WHERE s.EmployeeID<>p.EmployeeID OR s.Status<>'approved'
)
    THROW 51212, 'La solicitud cambio de empleado o estado.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID=p.OriginalMovementID
    WHERE m.EmployeeID<>p.EmployeeID OR m.ReferenciaID<>p.VacationID OR m.ReferenciaTipo<>'Solicitud'
       OR m.TipoMovimiento<>'Goce' OR m.Estado<>'Vigente' OR m.Dias<>-p.ExpectedOriginalDays
       OR m.VinculoLaboralId<>p.VinculoLaboralId OR m.ReversalOfMovementId IS NOT NULL
       OR EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos r
                  WHERE r.ReversalOfMovementId=m.MovimientoID AND r.Estado='Vigente')
)
    THROW 51213, 'Movimiento fuente cambiado, ya revertido o no coincide con evidencia.', 1;

IF EXISTS (SELECT 1 FROM @Plan p WHERE EXISTS
   (SELECT 1 FROM dbo.Vacaciones_Movimientos m WHERE m.PostingKey=p.NewPostingKey)
   OR EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos m WHERE m.PostingKey=p.ReversalPostingKey))
    THROW 51214, 'PostingKey ya existe; revisar ejecucion anterior, no reintentar a ciegas.', 1;

/* Revalidar cuentas existentes y saldo inmediatamente antes de insertar; ninguna ausencia es cero. */
IF EXISTS
(
    SELECT 1 FROM @SaldosEsperados s
    LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.EmployeeID=s.EmployeeID
      AND l.VinculoLaboralId=s.VinculoLaboralId AND l.Periodo=s.Periodo AND l.Tipo=s.Bolsa
      AND l.EsVigente=1 AND (l.EarningPeriodId=s.EarningPeriodId OR (l.EarningPeriodId IS NULL AND s.EarningPeriodId IS NULL))
    GROUP BY s.EmployeeID,s.VinculoLaboralId,s.EarningPeriodId,s.Periodo,s.Bolsa,
             s.SaldoAntes,s.ReservasAntes,s.TruncasAntes
    HAVING COUNT(l.LedgerID)<>1 OR MIN(l.SaldoPendiente)<>s.SaldoAntes
       OR MIN(l.ReservasAprobadas)<>s.ReservasAntes OR MIN(l.Truncas)<>s.TruncasAntes
)
    THROW 51215, 'La fotografia de saldo/reservas/truncas cambio o la cuenta no existe de forma unica.', 1;

IF @Aplicar=0
BEGIN
    SELECT N'DRY RUN: sin escrituras.' AS Resultado, COUNT(DISTINCT VacationID) AS SolicitudesEnPlan,
           COUNT(*) AS Asignaciones FROM @Asignaciones;
    RETURN;
END;

SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;

/* Revalidacion transaccional: la comprobacion previa fue solo de preparacion. */
IF EXISTS
(
    SELECT 1 FROM @Plan p
    LEFT JOIN dbo.Solicitudes_Vacaciones s WITH (UPDLOCK,HOLDLOCK) ON s.VacationID=p.VacationID
    WHERE s.VacationID IS NULL OR s.EmployeeID<>p.EmployeeID OR s.Status<>'approved'
)
    THROW 51234, 'La solicitud cambio de empleado o estado dentro de la transaccion.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    WHERE EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos m WITH (UPDLOCK,HOLDLOCK) WHERE m.PostingKey=p.NewPostingKey)
       OR EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos m WITH (UPDLOCK,HOLDLOCK) WHERE m.PostingKey=p.ReversalPostingKey)
)
    THROW 51235, 'PostingKey aparecio durante la transaccion; abortar sin duplicar movimientos.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    LEFT JOIN dbo.Vacaciones_Movimientos m WITH (UPDLOCK,HOLDLOCK) ON m.MovimientoID=p.OriginalMovementID
    OUTER APPLY (SELECT COUNT_BIG(*) N FROM dbo.Vacaciones_Movimientos r WITH (UPDLOCK,HOLDLOCK)
                 WHERE r.ReversalOfMovementId=p.OriginalMovementID AND r.Estado='Vigente') rv
    WHERE m.MovimientoID IS NULL OR m.Estado<>'Vigente' OR m.Dias<>-p.ExpectedOriginalDays
       OR m.EmployeeID<>p.EmployeeID OR m.ReferenciaTipo<>'Solicitud' OR m.ReferenciaID<>p.VacationID
       OR m.TipoMovimiento<>'Goce' OR m.VinculoLaboralId<>p.VinculoLaboralId
       OR m.ReversalOfMovementId IS NOT NULL OR rv.N<>0
)
    THROW 51222, 'Movimiento fuente cambio durante la preparacion; cancelar y regenerar manifiesto.', 1;

IF EXISTS
(
    SELECT 1 FROM @Plan p
    LEFT JOIN dbo.Solicitud_Asignaciones a WITH (UPDLOCK,HOLDLOCK)
      ON a.MovimientoID=p.OriginalMovementID
    LEFT JOIN @AsignacionOrigen x ON x.VacationID=p.VacationID AND x.Bolsa=a.Bolsa
      AND x.Periodo=a.Periodo AND x.VinculoLaboralId=a.VinculoLaboralId
      AND (x.EarningPeriodId=a.EarningPeriodId OR (x.EarningPeriodId IS NULL AND a.EarningPeriodId IS NULL))
    GROUP BY p.VacationID
    HAVING COUNT(a.AsignacionID)<>(SELECT COUNT(*) FROM @AsignacionOrigen xo WHERE xo.VacationID=p.VacationID)
       OR SUM(CASE WHEN x.SourceRowID IS NULL THEN 1 ELSE 0 END)>0
       OR SUM(ABS(ISNULL(a.Dias,0)-ISNULL(x.Dias,0)))>0.00005
)
    THROW 51227, 'Las asignaciones fuente cambiaron dentro de la transaccion.', 1;

IF EXISTS
(
    SELECT 1 FROM @SaldosEsperados s
    LEFT JOIN dbo.Vacaciones_LedgerFinal l WITH (UPDLOCK,HOLDLOCK) ON l.EmployeeID=s.EmployeeID
      AND l.VinculoLaboralId=s.VinculoLaboralId AND l.Periodo=s.Periodo AND l.Tipo=s.Bolsa
      AND l.EsVigente=1 AND (l.EarningPeriodId=s.EarningPeriodId OR (l.EarningPeriodId IS NULL AND s.EarningPeriodId IS NULL))
    GROUP BY s.EmployeeID,s.VinculoLaboralId,s.EarningPeriodId,s.Periodo,s.Bolsa,
             s.SaldoAntes,s.ReservasAntes,s.TruncasAntes
    HAVING COUNT(l.LedgerID)<>1 OR MIN(l.SaldoPendiente)<>s.SaldoAntes
       OR MIN(l.ReservasAprobadas)<>s.ReservasAntes OR MIN(l.Truncas)<>s.TruncasAntes
)
    THROW 51223, 'Cuenta o saldo cambio durante la preparacion; cancelar y recalcular.', 1;

DECLARE @Reversos TABLE (ReversalPostingKey nvarchar(200) PRIMARY KEY, ReversalMovementID int NOT NULL);
DECLARE @Nuevos TABLE (VacationID int PRIMARY KEY, NewPostingKey nvarchar(200), NewMovementID int NOT NULL);

INSERT dbo.Vacaciones_Movimientos
 (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl,
  VinculoLaboralId,EarningPeriodId,PostingKey,ReversalOfMovementId,SourceSystem,SourceRecordKey,SourceHash,OpeningRunId,Confianza,EstadoRevision)
OUTPUT inserted.PostingKey,inserted.MovimientoID INTO @Reversos
SELECT m.EmployeeID,m.TipoMovimiento,m.Bolsa,m.Periodo,m.Fecha,-m.Dias,m.ReferenciaTipo,m.ReferenciaID,
       p.Reason,'Vigente',@Actor,SYSUTCDATETIME(),m.VinculoLaboralId,m.EarningPeriodId,p.ReversalPostingKey,
       m.MovimientoID,m.SourceSystem,m.SourceRecordKey,m.SourceHash,m.OpeningRunId,m.Confianza,m.EstadoRevision
FROM @Plan p JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID=p.OriginalMovementID;

INSERT dbo.Vacaciones_Movimientos
 (EmployeeID,TipoMovimiento,Bolsa,Periodo,Fecha,Dias,ReferenciaTipo,ReferenciaID,Motivo,Estado,CreadoPor,CreadoEl,
  VinculoLaboralId,EarningPeriodId,PostingKey,ReversalOfMovementId,SourceSystem,SourceRecordKey,MovimientoAnteriorID,OpeningRunId,Confianza,EstadoRevision)
OUTPUT inserted.ReferenciaID,inserted.PostingKey,inserted.MovimientoID INTO @Nuevos
SELECT p.EmployeeID,'Goce',CASE WHEN x.N=1 THEN x.Bolsa ELSE NULL END,CASE WHEN x.N=1 THEN x.Periodo ELSE NULL END,
       original.Fecha,-p.ReplacementDays,'Solicitud',p.VacationID,p.Reason,'Vigente',@Actor,SYSUTCDATETIME(),
       p.VinculoLaboralId,p.MovementEarningPeriodId,p.NewPostingKey,NULL,'IBR',CONCAT(N'FIFORepair:20261216:',p.VacationID),
       p.OriginalMovementID,NULL,NULL,NULL
FROM @Plan p JOIN dbo.Vacaciones_Movimientos original ON original.MovimientoID=p.OriginalMovementID
CROSS APPLY (SELECT COUNT(*) N,MIN(Bolsa) Bolsa,MIN(Periodo) Periodo FROM @Asignaciones a WHERE a.VacationID=p.VacationID) x;

INSERT dbo.Solicitud_Asignaciones (VacationID,MovimientoID,Bolsa,Periodo,Dias,VinculoLaboralId,EarningPeriodId,CreadoEl)
SELECT p.VacationID,n.NewMovementID,a.Bolsa,a.Periodo,a.Dias,a.VinculoLaboralId,a.EarningPeriodId,SYSUTCDATETIME()
FROM @Plan p JOIN @Nuevos n ON n.VacationID=p.VacationID JOIN @Asignaciones a ON a.VacationID=p.VacationID;

IF EXISTS (SELECT 1 FROM @Plan p JOIN @Nuevos n ON n.VacationID=p.VacationID
   LEFT JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID=n.NewMovementID
   GROUP BY p.VacationID,p.ReplacementDays HAVING ABS(ISNULL(SUM(a.Dias),0)-p.ReplacementDays)>0.00005)
    THROW 51216, 'Validacion transaccional de asignaciones fallo.', 1;

COMMIT TRANSACTION;
SELECT p.EmployeeID,p.VacationID,p.OriginalMovementID,r.ReversalMovementID,n.NewMovementID,
       p.ExpectedOriginalDays,p.ReplacementDays,p.NewPostingKey,p.ReversalPostingKey
FROM @Plan p JOIN @Reversos r ON r.ReversalPostingKey=p.ReversalPostingKey JOIN @Nuevos n ON n.VacationID=p.VacationID;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
