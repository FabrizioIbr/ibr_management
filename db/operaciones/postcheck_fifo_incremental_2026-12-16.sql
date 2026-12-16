/*
  Postcheck focalizado posterior a la reparacion y reproyeccion oficial autorizadas.
  Solo lectura. Las claves reproducen el manifiesto; los IDs generados se resuelven desde
  los PostingKey devueltos por reparacion_fifo_incremental_2026-12-16.sql.

  Orden operativo separado:
  1) Autorizar y aplicar la reparacion (no modificar aqui @Aplicar de reparacion).
  2) Ejecutar el proyector oficial para EmployeeID de @Solicitudes y @SoloReproyeccion.
  3) Ejecutar este postcheck antes de regenerar Indicadores.
  No sincronizar Buk, reconstruir apertura 847/corte 100 ni tocar Indicadores/Motor de Correo.
*/
SET NOCOUNT ON;

DECLARE @Solicitudes TABLE
(
    EmployeeID int NOT NULL,
    VacationID int NOT NULL,
    OriginalMovementID int NOT NULL,
    ReversalPostingKey nvarchar(200) NOT NULL,
    ReplacementPostingKey nvarchar(200) NOT NULL,
    Dias decimal(12,4) NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    PRIMARY KEY (EmployeeID,VacationID),
    UNIQUE (OriginalMovementID),
    UNIQUE (ReversalPostingKey),
    UNIQUE (ReplacementPostingKey)
);

DECLARE @AsignacionEsperada TABLE
(
    AssignmentRowID int IDENTITY(1,1) PRIMARY KEY,
    EmployeeID int NOT NULL,
    VacationID int NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NULL,
    Periodo nvarchar(20) NOT NULL,
    Bolsa varchar(20) NOT NULL,
    Dias decimal(12,4) NOT NULL
);

DECLARE @CuentaEsperada TABLE
(
    AccountRowID int IDENTITY(1,1) PRIMARY KEY,
    EmployeeID int NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NULL,
    Periodo nvarchar(20) NOT NULL,
    TipoLedger varchar(30) NOT NULL,
    SaldoEsperado decimal(12,4) NOT NULL,
    ReservasEsperadas decimal(12,4) NOT NULL,
    TruncasEsperadas decimal(12,4) NOT NULL,
    Evidencia nvarchar(500) NOT NULL
);

/* Dimensiones cuya atribucion efectiva ya no existe y solo requieren reproyeccion oficial.
   Joselyn 12484/37023: la fila 2024-2025 viene de 27450 (1.3334 dias), totalmente revertido
   por 27527; el plan reatribuye 27528; la reproyeccion oficial elimina este residual. */
DECLARE @SoloReproyeccion TABLE
(
    EmployeeID int NOT NULL,
    VinculoLaboralId nvarchar(80) NOT NULL,
    EarningPeriodId nvarchar(40) NOT NULL,
    Periodo nvarchar(20) NOT NULL,
    TipoLedger varchar(30) NOT NULL,
    SaldoEsperado decimal(12,4) NOT NULL,
    ReservasEsperadas decimal(12,4) NOT NULL,
    TruncasEsperadas decimal(12,4) NOT NULL,
    Evidencia nvarchar(500) NOT NULL,
    PRIMARY KEY (EmployeeID,VinculoLaboralId,EarningPeriodId,Periodo,TipoLedger)
);

/* Sin reparación de atribución: la evidencia temporal confirma el derecho usado tal como está.
   Se verifican para impedir que una reparación colateral cambie incrementos legítimos. */
DECLARE @Preservar TABLE
(
    EmployeeID int NOT NULL,
    VacationID int NOT NULL,
    MovementID int NOT NULL,
    Bolsa varchar(20) NOT NULL,
    Periodo nvarchar(20) NOT NULL,
    EarningPeriodId nvarchar(40) NOT NULL,
    Dias decimal(12,4) NOT NULL,
    Evidencia nvarchar(400) NOT NULL,
    PRIMARY KEY (EmployeeID,VacationID)
);

INSERT @Preservar (EmployeeID,VacationID,MovementID,Bolsa,Periodo,EarningPeriodId,Dias,Evidencia) VALUES
(15066,36759,29239,'Truncas',N'2026-2027',N'2026-2027',3.0000,N'CSV07/08: solo derecho proporcional efectivo en 2026-2027'),
(18006,36965,29247,'Truncas',N'2026-2027',N'2026-2027',3.0000,N'CSV07/08: solo derecho proporcional efectivo en 2026-2027'),
(18085,36297,27424,'Truncas',N'2026-2027',N'2026-2027',15.0000,N'CSV07/08: solo derecho proporcional elegible al 01/12'),
(19477,36990,29249,'Truncas',N'2026-2027',N'2026-2027',16.0000,N'CSV07/08: solo derecho proporcional efectivo; preservar 16 días'),
(19906,35571,29234,'Truncas',N'2026-2027',N'2026-2027',3.0000,N'CSV07/08: solo derecho proporcional efectivo; preservar 3 días'),
(16335,36929,27524,'Legales',N'2025-2026',N'2025-2026',1.0000,N'CSV07/08: devengo Legal publicado el 30/11, anterior al goce del 02/12');

IF (SELECT COUNT_BIG(*) FROM @Preservar)<>6
    THROW 51224, 'El postcheck debe preservar los seis casos aprobados sin reatribucion.', 1;

INSERT @SoloReproyeccion
    (EmployeeID,VinculoLaboralId,EarningPeriodId,Periodo,TipoLedger,SaldoEsperado,ReservasEsperadas,TruncasEsperadas,Evidencia)
VALUES
(12484,N'BUK:12484:2022-02-01',N'2024-2025',N'2024-2025','Legales',0.0000,0.0000,0.0000,
 N'CSV04 -1.3334; asignacion 27450 totalmente revertida por 27527; requiere proyeccion oficial.' );

INSERT @Solicitudes (EmployeeID,VacationID,OriginalMovementID,ReversalPostingKey,ReplacementPostingKey,Dias,VinculoLaboralId) VALUES
(12829,34713,27414,N'FIFORepair:20261216:34713:REV',N'FIFORepair:20261216:34713',9.0000,N'BUK:12829:2022-04-01'),
(6694,37821,29259,N'FIFORepair:20261216:37821:REV',N'FIFORepair:20261216:37821',14.0000,N'BUK:6694:2023-06-14'),
(13571,33163,29232,N'FIFORepair:20261216:33163:REV',N'FIFORepair:20261216:33163',10.0000,N'BUK:13571:2023-01-02'),
(13675,33162,29230,N'FIFORepair:20261216:33162:REV',N'FIFORepair:20261216:33162',3.0000,N'BUK:13675:2023-01-23'),
(12843,37824,27479,N'FIFORepair:20261216:37824:REV',N'FIFORepair:20261216:37824',3.0000,N'BUK:12843:2022-04-01'),
(13664,35604,27418,N'FIFORepair:20261216:35604:REV',N'FIFORepair:20261216:35604',2.0000,N'BUK:13664:2023-01-19'),
(13879,36370,27430,N'FIFORepair:20261216:36370:REV',N'FIFORepair:20261216:36370',9.0000,N'BUK:13879:2026-04-09'),
(14113,37089,27452,N'FIFORepair:20261216:37089:REV',N'FIFORepair:20261216:37089',1.0000,N'BUK:14113:2026-08-01'),
(15169,37353,27460,N'FIFORepair:20261216:37353:REV',N'FIFORepair:20261216:37353',5.0000,N'BUK:15169:2026-08-01'),
(16661,37287,27458,N'FIFORepair:20261216:37287:REV',N'FIFORepair:20261216:37287',7.0000,N'BUK:16661:2025-02-21'),
(16680,36299,27428,N'FIFORepair:20261216:36299:REV',N'FIFORepair:20261216:36299',6.0000,N'BUK:16680:2025-02-27'),
(17995,32008,27409,N'FIFORepair:20261216:32008:REV',N'FIFORepair:20261216:32008',5.0000,N'BUK:17995:2026-01-07'),
(18022,35968,27420,N'FIFORepair:20261216:35968:REV',N'FIFORepair:20261216:35968',1.0000,N'BUK:18022:2026-01-26'),
(18022,36001,27422,N'FIFORepair:20261216:36001:REV',N'FIFORepair:20261216:36001',1.0000,N'BUK:18022:2026-01-26'),
(18288,37819,27475,N'FIFORepair:20261216:37819:REV',N'FIFORepair:20261216:37819',1.0000,N'BUK:18288:2026-03-10'),
(19377,36927,27442,N'FIFORepair:20261216:36927:REV',N'FIFORepair:20261216:36927',6.0000,N'BUK:19377:2026-04-28'),
(19410,37452,27464,N'FIFORepair:20261216:37452:REV',N'FIFORepair:20261216:37452',8.0000,N'BUK:19410:2026-04-28'),
(20336,37122,27454,N'FIFORepair:20261216:37122:REV',N'FIFORepair:20261216:37122',1.0000,N'BUK:20336:2026-06-03'),
(6706,36924,27522,N'FIFORepair:20261216:36924:REV',N'FIFORepair:20261216:36924',9.0000,N'BUK:6706:2019-09-10'),
(6731,36365,29266,N'FIFORepair:20261216:36365:REV',N'FIFORepair:20261216:36365',1.0000,N'BUK:6731:2020-10-01'),
(6796,37221,27532,N'FIFORepair:20261216:37221:REV',N'FIFORepair:20261216:37221',1.0000,N'BUK:6796:2019-01-03'),
(6838,37980,27546,N'FIFORepair:20261216:37980:REV',N'FIFORepair:20261216:37980',1.0000,N'BUK:6838:2013-08-09'),
(6959,37749,29257,N'FIFORepair:20261216:37749:REV',N'FIFORepair:20261216:37749',3.0000,N'BUK:6959:2017-11-01'),
(6986,36957,29245,N'FIFORepair:20261216:36957:REV',N'FIFORepair:20261216:36957',3.0000,N'BUK:6986:2021-07-08'),
(7061,37419,27462,N'FIFORepair:20261216:37419:REV',N'FIFORepair:20261216:37419',2.0000,N'BUK:7061:2021-05-17'),
(7069,37719,27542,N'FIFORepair:20261216:37719:REV',N'FIFORepair:20261216:37719',4.0000,N'BUK:7069:2021-04-06'),
(12484,37023,27528,N'FIFORepair:20261216:37023:REV',N'FIFORepair:20261216:37023',8.0000,N'BUK:12484:2022-02-01'),
(12680,37553,29254,N'FIFORepair:20261216:37553:REV',N'FIFORepair:20261216:37553',1.0000,N'BUK:12680:2024-02-26'),
(13068,36928,27444,N'FIFORepair:20261216:36928:REV',N'FIFORepair:20261216:36928',1.0000,N'BUK:13068:2022-07-01'),
(13399,38014,27550,N'FIFORepair:20261216:38014:REV',N'FIFORepair:20261216:38014',1.0000,N'BUK:13399:2022-09-29'),
(14372,37683,29268,N'FIFORepair:20261216:37683:REV',N'FIFORepair:20261216:37683',1.0000,N'BUK:14372:2023-08-23');

INSERT @AsignacionEsperada (EmployeeID,VacationID,VinculoLaboralId,EarningPeriodId,Periodo,Bolsa,Dias) VALUES
(12829,34713,N'BUK:12829:2022-04-01',N'2025-2026',N'2025-2026','Legales',9.0000),
(6694,37821,N'BUK:6694:2023-06-14',N'2025-2026',N'2025-2026','Legales',14.0000),
(13571,33163,N'BUK:13571:2023-01-02',N'2025-2026',N'2025-2026','Legales',10.0000),
(13675,33162,N'BUK:13675:2023-01-23',N'2025-2026',N'2025-2026','Legales',3.0000),
(12843,37824,N'BUK:12843:2022-04-01',N'2025-2026',N'2025-2026','Legales',3.0000),
(13664,35604,N'BUK:13664:2023-01-19',N'2025-2026',N'2025-2026','Legales',2.0000),
(13879,36370,N'BUK:13879:2026-04-09',N'2026-2027',N'2026-2027','Legales',9.0000),
(14113,37089,N'BUK:14113:2026-08-01',N'2026-2027',N'2026-2027','Legales',1.0000),
(15169,37353,N'BUK:15169:2026-08-01',N'2026-2027',N'2026-2027','Legales',5.0000),
(16661,37287,N'BUK:16661:2025-02-21',N'2026-2027',N'2026-2027','Legales',7.0000),
(16680,36299,N'BUK:16680:2025-02-27',N'2026-2027',N'2026-2027','Legales',6.0000),
(17995,32008,N'BUK:17995:2026-01-07',N'2026-2027',N'2026-2027','Legales',5.0000),
(18022,35968,N'BUK:18022:2026-01-26',N'2026-2027',N'2026-2027','Legales',1.0000),
(18022,36001,N'BUK:18022:2026-01-26',N'2026-2027',N'2026-2027','Legales',1.0000),
(18288,37819,N'BUK:18288:2026-03-10',N'2026-2027',N'2026-2027','Legales',1.0000),
(19377,36927,N'BUK:19377:2026-04-28',N'2026-2027',N'2026-2027','Legales',6.0000),
(19410,37452,N'BUK:19410:2026-04-28',N'2026-2027',N'2026-2027','Legales',8.0000),
(20336,37122,N'BUK:20336:2026-06-03',N'2026-2027',N'2026-2027','Legales',1.0000),
(6706,36924,N'BUK:6706:2019-09-10',N'2025-2026',N'2025-2026','Legales',9.0000),
(6731,36365,N'BUK:6731:2020-10-01',N'2025-2026',N'2025-2026','Legales',1.0000),
(6796,37221,N'BUK:6796:2019-01-03',N'2025-2026',N'2025-2026','Legales',1.0000),
(6838,37980,N'BUK:6838:2013-08-09',N'2025-2026',N'2025-2026','Legales',1.0000),
(6959,37749,N'BUK:6959:2017-11-01',N'2024-2025',N'2024-2025','Legales_Vencidas',3.0000),
(6986,36957,N'BUK:6986:2021-07-08',N'2025-2026',N'2025-2026','Legales',3.0000),

(7061,37419,N'BUK:7061:2021-05-17',N'2024-2025',N'2024-2025','Legales_Vencidas',2.0000),
(7069,37719,N'BUK:7069:2021-04-06',N'2025-2026',N'2025-2026','Legales',4.0000),
(12484,37023,N'BUK:12484:2022-02-01',N'2025-2026',N'2025-2026','Legales',6.6666),
(12484,37023,N'BUK:12484:2022-02-01',N'2026-2027',N'2026-2027','Truncas',1.3334),
(12680,37553,N'BUK:12680:2024-02-26',N'2026-2027',N'2026-2027','Truncas',1.0000),
(13068,36928,N'BUK:13068:2022-07-01',N'2024-2025',N'2024-2025','Legales_Vencidas',1.0000),
(13399,38014,N'BUK:13399:2022-09-29',N'2025-2026',N'2025-2026','Legales',1.0000),
(14372,37683,N'BUK:14372:2023-08-23',N'2025-2026',N'2025-2026','Legales',1.0000);

/* Los goces Truncas se proyectan sobre TipoLedger=Legales; el contador Truncas es una
   columna de esa cuenta, no una fila Tipo='Truncas'. */
INSERT @CuentaEsperada (EmployeeID,VinculoLaboralId,EarningPeriodId,Periodo,TipoLedger,SaldoEsperado,ReservasEsperadas,TruncasEsperadas,Evidencia) VALUES
(12829,N'BUK:12829:2022-04-01',N'2024-2025',N'2024-2025','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente liberada y reproyectada'),
(6694,N'BUK:6694:2023-06-14',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente Fanny liberada y reproyectada'),
(6694,N'BUK:6694:2023-06-14',N'2025-2026',N'2025-2026','Legales',4.9167,0.0000,0.0000,N'CSV04; cuenta destino Fanny despues de reatribuir 14 dias'),
(13571,N'BUK:13571:2023-01-02',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente Tula liberada y reproyectada'),
(13571,N'BUK:13571:2023-01-02',N'2025-2026',N'2025-2026','Legales',17.0000,0.0000,0.0000,N'CSV04; cuenta destino Tula despues de reatribuir 10 dias'),
(13571,N'BUK:13571:2023-01-02',N'2026-2027',N'2026-2027','Legales',28.7500,0.0000,28.7500,N'CSV04; cuenta Tula preservada, incluyendo Truncas posteriores'),
(13675,N'BUK:13675:2023-01-23',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente Michelle liberada y reproyectada'),
(13675,N'BUK:13675:2023-01-23',N'2025-2026',N'2025-2026','Legales',11.0000,0.0000,0.0000,N'CSV04; cuenta destino Michelle despues de reatribuir 3 dias'),
(12829,N'BUK:12829:2022-04-01',N'2025-2026',N'2025-2026','Legales',10.3333,0.0000,0.0000,N'CSV04; saldo objetivo reportado'),
(12843,N'BUK:12843:2022-04-01',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente liberada y reproyectada'),
(12843,N'BUK:12843:2022-04-01',N'2025-2026',N'2025-2026','Legales',9.7500,0.0000,0.0000,N'CSV04; saldo objetivo reportado'),
(13664,N'BUK:13664:2023-01-19',N'2024-2025',N'2024-2025','Legales',0.0000,0.0000,0.0000,N'CSV04; cuenta fuente liberada y reproyectada'),
(13664,N'BUK:13664:2023-01-19',N'2025-2026',N'2025-2026','Legales',0.0000,0.0000,0.0000,N'CSV04; saldo por periodo esperado'),
(13664,N'BUK:13664:2023-01-19',N'2026-2027',N'2026-2027','Legales',27.2500,0.0000,27.2500,N'Control Bianco; saldo oficial/truncas 27.25'),
(13879,N'BUK:13879:2026-04-09',N'2026-2027',N'2026-2027','Legales',11.6700,0.0000,20.6700,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(14113,N'BUK:14113:2026-08-01',N'2026-2027',N'2026-2027','Legales',10.3300,0.0000,11.3300,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(15169,N'BUK:15169:2026-08-01',N'2026-2027',N'2026-2027','Legales',6.0800,0.0000,11.0800,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(16661,N'BUK:16661:2025-02-21',N'2026-2027',N'2026-2027','Legales',17.6700,0.0000,24.6700,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(16680,N'BUK:16680:2025-02-27',N'2026-2027',N'2026-2027','Legales',16.0033,0.0000,24.1700,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(17995,N'BUK:17995:2026-01-07',N'2026-2027',N'2026-2027','Legales',23.3300,0.0000,28.3300,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(18022,N'BUK:18022:2026-01-26',N'2026-2027',N'2026-2027','Legales',18.7500,0.0000,26.7500,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(18288,N'BUK:18288:2026-03-10',N'2026-2027',N'2026-2027','Legales',21.0800,0.0000,22.0800,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(19377,N'BUK:19377:2026-04-28',N'2026-2027',N'2026-2027','Legales',12.9100,0.0000,18.9100,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(19410,N'BUK:19410:2026-04-28',N'2026-2027',N'2026-2027','Legales',11.0800,0.0000,19.0800,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(20336,N'BUK:20336:2026-06-03',N'2026-2027',N'2026-2027','Legales',10.1700,0.0000,16.1700,N'CSV04; Truncas es el derecho reconocido bruto, independiente de la atribucion del goce'),
(6706,N'BUK:6706:2019-09-10',N'2020-2021',N'2020-2021','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6706,N'BUK:6706:2019-09-10',N'2025-2026',N'2025-2026','Legales',3.9167,0.0000,0.0000,N'CSV08; destino FIFO'),
(6731,N'BUK:6731:2020-10-01',N'2021-2022',N'2021-2022','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6731,N'BUK:6731:2020-10-01',N'2025-2026',N'2025-2026','Legales',25.3333,0.0000,0.0000,N'CSV08; destino FIFO'),
(6796,N'BUK:6796:2019-01-03',N'2022-2023',N'2022-2023','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6796,N'BUK:6796:2019-01-03',N'2025-2026',N'2025-2026','Legales',7.0000,0.0000,0.0000,N'CSV08; destino FIFO'),
(6838,N'BUK:6838:2013-08-09',N'2014-2015',N'2014-2015','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6838,N'BUK:6838:2013-08-09',N'2025-2026',N'2025-2026','Legales',8.0000,0.0000,0.0000,N'CSV08; destino FIFO'),
(6959,N'BUK:6959:2017-11-01',N'2018-2019',N'2018-2019','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6959,N'BUK:6959:2017-11-01',N'2024-2025',N'2024-2025','Legales_Vencidas',11.0000,0.0000,0.0000,N'CSV08; saldo despues de consumir 3 carry'),
(6986,N'BUK:6986:2021-07-08',N'2024-2025',N'2024-2025','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(6986,N'BUK:6986:2021-07-08',N'2021-2022',N'2021-2022','Legales_Vencidas',0.0800,0.0000,0.0000,N'CSV07/08; saldo expirado preservado, no elegible al goce'),

(6986,N'BUK:6986:2021-07-08',N'2025-2026',N'2025-2026','Legales',26.6666,0.0000,0.0000,N'CSV07/08; saldo despues de consumir 3 dias FIFO elegibles'),
(7061,N'BUK:7061:2021-05-17',N'2021-2022',N'2021-2022','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(7061,N'BUK:7061:2021-05-17',N'2024-2025',N'2024-2025','Legales_Vencidas',7.0000,0.0000,0.0000,N'CSV08; destino FIFO'),
(7069,N'BUK:7069:2021-04-06',N'2022-2023',N'2022-2023','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(7069,N'BUK:7069:2021-04-06',N'2025-2026',N'2025-2026','Legales',4.8334,0.0000,0.0000,N'CSV08; destino FIFO'),
(12484,N'BUK:12484:2022-02-01',N'2022-2023',N'2022-2023','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(12484,N'BUK:12484:2022-02-01',N'2025-2026',N'2025-2026','Legales',0.0000,0.0000,0.0000,N'CSV08; consumo Legal FIFO'),
(12484,N'BUK:12484:2022-02-01',N'2026-2027',N'2026-2027','Legales',24.9166,0.0000,26.2500,N'CSV08; saldo tras consumir 1.3334 truncas; componente Truncas bruto permanece'),
(12680,N'BUK:12680:2024-02-26',N'2024-2025',N'2024-2025','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(12680,N'BUK:12680:2024-02-26',N'2026-2027',N'2026-2027','Legales',21.9967,0.0000,24.0800,N'CSV08; saldo tras asignar 1 día efectivo a Truncas'),
(13068,N'BUK:13068:2022-07-01',N'2022-2023',N'2022-2023','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(13068,N'BUK:13068:2022-07-01',N'2024-2025',N'2024-2025','Legales_Vencidas',4.0000,0.0000,0.0000,N'CSV08; destino FIFO'),
(13399,N'BUK:13399:2022-09-29',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(13399,N'BUK:13399:2022-09-29',N'2025-2026',N'2025-2026','Legales',2.2500,0.0000,0.0000,N'CSV08; destino FIFO'),
(14372,N'BUK:14372:2023-08-23',N'2023-2024',N'2023-2024','Legales',0.0000,0.0000,0.0000,N'CSV08; cuenta fuente liberada'),
(14372,N'BUK:14372:2023-08-23',N'2025-2026',N'2025-2026','Legales',18.0000,0.0000,0.0000,N'CSV08; destino FIFO');

IF (SELECT COUNT_BIG(*) FROM @Solicitudes)<>31
    THROW 51223, 'El postcheck no contiene las 31 solicitudes reparables del manifiesto.', 1;

/* EmployeeIDs de la reproyeccion focalizada, incluidos los casos sin nueva atribucion. */
SELECT EmployeeID FROM @Solicitudes
UNION
SELECT EmployeeID FROM @SoloReproyeccion
ORDER BY EmployeeID;

/* 0. Los seis casos sin reatribucion deben conservar identidad, movimiento y todas sus asignaciones. */
SELECT p.EmployeeID,p.VacationID,p.MovementID,p.Bolsa,p.Periodo,p.EarningPeriodId,p.Dias,
       CASE WHEN m.Estado='Vigente' AND m.Dias=-p.Dias
                   AND m.ReversalOfMovementId IS NULL
                   AND m.EmployeeID=p.EmployeeID AND m.ReferenciaID=p.VacationID
                   AND m.VinculoLaboralId=a.VinculoAsignacion
                   AND ABS(ISNULL(a.DiasEfectivos,0)-p.Dias)<=0.00005
                   AND ISNULL(a.FilasCoincidentes,0)=1 AND ISNULL(a.FilasTotales,0)=1
             THEN 'OK' ELSE 'ERROR' END AS Validacion,
       p.Evidencia
FROM @Preservar p
LEFT JOIN dbo.Vacaciones_Movimientos m ON m.MovimientoID=p.MovementID
LEFT JOIN
(
    SELECT a.MovimientoID,
           SUM(CASE WHEN a.Bolsa=p.Bolsa AND a.Periodo=p.Periodo AND a.EarningPeriodId=p.EarningPeriodId THEN a.Dias ELSE 0 END) AS DiasEfectivos,
           SUM(CASE WHEN a.Bolsa=p.Bolsa AND a.Periodo=p.Periodo AND a.EarningPeriodId=p.EarningPeriodId THEN 1 ELSE 0 END) AS FilasCoincidentes,
           COUNT_BIG(*) AS FilasTotales,
           MAX(a.VinculoLaboralId) AS VinculoAsignacion
    FROM dbo.Solicitud_Asignaciones a
    JOIN @Preservar p ON p.MovementID=a.MovimientoID
    GROUP BY a.MovimientoID
) a ON a.MovimientoID=p.MovementID
ORDER BY p.EmployeeID,p.VacationID;

/* 1. Cadena original -> reverso exacto -> reemplazo y los IDs asignados por SQL Server. */
SELECT s.EmployeeID,s.VacationID,s.OriginalMovementID,
       o.Dias AS DiasOriginales,r.MovimientoID AS ReversalMovementID,r.Dias AS DiasReverso,
       n.MovimientoID AS ReplacementMovementID,n.Dias AS DiasReemplazo,
       n.EarningPeriodId AS EarningPeriodMovimientoReemplazo,
       expectedPeriod.EarningPeriodUnico AS EarningPeriodEsperado,
       o.VinculoLaboralId AS VinculoOriginal,r.VinculoLaboralId AS VinculoReverso,
       n.VinculoLaboralId AS VinculoReemplazo,s.VinculoLaboralId AS VinculoManifiesto,
       revs.TotalReversosVigentes,
       CASE WHEN o.Estado='Vigente' AND r.Estado='Vigente' AND n.Estado='Vigente'
                 AND revs.TotalReversosVigentes=1 AND r.ReversalOfMovementId=o.MovimientoID
                 AND r.Dias=-o.Dias AND n.MovimientoAnteriorID=o.MovimientoID
                 AND n.ReferenciaID=s.VacationID AND n.EmployeeID=s.EmployeeID
                 AND n.VinculoLaboralId=s.VinculoLaboralId AND ABS(n.Dias)=s.Dias
                 AND r.VinculoLaboralId=o.VinculoLaboralId
                 AND ((expectedPeriod.PeriodosDevengo=1 AND n.EarningPeriodId=expectedPeriod.EarningPeriodUnico)
                      OR (expectedPeriod.PeriodosDevengo>1 AND n.EarningPeriodId IS NULL))
            THEN 'OK' ELSE 'ERROR' END AS Validacion
FROM @Solicitudes s
LEFT JOIN dbo.Vacaciones_Movimientos o ON o.MovimientoID=s.OriginalMovementID
LEFT JOIN dbo.Vacaciones_Movimientos r ON r.PostingKey=s.ReversalPostingKey
LEFT JOIN dbo.Vacaciones_Movimientos n ON n.PostingKey=s.ReplacementPostingKey
OUTER APPLY
(
    SELECT COUNT(DISTINCT e.EarningPeriodId) AS PeriodosDevengo,
           MIN(e.EarningPeriodId) AS EarningPeriodUnico
    FROM @AsignacionEsperada e WHERE e.VacationID=s.VacationID
) expectedPeriod
OUTER APPLY (SELECT COUNT_BIG(*) TotalReversosVigentes FROM dbo.Vacaciones_Movimientos rx
             WHERE rx.ReversalOfMovementId=s.OriginalMovementID AND rx.Estado='Vigente') revs
ORDER BY s.EmployeeID,s.VacationID;

/* 2. Suma total y detalle de asignacion efectiva de cada reemplazo. */
SELECT s.EmployeeID,s.VacationID,n.MovimientoID AS ReplacementMovementID,n.Dias AS DiasMovimiento,
       ISNULL(x.DiasAsignados,0) AS DiasAsignados,ISNULL(x.Filas,0) AS FilasAsignacion,
       CASE WHEN ABS(ABS(n.Dias)-ISNULL(x.DiasAsignados,0))<=0.00005 THEN 'OK' ELSE 'ERROR' END AS Validacion
FROM @Solicitudes s LEFT JOIN dbo.Vacaciones_Movimientos n ON n.PostingKey=s.ReplacementPostingKey
OUTER APPLY (SELECT SUM(a.Dias) DiasAsignados,COUNT_BIG(*) Filas
             FROM dbo.Solicitud_Asignaciones a WHERE a.MovimientoID=n.MovimientoID) x
ORDER BY s.EmployeeID,s.VacationID;

/* 3. Atribucion por vínculo, earning period, periodo y bolsa según corte conciliado. */
SELECT e.EmployeeID,e.VacationID,e.VinculoLaboralId,e.EarningPeriodId,e.Periodo,e.Bolsa,
       e.Dias AS DiasEsperados,actual.Dias AS DiasActuales,
       CASE WHEN actual.Filas=1 AND ABS(actual.Dias-e.Dias)<=0.00005 THEN 'OK' ELSE 'ERROR' END AS Validacion
FROM @AsignacionEsperada e
OUTER APPLY
(
    SELECT SUM(a.Dias) Dias,COUNT_BIG(*) Filas
    FROM @Solicitudes s JOIN dbo.Vacaciones_Movimientos n ON n.PostingKey=s.ReplacementPostingKey
    JOIN dbo.Solicitud_Asignaciones a ON a.MovimientoID=n.MovimientoID
    WHERE s.EmployeeID=e.EmployeeID AND s.VacationID=e.VacationID
      AND a.VinculoLaboralId=e.VinculoLaboralId AND a.Periodo=e.Periodo AND a.Bolsa=e.Bolsa
      AND (a.EarningPeriodId=e.EarningPeriodId OR (a.EarningPeriodId IS NULL AND e.EarningPeriodId IS NULL))
) actual
ORDER BY e.EmployeeID,e.VacationID,e.Periodo,e.Bolsa;

/* 4. TipoLedger=Legales para asignaciones Truncas y comparación de saldo/reservas/truncas. */
SELECT e.EmployeeID,e.VinculoLaboralId,e.EarningPeriodId,e.Periodo,e.TipoLedger,
       e.SaldoEsperado,l.SaldoPendiente AS SaldoActual,
       e.ReservasEsperadas,l.ReservasAprobadas AS ReservasActuales,
       e.TruncasEsperadas,l.Truncas AS TruncasActuales,rowsFound.FilasLedger,
       CASE WHEN rowsFound.FilasLedger=1 AND ABS(l.SaldoPendiente-e.SaldoEsperado)<=0.00005
                 AND ABS(l.ReservasAprobadas-e.ReservasEsperadas)<=0.00005
                 AND ABS(l.Truncas-e.TruncasEsperadas)<=0.00005
            THEN 'OK' ELSE 'ERROR' END AS Validacion
FROM @CuentaEsperada e
LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.EmployeeID=e.EmployeeID
 AND l.VinculoLaboralId=e.VinculoLaboralId AND l.EarningPeriodId=e.EarningPeriodId
 AND l.Periodo=e.Periodo AND l.Tipo=e.TipoLedger AND l.EsVigente=1
OUTER APPLY (SELECT COUNT_BIG(*) FilasLedger FROM dbo.Vacaciones_LedgerFinal lx
             WHERE lx.EmployeeID=e.EmployeeID AND lx.VinculoLaboralId=e.VinculoLaboralId
               AND lx.EarningPeriodId=e.EarningPeriodId AND lx.Periodo=e.Periodo
               AND lx.Tipo=e.TipoLedger AND lx.EsVigente=1) rowsFound
ORDER BY e.EmployeeID,e.VinculoLaboralId,e.Periodo,e.TipoLedger;

/* 4b. Reproyeccion sin reatribucion nueva: la cuenta huerfana solo puede quedar en cero si existe.
   Un Ledger ausente/duplicado no se interpreta como saldo cero. */
SELECT e.EmployeeID,e.VinculoLaboralId,e.EarningPeriodId,e.Periodo,e.TipoLedger,
       e.SaldoEsperado,l.SaldoPendiente AS SaldoActual,
       e.ReservasEsperadas,l.ReservasAprobadas AS ReservasActuales,
       e.TruncasEsperadas,l.Truncas AS TruncasActuales,rowsFound.FilasLedger,
       CASE WHEN rowsFound.FilasLedger=1 AND ABS(l.SaldoPendiente-e.SaldoEsperado)<=0.00005
                 AND ABS(l.ReservasAprobadas-e.ReservasEsperadas)<=0.00005
                 AND ABS(l.Truncas-e.TruncasEsperadas)<=0.00005
            THEN 'OK' ELSE 'ERROR' END AS Validacion,
       e.Evidencia
FROM @SoloReproyeccion e
LEFT JOIN dbo.Vacaciones_LedgerFinal l ON l.EmployeeID=e.EmployeeID
 AND l.VinculoLaboralId=e.VinculoLaboralId AND l.EarningPeriodId=e.EarningPeriodId
 AND l.Periodo=e.Periodo AND l.Tipo=e.TipoLedger AND l.EsVigente=1
OUTER APPLY (SELECT COUNT_BIG(*) FilasLedger FROM dbo.Vacaciones_LedgerFinal lx
             WHERE lx.EmployeeID=e.EmployeeID AND lx.VinculoLaboralId=e.VinculoLaboralId
               AND lx.EarningPeriodId=e.EarningPeriodId AND lx.Periodo=e.Periodo
               AND lx.Tipo=e.TipoLedger AND lx.EsVigente=1) rowsFound;

/* 5. Negativos residuales en los colaboradores reparados: requieren reconciliacion antes del cierre. */
SELECT l.EmployeeID,l.VinculoLaboralId,l.EarningPeriodId,l.Periodo,l.Tipo,
       l.SaldoPendiente,l.Adelantadas,l.ReservasAprobadas,l.CalculadoEl
FROM dbo.Vacaciones_LedgerFinal l
WHERE l.EsVigente=1 AND l.SaldoPendiente<0
  AND l.EmployeeID IN (SELECT EmployeeID FROM @Solicitudes)
ORDER BY l.EmployeeID,l.VinculoLaboralId,l.Periodo,l.Tipo;

/* 6. Una pasada posterior del posting no puede crear otra atribucion activa para la solicitud. */
SELECT s.EmployeeID,s.VacationID,n.MovimientoID AS ReplacementMovementID,
       later.MovimientoID AS MovimientoPosterior,later.PostingKey,later.CreadoEl,later.Dias,
       later.VinculoLaboralId,later.EarningPeriodId
FROM @Solicitudes s JOIN dbo.Vacaciones_Movimientos n ON n.PostingKey=s.ReplacementPostingKey
JOIN dbo.Vacaciones_Movimientos later ON later.EmployeeID=s.EmployeeID
 AND later.ReferenciaTipo='Solicitud' AND later.ReferenciaID=s.VacationID
 AND later.Estado='Vigente' AND later.TipoMovimiento='Goce'
 AND later.MovimientoID<>n.MovimientoID AND later.CreadoEl>n.CreadoEl
WHERE NOT EXISTS (SELECT 1 FROM dbo.Vacaciones_Movimientos rv
                  WHERE rv.ReversalOfMovementId=later.MovimientoID AND rv.Estado='Vigente')
ORDER BY s.EmployeeID,s.VacationID,later.CreadoEl;

/* 7. Saldos finales completos de los colaboradores reparados para conciliacion. */
SELECT l.EmployeeID,l.VinculoLaboralId,l.EarningPeriodId,l.Periodo,l.Tipo,
       l.Ganadas,l.Tomadas,l.Compensadas,l.Adelantadas,l.Vencidas,l.Truncas,
       l.SaldoPendiente,l.ReservasAprobadas,l.Suspense,l.CalculadoEl
FROM dbo.Vacaciones_LedgerFinal l
WHERE l.EsVigente=1 AND l.EmployeeID IN (SELECT EmployeeID FROM @Solicitudes)
ORDER BY l.EmployeeID,l.VinculoLaboralId,l.Periodo,l.Tipo;
