# 02 · ADR — Decisiones arquitectónicas del Ledger vacacional v2

> Estado: **propuesto / aceptado para la Fase 1**. Cada decisión tiene contexto, decisión,
> consecuencias y estado. Ninguna decisión de este documento autoriza todavía cambios de
> esquema, sync, suplantación ni despliegue.

## ADR-01 · El diario de movimientos es la autoridad contable

**Contexto.** Hoy `Vacaciones_LedgerFinal` (C4) es a la vez fotografía, fuente de planificación
y, vía rollover/sync/consolidación, autoridad de saldo. `Vacaciones_Movimientos` existe pero no
gobierna.

**Decisión.** El libro `Vacaciones_Movimientos` es la **autoridad contable** por vínculo,
período y movimiento. C4 se conserva como histórico versionado, comparador y punto de rollback;
tras el cutover deja de ser autoridad. Las vistas y el motor consumen una **proyección calculada**
del diario.

**Consecuencias.**
- No se crea un segundo diario.
- `VacationLedgerProjector` pasa a ser la única traducción diario → vista.
- Sync Buk deja de escribir saldos autoritativos; solo evidencia y consumidor de hechos.
- Se requiere un adaptador de lectura C4 para rollback (§ADR-09 de la especificación).

## ADR-02 · Identificador canónico de vínculo laboral

**Contexto.** Todo el dominio vacacional usa solo `EmployeeID`. `EmpleadoPeriodos` guarda
períodos cerrados y tiene `VinculoLaboralId` (`BUK:{EmployeeID}:{FechaIngreso}`) pero nadie lo
escribe. Un reingreso con el mismo `EmployeeID` mezclaría saldos.

**Decisión.** Adoptar la clave canónica `VinculoLaboralId = BUK:{EmployeeID}:{FechaIngreso}`
como identidad de vínculo, reutilizando `EmployeePeriod` y su columna existente donde ya exista.
El vínculo vigente se deriva de `Employee.HireDate` + `FechaCese = NULL`; los cerrados de
`EmpleadoPeriodos`. **No** se infiere ausencia de reingreso porque `EmpleadoPeriodos` esté vacío.
No se publican movimientos sin vínculo inequívoco.

**Consecuencias.**
- Movimientos, períodos, solicitudes y asignaciones deben llevar la dimensión de vínculo.
- Solicitudes de vínculo anterior quedan como evidencia y no imputan al vigente.
- Se requiere migración aditiva y backfill aprobados en Fase 2 (no en esta fase).

## ADR-03 · Reverso por contrapartida, nunca por exclusión

**Contexto.** `VacationMovementService.AnularAsync` marca `Estado = 'Anulado'` y el proyector
excluye la fila. `VacationPeriodRollover` muta movimientos en sitio.

**Decisión.** El diario es **append-only**. Los hechos originales no se editan ni se excluyen;
se corrigen con **una** contrapartida de signo opuesto enlazada por `ReversalOfMovementId` y con
`PostingKey` propia. La proyección suma original y contrapartida. Repetir el reverso devuelve la
contrapartida existente.

**Consecuencias.**
- Se sustituye la semántica de anulación que excluye.
- El estado de auditoría "revertido" no saca el original de la proyección.
- El rollover se reescribe como parejas de asientos.

## ADR-04 · Idempotencia por `PostingKey`

**Contexto.** Solo existe un índice único de referencia filtrado que no cubre devengos ni
apertura (`ReferenciaID IS NULL`).

**Decisión.** Introducir `PostingKey` única por hecho de negocio con patrón
`BukRequest:{VacationID}:{segmentoFecha}`, `Opening:{RunId}:{SourceRowKey}:{component}`,
`Accrual:{Vinculo}:{Periodo}:{ruleVersion}`, `Compensation:{commandId}`. Índice único filtrado a
asientos vigentes o tabla de comandos. La apertura y los devengos dejan de depender de chequeos
por empleado.

**Consecuencias.** Reprocesar un lote N veces deja un solo hecho activo; habilita reintentos
idempotentes de sync y apertura.

## ADR-05 · Apertura inmutable y homogénea por corrida

**Contexto.** La apertura actual es un `Ajuste` por empleado, sin cabecera, hash ni versión de
regla; bloquea solo por existencia por empleado.

**Decisión.** Toda apertura se registra en una cabecera inmutable (`Vacaciones_Aperturas` como
concepto) con fecha/corte, versión de algoritmo, hash de inputs, escenario, autor, estado
(Borrador/Validada/Publicada/Retirada) y totales de control, más un detalle de evidencia por
fila. La apertura operativa usa **un único corte homogéneo** en `America/Lima` con
`EffectiveDate`, `ApprovedAt` y `ObservedAt` separados. El Escenario B (846 IDs) y la variante
corroborada son **diagnóstico congelado**, no apertura operativa. Reejecutar crea otra corrida;
no modifica la anterior.

**Consecuencias.** Los deltas posteriores al corte se consumen con checkpoint durable por
`PostingKey`; una aprobación tardía entra como hecho nuevo, no reescribe el snapshot.

## ADR-06 · Reservas y disponible global separados del saldo pendiente

**Contexto.** Hoy una solicitud aprobada futura consume saldo como si ya fuera goce; no hay
modelo de reservas.

**Decisión.** Las reservas aprobadas son una **proyección temporal separada** que resta
disponibilidad, no saldo pendiente. Días futuros se marcan reservados y no cuentan como goce.
`DisponiblePeriodo(p) = SaldoPendiente(p) − ReservasAsignadasUnicas(p)`;
`DisponibleGlobal = Σ SaldoPendiente − Σ ReservasActivasUnicas − Σ CompensacionesEnSuspense`.
La unión de fechas se descuenta una sola vez; reservas solapadas conservan ambos IDs y se marcan
conflicto. Al ejecutarse la reserva, en una transacción se libera el hold y se publica el goce.

**Consecuencias.** El motor de planificación recibe buckets que distinguen saldo y reserva sin
cambiar sus fórmulas.

## ADR-07 · Suspense explícito para compensaciones sin período

**Contexto.** La compensación histórica sin período se escribe hoy como `Legales` con período
nulo y afecta el saldo como cualquier movimiento.

**Decisión.** Una compensación sin período verificada va a una **cuenta de suspense** del
empleado/vínculo, nunca a FIFO por período. Reduce una sola vez el disponible global; al asignarse
a un período se libera de suspense y se crea el movimiento periodizado en la misma transacción.
Los registros con contradicción quedan pendientes y no descuentan dos veces.

**Consecuencias.** Se expone `SaldoEnSuspense` y no se altera ningún saldo de período por
compensación no asignada.

## ADR-08 · Truncas y cierre exacto de período anual

**Contexto.** El proyector ignora el tipo `Truncas`; el rollover muta Truncas→Devengo en sitio
y depende de C4.

**Decisión.** Cada devengo y trunca lleva `EarningPeriodId` (período de servicio al que
corresponde). Al completar el aniversario, una transacción serializable sella el período y
calcula el derecho objetivo `T`. Con `P` = derechos ya reconocidos y `C` = goce contabilizado,
se publica solo `max(0, T − P)`; se reclasifica `max(0, P − C)` de `Truncas` a `Legales` por
piernas opuestas sin cambiar el total; si `C > P` se marca el exceso como `Adelantada` sin crear
otro movimiento; si `P > T` se bloquea el cierre y se abre excepción. La clave única hace la
transición repetible sin duplicar.

**Consecuencias.** Truncas deja de ser un derecho paralelo o invisible; el cierre es auditable e
idempotente.

## ADR-09 · FIFO única, por vínculo y por vencimiento legal

**Contexto.** Coexisten `VacationBagFifo`, `VacationFifoEngine` y `VacationFifoProposalService`
con órdenes y fuentes distintas.

**Decisión.** Una sola FIFO operativa sobre el diario, ordenada por vencimiento legal y
antigüedad dentro de la cuenta de vínculo. No corre automáticamente para compensaciones. Un
consumo que excede derecho se asigna explícitamente a `Adelantada` (con período futuro y fecha
esperada de cobertura) o se bloquea según política; no crea derecho negativo artificial.

**Consecuencias.** Se consolidan/adaptan las implementaciones existentes; no se crea una cuarta.

## ADR-10 · Cutover por feature flag con pruebas de caracterización

**Contexto.** El motor de planificación es puro y estable, pero su entrada de saldo/cobertura
proviene de C4 en varios puntos.

**Decisión.** Cambiar **solo** la fuente detrás de `IVacationPlanningDataSource` **y** de las
lecturas de saldo/matriz/cobertura de `VacationTeamService`, preservando contratos y buckets.
No se cambian fórmulas, mínimos, zonas, capacidades, validaciones, envíos ni conciliaciones.
Pruebas de caracterización ejecutan insumos idénticos contra C4 y la nueva proyección y exigen
salidas iguales cuando los saldos son iguales. El cutover es gradual por cohortes con feature
flag; C4 permanece como rollback. Tras habilitar escrituras, un rollback no puede apuntar solo
a C4: debe existir un adaptador/proyección compatible que lea los movimientos nuevos.

**Consecuencias.** `MotorRitmoForma` y `VacationTeamService` conservan su comportamiento
funcional; solo cambia la procedencia de los datos.

## ADR-11 · Buk como evidencia, no como fuente de saldo

**Contexto.** El sync actual escribe C4 y dispara rollover de movimientos.

**Decisión.** `VacationSyncService` mantiene el espejo (`Vacaciones_ApiBuk`,
`Solicitudes_Vacaciones`, `SyncBukLog`) y las fechas de observación. Un proceso de
reconciliación **idempotente y separado** detecta elegibilidad, vínculo y consumos efectivos
pendientes y publica goces vía `PostingKey`. `SaldoActualBuk` es comparador informativo con fecha
de corte explícita, nunca corrección automática. El goce se postea a la fecha de disfrute, no a
la de aprobación.

**Consecuencias.** No se duplica el consumo por recibir saldo; el corte contable convierte
aprobaciones a `America/Lima`.
