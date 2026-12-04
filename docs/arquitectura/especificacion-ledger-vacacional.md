# Especificación técnica candidata — Ledger vacacional

**Estado:** diseño; no implementado.  
**Base candidata:** reconstrucción Escenario B para 846 empleados y variante de derechos corroborados; solo diagnóstica, no es una apertura operativa.  
**Cortes del diagnóstico:** derechos 30/11/2026; aprobaciones y reservas a la consulta del 03/12/2026 (fechas convertidas a Lima). La apertura operativa usará un único corte contable homogéneo.  
**Objetivo:** tener un libro reproducible por vínculo laboral, período y movimiento, sin forzar igualdad con Buk.

## 1. Decisión de arquitectura

El repositorio ya contiene `Vacaciones_Movimientos`, `VacationMovementService`, `VacationLedgerProjector`, `VacationBagFifo`, `Solicitud_Asignaciones`, `VacationClosure`, `VacationRequest` y el C4 `Vacaciones_LedgerFinal`. No se debe construir otro diario ni otro motor FIFO. La evolución propuesta es convertir el libro de movimientos existente en la autoridad contable, enriquecer su trazabilidad laboral y de fuente, y hacer que las vistas actuales consuman una proyección calculada de ese libro.

`Vacaciones_LedgerFinal` es hoy una fotografía consolidada versionada y fuente para planificación; no es un libro de asientos. Se conserva como histórico y como punto de rollback hasta completar la validación. `Vacaciones_ApiBuk`, `Vacaciones_ReporteExcel`, `Vacaciones_Acumuladas`, `Vacaciones_Conciliacion` y las solicitudes permanecen como evidencia/snapshots de origen. `SaldoActualBuk` es comparador informativo con fecha contable no acreditada.

```mermaid
erDiagram
  Empleados ||--o{ Vacaciones_Vinculos : tiene
  Vacaciones_Vinculos ||--o{ Vacaciones_Periodos : contiene
  Vacaciones_Periodos ||--o{ Vacaciones_Movimientos : recibe
  Empleados ||--o{ Solicitudes_Vacaciones : solicita
  Solicitudes_Vacaciones ||--o{ Vacaciones_Movimientos : origina
  Vacaciones_Movimientos ||--o{ Solicitud_Asignaciones : distribuye
  Vacaciones_Vinculos ||--o{ Convenios_Acumulacion : acuerda
  Vacaciones_Periodos ||--o{ Convenios_Acumulacion : conserva_origen
  Vacaciones_Aperturas ||--o{ Vacaciones_Movimientos : publica
  Vacaciones_Fuentes ||--o{ Vacaciones_Movimientos : evidencia
```

`Vacaciones_Vinculos` y `Vacaciones_Fuentes` son conceptos de diseño, no tablas existentes. La clave laboral debe identificar un vínculo específico, no solo `EmployeeID`: `EmployeePeriod` actualmente representa períodos laborales cerrados y el empleo vigente deriva de `Employee.HireDate`. En la fase de esquema se resolverá esa brecha en una única entidad canónica de vínculos, reutilizando `EmployeePeriod` y su `VinculoLaboralId` donde ya exista; no se debe inferir que un reingreso no ocurrió porque `EmpleadoPeriodos` esté vacío. No publicar movimientos vacacionales sin vínculo inequívoco.

## 2. Modelo de datos propuesto

### Entidades existentes que forman el dominio

| Concepto | Tabla/entidad actual | Uso en el diseño |
|---|---|---|
| Persona y estado actual | `Empleados` / `Employee` | Identidad, DNI y vínculo vigente (`HireDate`); el saldo Buk queda solo para comparación. |
| Vínculos laborales cerrados | `EmpleadoPeriodos` / `EmployeePeriod` | Reutilizar su identidad, fechas y empresa como historial; completar modelo canónico de vínculo actual/histórico. |
| Período vacacional | `Vacaciones_Periodos` / `VacationPeriod` | Fechas, derecho Buk como evidencia externa, proporcionalidad, vencimiento y origen. Un período pertenece a un vínculo. |
| Solicitudes | `Solicitudes_Vacaciones` / `VacationRequest` | Réplica sincronizada de Buk; estado, rango y fechas solicitada/aprobada. No es asiento contable. |
| Asiento | `Vacaciones_Movimientos` / `VacationMovement` | Diario append-only: los hechos originales no se editan ni excluyen; se corrigen con contrapartida contabilizada. |
| Distribución de goce | `Solicitud_Asignaciones` / `VacationRequestAssignment` | Detalle del asiento de goce por bolsa, vínculo y período; no vuelve a sumar días. |
| Acuerdo | `Convenios_Acumulacion` / `ConvenioAcumulacion` | Documento, empleado, período de origen, días, firma y estado; no crea derechos por sí mismo. |
| Cierre | `Vacaciones_Cierres` / `VacationClosure` | Snapshot firmado de cierre por vínculo y fecha, no fuente de movimientos. |
| Proyección antigua | `Vacaciones_LedgerFinal` / `VacationLedgerFinal` | Histórico de publicaciones y fuente complementaria auditada; no reimportar sus consumos/saldos. |
| Evidencia Buk | `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, `SyncBukLog` | Snapshot de integración, diagnóstico y auditoría de sincronización. |
| Evidencia importada | `Vacaciones_ReporteExcel`, acumuladas y conciliación | Solo histórico/referencia. Ninguna fila crea automáticamente un movimiento sin un lote de apertura o regla de importación revisada. |

### Campos que el diario necesita garantizar

El asiento existente ya contiene empleado, tipo, bolsa, período, fecha de negocio, días con signo, referencia, razón, estado, creador y marcas de anulación. La especificación requiere además una FK inequívoca al vínculo; `SourceSystem`, `SourceRecordKey`, `ImportRunId`/`OpeningRunId`, `SourceHash`, `PostingKey`, actor y sello UTC; y una regla explícita para identificar asiento original y reverso. Mantener el nombre físico español y mapearlo por EF. Antes de migrar, comparar cada campo con el esquema real y extender solo lo que falte.

La apertura necesita cabecera inmutable (`Vacaciones_Aperturas` como concepto): identificador, fecha/cortes, versión de algoritmo, hash de inputs, escenario (B base o alternativa corroborada), fecha de creación UTC, autor, estado Borrador/Validada/Publicada/Retirada y totales de control. Su detalle conserva cada evidencia con archivo/hoja/fila o tabla/clave, valor original, transformación, período/vínculo resuelto, nivel de confianza, motivo y movimiento resultante. No guardar datos personales innecesarios en logs.

## 3. Semántica de movimientos y proyección

Se conservan los tipos actuales y signo uniforme: entradas positivas aumentan el derecho/saldo; consumos y salidas son negativos. Cada movimiento aplica a un vínculo, período y bolsa, excepto una compensación histórica aún no asignada que queda en una cuenta de suspense del empleado/vínculo, nunca en FIFO por período.

| Hecho | Asiento | Regla |
|---|---|---|
| Derecho anual | `Devengo`, `Legales`, +días | Monto corroborado por período completo; una clave de publicación por vínculo/período/regla. No asumir 30. |
| Derecho proporcional/trunca | `Truncas`, `Truncas`, +días | Se calcula en el período de generación según vínculo, fecha de corte y fórmula vigente; no se suma otra vez como derecho anual. |
| Goce efectivo | `Goce`, −días | Una solicitud aprobada pasa a asiento únicamente por fechas efectivamente gozadas. Se divide por días de negocio entre períodos y queda un solo movimiento fuente, con detalle `Solicitud_Asignaciones`. |
| Reserva aprobada | No es asiento | Proyección temporal separada; resta disponibilidad, no saldo pendiente. Los días futuros se identifican como reservados y no se cuentan como goce. |
| Compensación | `Compensacion`, −días | Se registra manualmente por empleado, vínculo y período, con evidencia/autor. Histórica sin período: suspense, sin FIFO ni ajuste artificial de los períodos. |
| Convenio | Metadato y, cuando corresponda, traspaso | No duplica devengo ni consumo. Mantiene período de origen AC-VN y días cubiertos. |
| Vencimiento/traspaso | Pareja de movimientos | Debe conservar el total global de derechos; origen negativo y destino positivo, misma clave de operación, transacción atómica. |
| Ajuste autorizado | `Ajuste` (+/−) | Solo con motivo, aprobador, evidencia, actor y período/vínculo. No corregir asiento anterior en sitio. |
| Reverso | Una contrapartida de signo opuesto enlazada | El asiento original permanece contabilizado. Se agrega una sola contrapartida por el valor opuesto; ambos entran en la suma. No marcar el original como excluido/anulado y sumar a la vez una contrapartida. |

Las proyecciones por período distinguen, como mínimo: `DerechosGenerados`, `TruncasGeneradas`, `GoceEfectivo`, `Compensaciones`, `Vencimientos/Traspasos`, `SaldoPendiente`, `ReservasAprobadas`, `SaldoDisponible` y `SaldoEnSuspense`. Por período: `SaldoPendiente = derechos + truncas + entradas/salidas de traspaso + ajustes − goce efectivo − compensaciones − vencimientos salientes`. El disponible de un período descuenta sus reservas únicas asignadas. Una reserva aún sin período asignado reduce solo el disponible global, y el motor debe respetar esa retención global al autorizar consumos de cualquier período. Las compensaciones en suspense también reducen una sola vez el disponible global, nunca el saldo de un período/FIFO; se liberan de suspense en la misma transacción que las asigna a su período. El disponible global es la suma de saldos pendientes utilizables de vínculos abiertos, menos compensaciones no asignadas y reservas aprobadas únicas no asignadas/asignadas; no sumar reservas dos veces si ya están distribuidas por período.

`Legales_Vencidas.Ganadas` del Ledger anterior no es un devengo nuevo. `Legales_Vencidas` es una reclasificación del derecho de origen, no duplicación; una pareja de vencimiento tiene suma cero global. Los días adelantados se etiquetan y asignan al período correspondiente, sin tipo restador adicional.

## 4. Derechos, truncas, vínculos y apertura histórica

1. **Vínculo primero.** Resolver DNI/EmployeeID y vínculo por HireDate/cese/reingreso. Toda solicitud de vínculo anterior queda preservada como evidencia histórica, pero no se imputa al saldo del vínculo vigente. Las solicitudes que no pueden asignarse a vínculo se bloquean para publicación.
2. **Derecho anual.** Base B: Macro/IND_PENDIENTES!E (“Días Ganados”) solo si coinciden empleado, vínculo y período y el período está completo al corte. La variante alternativa usa únicamente derechos `Ganadas` reducidos corroborados por evidencia manual y por período; no generaliza los valores Ledger reducidos contradictorios. Derecho incompleto no se convierte en tarifa anual.
3. **Supuesto con evidencia insuficiente.** Conservar el supuesto como movimiento de apertura etiquetado `Supuesto`, con valor, regla, evidencia ausente y confianza; nunca presentarlo como hecho corroborado ni cubrir una diferencia con saldo Buk.
4. **Truncas.** Registrar por separado; respetar aniversario, vínculo y corte. Las truncas de Tiempo Parcial no se derivan de una regla universal. El algoritmo y precisión deben parametrizarse/versionarse y probarse con los casos manuales, sin IDs codificados.
5. **Cierre exacto de período anual.** Cada devengo y trunca lleva un `EarningPeriodId` (período de servicio al que corresponde). Al completar su aniversario, una transacción serializable sella ese período y calcula el derecho objetivo `T` corroborado para ese vínculo/período. Sea `P` el total de derechos ya reconocidos hacia ese mismo derecho (créditos provisionales de trunca y devengos previos, sin netear goces) y `C` el goce ya contabilizado contra `P`. Se publica únicamente el residual `max(0, T − P)`; no se acredita `T` adicional encima de `P`.
   
   En la misma transacción, se reclasifica de `Truncas` a `Legales` el saldo positivo no consumido `max(0, P − C)` por transferencia de piernas opuestas; el importe transferido no cambia el total. Las asignaciones de goce ya existentes permanecen como el único débito. Si `C > P`, no se transfiere saldo negativo: se reclasifica `C − P` días de esa misma asignación como `Adelantada`, sin crear otro movimiento, y queda visible como adelanto pendiente de cobertura. Si `P > T`, se bloquea el cierre automático y se abre excepción de evidencia; no se borra ni se compensa el exceso silenciosamente. El próximo período recibe un nuevo `EarningPeriodId` y su devengo por separado. La transición no suma truncas antiguas como segundo derecho y su clave única hace que repetirla no produzca nuevos asientos.
6. **Sin reingreso comprobado.** No unir saldos entre vínculos por igualdad de EmployeeID. Si dos vínculos usan el mismo ID Buk, identificar cada período laboral; consumos de vínculo previo permanecen en el anterior.
7. **Escenario B diagnóstico, no apertura operativa.** Los 846 IDs, cortes mixtos, componentes y métricas de Escenario B (incluida la variante −10.91 días) son artefactos candidatos de diagnóstico. No insertar esos asientos como apertura: derechos, goce y aprobaciones se recalcularán al corte homogéneo elegido con snapshot de fuentes de ese mismo corte. Mantener B y alternativa como comparadores congelados.
8. **Apertura operativa homogénea.** Elegir un instante de negocio `T` en Lima. Derechos, truncas, goce efectivo, aprobaciones/reservas y vínculos se toman como conocidos y efectivos a `T`; almacenar por separado `EffectiveDate`, `ApprovedAt` y `ObservedAt`. Una aprobación posterior a `T`, aunque su fecha efectiva sea anterior, no altera el snapshot publicado: entra como un delta nuevo con evidencia de cuándo se conoció y fecha efectiva original. Una acción con fecha efectiva posterior a `T` se procesa cuando esa fecha llega.
9. **Deltas posteriores al snapshot.** La apertura queda inmutable. Tras publicarla, consumir eventos desde `T` con checkpoint durable; procesar por `PostingKey` y permitir solapamiento de lectura entre lotes para evitar huecos. Reconciliar cambios retroactivos, cancelaciones y aprobaciones tardías como asientos/reversos posteriores fechados por su vigencia original y observación actual. Antes de cerrar cada lote, confirmar que todos sus hechos fueron persistidos y proyectados; un fallo permite reintento idempotente. No editar ni regenerar silenciosamente la apertura.
10. **Calidad de apertura.** Persistir 637 alta, 179 media y 30 baja como clasificación inicial, con razones por empleado/período. Los 30 de baja reciben candidato visible y bloqueos para uso automático de FIFO, adelantamiento y cierre; no se presentan como saldo certificado ni se descartan. Requieren revisión funcional antes de habilitar consumos que dependan de su distribución histórica. Discrepancias restantes no se cierran al forzar Buk.
11. Los consumos Macro, solicitudes y reservas se comparan por fecha/magnitud/identidad antes de publicar. Solicitud solapada se mantiene como reserva conflictiva; fechas únicas descuentan disponibilidad una sola vez, pero todas las solicitudes/IDs quedan trazables. Solicitudes de vínculo anterior no reducen saldo vigente.

Cada apertura publicada es reproducible: archivos congelados/versionados con hash, parser y versión de regla, corte, zona horaria, reporte de mapeo/exclusiones y resultados de control. Reejecutar crea otra apertura; no modifica la anterior. Requiere aprobación explícita antes de activar la apertura como saldo operativo.

## 5. FIFO, reservas, adelantos y solicitudes

`VacationFifoProposalService`/`VacationBagFifo` ya distribuye consumos entre bolsas y deja `SinSaldo` visible; `VacationRequestAssignment` almacena el detalle. Se reutiliza esta lógica solo donde sus categorías representen la política aprobada. La FIFO operativa debe ordenar por vencimiento legal y antigüedad dentro de la misma cuenta de vínculo; no corre automáticamente para compensaciones. Un consumo que excede derecho se asigna explícitamente a `Adelantada` con vínculo/período futuro y fecha esperada de cobertura, o se bloquea si la política no permite adelanto. La porción adelantada no crea derecho negativo artificial ni elimina el devengo futuro; el saldo por período que la soporta se muestra como obligación/adelanto separado.

Las solicitudes sincronizadas se upsertan por `VacationID` y no se vuelven a contabilizar en cada sync. Los días se postean al llegar cada fecha de goce (no por fecha de aprobación), usando el cómputo de días ya definido por la integración/regla laboral; para rangos parcialmente gozados se contabiliza el segmento cumplido hasta `PeruToday()`. Cambios/cancelaciones después del goce generan reversos o ajuste auditado, nunca sustituyen la historia. Conservar los datos originales Buk y las fechas UTC de sincronización/aprobación; el corte contable convierte la aprobación a `America/Lima`.

Reservas: calcular unión de fechas futuras por empleado/vínculo; guardar qué solicitud aporta cada fecha y marcar solapamientos/conflictos. El mismo día de calendario no reserva dos veces. No interpretar esto como deduplicación que haga Buk: es política explícita de disponibilidad propia. Ante jornadas o cómputo especial, una política versionada convierte fechas únicas a días descontables.

Disponibilidad: `DisponiblePeriodo(p) = SaldoPendiente(p) − ReservasAsignadasUnicas(p)`. Reservas sin asignación FIFO son `ReservaGlobalPendiente` y se retienen del total global; compensaciones verificadas en suspense se retienen con ellas porque representan una salida reconocida aunque su origen esté sin asignar. `DisponibleGlobal = Σ SaldoPendiente(vínculo, período) − Σ ReservasActivasUnicas − Σ CompensacionesEnSuspense`. El cálculo global parte de saldos pendientes sin reserva y resta cada día reservado exactamente una vez; no se calcula sumando saldos por período ya netos de reserva para luego volver a restar holds. La vista por período resta solo las reservas asignadas a ese período; son vistas del mismo compromiso, no partidas que se agregan entre sí. Para autorizar un consumo, la transacción valida que el período/bag de origen conserve su reserva asignada y que, después del consumo, `DisponibleGlobal >= 0`; si falta asignación para una reserva aprobada, la retención global evita que otro consumo comprometa esos días. Un saldo negativo histórico no se oculta: genera bloqueo/alerta y no se compensa usando derechos de otro vínculo. Cuando la reserva se ejecuta, en una transacción se libera el hold de las fechas cumplidas y se publica el goce por las mismas fechas; no hay intervalo en que se descuenten ambos ni en que ninguno reduzca disponibilidad. Al cancelar, libera el hold sin crear asiento contable.

## 6. Compensaciones y convenios AC-VN

Compensación futura: captura en iBr Management con empleado, vínculo, período de origen, días, fecha efectiva, soporte, estado, creador y aprobador. `VacationMovementService.RegistrarCompensacionAsync` ya requiere bolsa Legal y referencia, pero hoy debe reforzarse para vínculo, período obligatorio, clave idempotente, autorización y auditoría. Compra/venta/compensación no se debe inferir desde la API Buk como fuente definitiva.

Las históricas verificadas sin período (incluidas las tres del escenario B, 45 días) se conservan en una lista de asignación pendiente con su impacto global mostrado por separado. No reducir todas las bolsas o períodos con FIFO. Cuando Remuneraciones las resuelva, una operación aprobada genera la compensación en el período exacto y revierte la línea en suspense en una transacción. Los registros con contradicción Portal/Excel quedan pendientes y no descuentan dos veces.

AC-VN preserva el período de origen (no se recrea el derecho en el período actual). `ConvenioAcumulacion` es dato documental, no saldo. Al vencimiento del período, el derecho no vencido se reclasifica una vez a bolsa vencida; el convenio firmado rescata solo los días documentados y no consumidos, con una transferencia de suma cero desde el mismo período. Al cumplirse su fecha/condición de vencimiento, se aplica nueva transferencia o expiración conforme a la política autorizada. Estado, documentos y períodos origen/destino auditados; los días consumidos antes del acuerdo no son rescatables.

## 7. Integraciones y componentes a reutilizar

### Buk

Reutilizar `IBukApiClient`, `IVacationSyncService`, `VacationSyncService`, `BukJobs`, `SyncBukLog`, `VacationRequest` y `VacationPeriod`. Sync actualiza espejo y fechas de observación; no escribe movimientos de derecho/goce/compensación por solo recibir saldo. Para solicitudes, un proceso de reconciliación idempotente detecta elegibilidad, vínculo y consumos efectivos pendientes y llama a la aplicación de goce. `SaldoActualBuk` y snapshots de API alimentan una conciliación en paralelo con fecha de corte explícita, nunca una corrección automática.

### Motor de planificación `MotorRitmoForma`

`MotorRitmoForma` (`PlanningTwoAxis.cs`) calcula ritmo, mínimos, zonas y simulaciones de plan; `VacationTeamService` valida y persiste `Planificacion_Vacaciones`. Su comportamiento funcional queda congelado en este cambio: mismas zonas, reglas de mínimos/pisos, capacidades, resultados, validaciones al guardar, autorizaciones, envíos y conciliaciones (`PlanificacionEnvioService` y conciliación de planes). No cambiar fórmulas ni flujo de plan. Cambiar únicamente la fuente detrás de `VacationPlanningDataSource`/`MpavVacationPlanningFacade`, preservando los contratos y buckets que recibe el motor. Antes del cutover, pruebas de caracterización deben ejecutar entradas idénticas contra C4 y la nueva proyección y confirmar que las salidas del motor son iguales cuando los saldos son iguales. `VacationRitmoSnapshotLoader` y cobertura existente siguen aportando solicitudes/planes existentes, con deduplicación frente al Ledger para no contar un plan aprobado como goce. No activar el motor MPAV persistido duplicado ni agregar un segundo planificador.

Servicios reutilizables: `VacationMovementService` (escritura, anulaciones, traspasos), `VacationLedgerProjector` (proyección), `VacationFifoProposalService`, `VacationBagFifo`, `VacationPeriodResolver`, `VacationPeriodRollover`, `VacationConciliationService`, `VacationHistoryService` y contratos en `Ibr.Application.Vacations`. Revisar y extender; no crear equivalentes paralelos. Los componentes UI (`VacationBalances`, `VacationPeriods`, `VacacionesLedgerPanel`, conciliación y convenios) tienen lógica/longitud excesiva documentada: refactor por servicio/DTO en su portal ControlVacaciones/Remuneraciones, no construir otra pantalla global.

## 8. Idempotencia, integridad y autorización

- `PostingKey` única por hecho de negocio: por ejemplo `BukRequest:{VacationID}:{segmentoFecha}`, `Opening:{RunId}:{SourceRowKey}:{component}`, `Accrual:{Vinculo}:{Periodo}:{ruleVersion}`, `Compensation:{commandId}`. Índice único filtrado a asientos vigentes o tabla de comandos que garantice repetición segura.
- Reverso único: el asiento original no se excluye ni se marca contablemente anulado. Crear como máximo una contrapartida de signo opuesto por original, enlazada mediante `ReversalOfMovementId`, con `PostingKey` propia. La proyección suma original y contrapartida. Una repetición devuelve la contrapartida existente; para corregir el reverso se registra un nuevo hecho de negocio enlazado, nunca se borra ni se revierte recursivamente sin control.
- Goce de solicitud: máximo una distribución vigente por segmento; suma absoluta de asignaciones igual a días del asiento. Las asignaciones no duplican el monto contable.
- Transferencias y vencimientos: exactamente dos piernas de igual magnitud/opuestas, un solo vínculo/período origen y destino según política, neto global cero; insertar o revertir la pareja completa en una transacción, conservando siempre originales y contrapartidas dentro del cómputo.
- Concurrencia: transacción serializable o bloqueo lógico por cuenta (vínculo/período) al asignar FIFO, volver a leer saldos dentro de transacción, validar reservas y persistir movimientos/asignaciones conjuntamente.
- Restricciones de esquema: tipo/bolsa/dirección permitida, `Days != 0`, FK vínculo/empleado, referencia requerida, relación de reverso única por asiento, unique `PostingKey`. Índices por vínculo+período+fecha+estado y origen+clave. El estado de auditoría “revertido” no excluye el original de la proyección.
- Toda mutación invoca `IImpersonationWriteGuard.EnsureCanWriteAsync`; suplantación permanece solo lectura absoluta. Endpoints nuevos/modificados llevan `[Authorize(Policy=...)]`. Auditoría de negocio en UTC con `clock.UtcStamp()` y fechas de negocio `DateOnly`/`clock.PeruToday()`; no `DateTime.Now`.

## 9. Invariantes contables

Validar antes de cada publicación y en conciliación periódica:

1. **Aritmética por cuenta:** saldo de vínculo/período/bolsa = suma de movimientos vigentes aplicables; reserva y suspense no aparecen como asiento de goce/compensación por período.
2. **Total global:** saldo global = suma de saldos de todos los períodos/vínculos activos más ajustes/suspense explícitamente separado; no hay creación/desaparición por reclasificación. Para operaciones de vencimiento/traspaso la suma de piernas es cero.
3. **Jerarquía:** cada movimiento lleva exactamente un empleado y vínculo válido; cada asignación apunta al movimiento y no cambia el total. Vínculos cerrados no alimentan el vigente salvo traspaso/cierre autorizado explícito.
4. **Derecho:** anual/proporcional/trunca no se duplican; `Truncas` no se vuelve a sumar al devengo anual; días de períodos no completos no se convierten en derecho anual completo.
5. **Goce:** suma de asignaciones absolutas = días efectivamente reconocidos del segmento; un día/rango de solicitud no se descuenta dos veces por Macro, Buk, importación o sync. Al corte, futuro permanece reserva.
6. **Compensación:** por período siempre identificable y negativa; período desconocido queda en suspense; ningún saldo de período se altera por compensación no asignada; no se auto-FIFOea.
7. **Reserva:** fechas únicas descuentan disponibilidad una sola vez; reserva no cambia saldo pendiente y al pasar a goce se libera sin coexistencia de ambos débitos.
8. **AC-VN/vencido:** convenio solo reclasifica derechos no gozados del período de origen; acumulada + vencida libre no excede saldo vencido; referencia de convenio única por período y días cubiertos.
9. **Reverso:** original y contrapartida opuesta entran ambos en proyección, por lo que el efecto neto queda neutralizado una sola vez; el original nunca pasa a estado excluido. Una clave única impide crear dos contrapartidas para el mismo original.
10. **Publicación reproducible:** igual hash de fuentes + regla + corte produce mismos asientos de apertura y proyección; una apertura validada no se edita, se reemplaza por nueva versión con delta explicable.

## 10. Discrepancias y reglas operativas

La base B se conserva con sus métricas originales: 652/846 comparadores Buk exactos; diferencia neta +56.42 y absoluta 125.84 días; Portal manual de siete personas, diferencia neta −1.31 y absoluta 1.31 a 03/12. No son objetivos de cuadre: `SaldosBukSyncAt` indica consulta, no corte contable acreditado. La variante corroborada de derechos queda separada y trazable.

Clasificación inicial: 637 alta, 179 media, 30 baja. Alta no significa conciliación Buk verificada. Media permite operación con indicadores y restricciones a correcciones históricas/compensaciones automáticas. Baja: mostrar candidato y faltantes, bloquear postulaciones automáticas de consumo entre períodos, adelantos y cierres; exigir revisión por responsable funcional antes de que sus saldos gobiernen decisiones. Ningún grupo se corrige para igualar `IND_PENDIENTES`, `SaldoActualBuk` o snapshots antiguos.

Los 30 candidatos de baja confianza se inicializan en una apertura como `CandidatoNoCertificado`, con movimientos y evidencia en cuarentena lógica. Se conservan sus períodos/valores disponibles y razón (principalmente Ganadas Ledger sin IND vinculable; para un ingreso posterior al corte falta evidencia de trunca posterior a su ingreso). La activación requiere un aprobador y revisión de los archivos existentes; no se necesita esperar una fuente nueva, pero la falta no se reemplaza con datos inventados. Indicadores separan `saldo certificado`, `saldo candidato` y `saldo disponible`. Regla general, no lista de IDs hardcodeados.

## 11. Reutilización y disposición de los objetos actuales

| Objeto | Decisión |
|---|---|
| `Vacaciones_Movimientos` / `VacationMovement` | Reutilizar como diario; ampliar vínculo, evidencia, clave y relación reverso si faltan. |
| `VacationMovementService` | Evolucionar; reforzar vínculo, compensación por período, contabilización parcial efectiva y posting idempotente. Sustituir su anulación que excluye el original por la semántica única de contrapartida contabilizada. |
| `Solicitud_Asignaciones` / `VacationRequestAssignment` | Reutilizar como desglose no contable; enlazar segmento/periodo y asegurar sumatoria. |
| `VacationLedgerProjector` | Reutilizar como única proyección; extender dimensiones y separar saldo, reservas y suspense. |
| `VacationBagFifo`/proposal | Reutilizar y ajustar por vínculo, expiración y clases aprobadas; una sola implementación FIFO. |
| `Vacaciones_Periodos` / `VacationPeriod` | Reutilizar el período fiscal/vacacional; asociarlo a vínculo y persistir clase/fuente de derecho. |
| `EmpleadoPeriodos` / `EmployeePeriod` | Reutilizar datos cerrados; ampliar/canonicalizar para vínculos sin crear un segundo historial laboral. |
| `Solicitudes_Vacaciones` | Mantener como réplica Buk/evidencia, no convertir en ledger. |
| `Convenios_Acumulacion` | Reutilizar como metadato documental; asegurar FK a período/vínculo origen y asignaciones de rescate. |
| `VacationClosure` | Reutilizar como snapshot de cierre; el saldo se valida contra libro y no sirve de nuevo asiento base. |
| `Vacaciones_LedgerFinal` | Histórico/rollback y comparación; dejar de ser autoridad de saldos tras cutover. |
| `Vacaciones_ReporteExcel`, `Vacaciones_ApiBuk`, acumuladas, conciliación, snapshots | Conservar como capas de evidencia e histórico; no importar sus consumos/saldos al libro nuevo. |
| `VacationSyncService` y `BukJobs` | Mantener sync; agregar consumidor idempotente de hechos elegibles sin acoplar saldo Buk como fuente definitiva. |
| `MotorRitmoForma`, `VacationTeamService` | Reutilizar sin duplicar cálculo de planificación; consumir proyección Ledger detrás de contratos existentes. |
| `MPAV_*` persistido | No conectar como Ledger ni segundo planificador; fuera del alcance salvo decisión empresarial futura. |

## 12. Migración, validación y rollback

1. **Contrato y baseline:** usar el manifiesto SHA-256 siguiente como huella de la evidencia actualmente disponible; no regenerar ni sobrescribir estos artefactos. Antes de iniciar OpenCode, copiar el conjunto completo de fuentes, script, CSV de resultados y este manifiesto a un archivo de auditoría inmutable en almacenamiento seguro fuera del workspace; verificar los hashes de la copia. `db/db_queries/` está excluido de Git y el hash no sustituye la copia de respaldo. Mantener los originales de trabajo sin cambios y excluir del commit sus datos personales. Aceptar diferencias no resueltas como estados explícitos; firmar reglas y precisión.

   Huellas calculadas el 03/12/2026:

   | Archivo | SHA-256 |
   |---|---|
   | `db/db_queries/empleados.csv` | `420B626414A2EDE34EF336448D9F2839DF37FD862CD114FC954DE347565974F5` |
   | `db/db_queries/empleados_primer_periodo.csv` | `ED09945592A1BF53561831F4E66DC6E5C0FF82ADB5ADAD0F3B9700994144E056` |
   | `db/db_queries/ledger_final_completo.csv` | `6A89D6AA5FB49641C6101666E31F352D307F02CEC0B0577E25F308847AA0EC5D` |
   | `db/db_queries/reservas_aprobadas.csv` | `89158946A90F33DD343CC0FB61CEB2D1C0459E4D37BF5308FEAFEAF71175926A` |
   | `db/db_queries/solicitudes.csv` | `E3CB81C3BC01DC4F6B88EB71E9A2444795C4761F9CA5BD6DFC0C2EF8C2517ADA` |
   | `db/db_queries/truncas.csv` | `B13C1C9D9F0660BE18E7524D0FFC50B26CC16E4C24D50567142E2C002FED701A` |
   | `docs/arquitectura/macro_indemnizable.xlsm` | `79A326B8F08C92407329D603827EAE380325EF9895B4B801F2DAC5BF248C5E5F` |
   | `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | `661A0202DA03BE68FD883788249CD7B8FCD796A5CF0355ABB72814148F5F889D` |
   | `db/db_queries/auditoria_reconstruccion/Generar-EscenarioB846.ps1` | `3BECF1A3BFF6A77288C798CB84C863289216B1BC86C58893758A39A7FE558FD7` |
   | `.../REPORTE_CIERRE_AUDITORIA_ESCENARIO_B_846.md` | `4AC66FBC2BF0014C84FC82870C14D2CF5E6897CC54C7019A46E6AE4E4E5097B2` |
   | `.../escenarioB846_por_empleado_periodo.csv` | `7EC4B903ED7ECCF1CC88E735C543316BDBD0C8E7D99ECEEE650C0B08CFEF0C4E` |
   | `.../escenarioB846_por_empleado.csv` | `1382C3D775D22D321642699CC2D352223954A74135EA549BF508BE8113E1479B` |
   | `.../escenarioB846_alternativa_derechos_por_empleado_periodo.csv` | `80D67F024BD0ECD93A67212F225C10BED5A96C804D9B82FB1B5BF6034A4F61AA` |
   | `.../escenarioB846_alternativa_derechos_por_empleado.csv` | `4C61FF72AA394F6E323B6D5B9F3DFEF43BE68622DDF8C5D2A4D6448E870B11F6` |
   | `.../evidencia_manual_derechos_reducidos.csv` | `2F4EBCB5AFFC14FE6033DA86B82076ECCA414CD4D517DB4AFF3A0E449E1EA992` |
   | `.../compensaciones_globales_sin_periodo.csv` | `BB48A21809959E3F863A5C60D955B80B63B30A6286C87024B38FD47E9BE6DA7D` |

   `.../` representa `db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/`. Cualquier archivo fuente, supporting CSV o salida reproducible adicional requerida por el runner debe añadirse al manifiesto antes de congelar el paquete.
2. **Inventario de esquema:** consultas de solo lectura para comprobar tablas, constraints, índices, duplicados, columnas y row counts. Comparar con entidades EF y documentar discrepancias; no asumir que las migraciones históricas están todas aplicadas.
3. **Dominio y pruebas puras:** ampliar tipos/contratos/proyección y construir pruebas de propiedades sobre signos, períodos incompletos, truncas, reingresos, fracciones, reservas solapadas, AC-VN, reversos y reejecución idempotente. Fijar fechas con reloj de pruebas.
4. **Esquema aditivo:** una migración SQL idempotente, transaccional, numerada en `db/migrations/`, con FK/índices/checks y sin renombrar objetos españoles. Requiere autorización explícita de esquema y revisión/backup. App no migra sola.
5. **Apertura sombra:** importar la evidencia a una corrida no operativa, validar hashes y generar reporte por persona/vínculo/período; los usuarios ven comparación con C4 y Buk, sin escritura a los saldos operativos.
6. **Conciliación:** ejecutar invariantes globales y por vínculo/período; revisar duplicados, huérfanos, cuentas negativas, reservas conflictivas y los 30 de baja. La publicación requiere cero fallas estructurales; diferencias históricas pueden quedar como excepción nombrada, no como descuadre corregido.
7. **Piloto de lectura:** adaptar únicamente el datasource del portal y MotorRitmoForma a la proyección sombra para un grupo representativo; demostrar por pruebas de caracterización que zonas, mínimos, capacidades, validación al guardar, envíos y conciliaciones mantienen su comportamiento. No cambiar reglas ni flujo de planificación.
8. **Cutover gradual:** apertura validada y aprobada; habilitar escrituras de movimientos para cohortes piloto. Sin sincronizar ni reconciliar hacia Buk. Medir idempotencia y doble consumo.
9. **Expansión:** cohortes por confianza, habilitando baja solo tras revisión de apertura y con restricciones de negocio; monitoreo diario inicialmente.
10. **Rollback antes de habilitar escrituras:** la nueva proyección sigue en sombra y no recibe asientos operativos. Se puede devolver el datasource a C4 mediante feature flag; conservar apertura/snapshot y evidencia para continuar el piloto. No hay movimientos nuevos que reconciliar.
11. **Rollback después de habilitar escrituras:** pausar el consumidor y las nuevas escrituras del piloto de manera controlada, drenar y confirmar el checkpoint/outbox. No apuntar la aplicación solo a C4: este no representa necesariamente vínculos, suspense ni movimientos posteriores y los ocultaría. Volver UI/API a versión anterior solo si esa versión incluye un adaptador compatible que lee la proyección del Ledger nuevo para los hechos desde el cutover; de lo contrario, mantener la lectura nueva en modo seguro hasta desplegar el puente. Alternativamente, generar y validar una proyección C4 de compatibilidad sin perder dimensiones y demostrar igualdad antes de activar fallback. No borrar ni revertir movimientos válidos como parte del rollback. Reanudar posting/reproyección por `PostingKey` sin huecos ni duplicados.

### Matriz mínima de pruebas de aceptación

- Reprocesar el mismo lote y sync N veces deja un solo hecho activo por `PostingKey`.
- Solicitud que cruza período se divide correctamente; días anteriores al corte son goce y futuros reserva; no se resta dos veces en transición.
- Solicitudes superpuestas conservan ambos IDs, muestran conflicto y descuentan la unión de fechas una vez.
- Solicitud del vínculo cerrado no toca el saldo vigente aunque EmployeeID coincida.
- Adelanto conserva deuda/etiqueta y se cubre con devengos futuros; no crea derecho futuro antes de fecha.
- Compensación sin período no se asigna por FIFO; al asignarla, suspense se cancela y movimiento periodizado aparece atómicamente.
- Convenio AC-VN conserva período de origen, no crea días ni devuelve consumos pasados.
- Reversar goce crea una sola contrapartida opuesta; original y reverso suman cero, una repetición no crea otra contrapartida y el débito no se devuelve dos veces.
- Al aniversario, P=10, C=4 y T=30 producen transferencia neta cero de los 6 restantes más un crédito residual de 20; total derecho=30 y consumo=4. Con C=13, la misma transición marca 3 de la asignación original como adelantados, acredita residual 20 y no duplica el goce. Una repetición deja exactamente los mismos asientos.
- Apertura diagnóstica B no se puede publicar operativamente; la apertura homogénea y deltas tardíos conservan cortes EffectiveDate/ApprovedAt/ObservedAt y no dejan huecos tras reintento.
- Rollback post-escritura sigue mostrando cada movimiento nuevo desde el adaptador/proyección compatible; el lector C4 aislado se rechaza si omite filas.
- Reconciliación verifica sumas globales y por cuenta, parejas de traspaso, ausencia de doble derecho/consumo y total de reservas distinto del pendiente.
- Los siete casos manuales de validación registrados en la auditoría son pruebas de regresión con sus cortes conocidos; no se usan como ajuste ni como fixture de igualdad universal.

## 13. Plan de trabajo para OpenCode

Ejecutar cada fase en rama separada y en prompts con alcance cerrado; no pedir a OpenCode que haga el rediseño entero de una vez.

1. **Exploración y ADR:** mapear consumidores de `VacationMovementService`, C4, `VacationPeriod`, `EmployeePeriod`, `VacationRequestAssignment` y sync; escribir ADR de vínculo, apertura, reserva y suspense. Sin cambios de BD.
2. **Modelo de vínculo y contratos:** acordar el identificador canónico de vínculo y migración de current HireDate + EmployeePeriod; añadir DTOs/versiones de apertura solo tras autorización. No tocar auth/sync.
3. **Contabilidad pura:** completar proyector y cálculos de días/segmentos, saldo/reserva/suspense separados; pruebas de invariantes sin EF/UI.
4. **Persistencia idempotente:** migration aditiva; comandos de apertura y movimientos con PostingKey, reverso, auditoría, guards, autorización y concurrencia; pruebas de integración SQLite y SQL Server cuando disponible.
5. **Buk como evidencia:** sync de solicitudes upsert sin escribir saldo; job aparte procesa segmentos efectivos y reservas en modo dry-run, luego habilitación controlada. Buk balance permanece comparador.
6. **Apertura de 846:** registrar Escenario B y alternativa corroborada como corridas diagnósticas inmutables con evidencia/hashes, no como apertura operativa. Después generar una nueva apertura al corte homogéneo elegido; comparar con ambos CSV históricos y poner 30 bajas en estado candidato restringido.
7. **Planificación:** cambiar solo datasource/proyección y conciliación de planes/solicitudes. Caracterizar y preservar zonas, mínimos, capacidades, validación, envíos y conciliaciones de MotorRitmoForma/VacationTeamService; probar equivalencia con datos idénticos y ausencia de doble conteo en `VacationRitmoSnapshotLoader`.
8. **UI ControlVacaciones/Remuneraciones:** extraer lógica de componentes grandes a Application/Infrastructure, exponer saldos por período, reservas, suspense, evidencia y calidad; Radzen, `SchemaDataGrid`/`SchemaForm`, textos españoles y política explícita.
9. **Sombra y piloto:** despliegue de esquema autorizado, lectura paralela sin escritura masiva; comparar invariantes, cortes y comportamiento de una cohorte de confianza alta; aprobación antes de posting.
10. **Rollout y retiro gradual:** activar por cohorts y feature flag, mantener C4 histórico/rollback; retirar autoridad de C4 solo tras ventana acordada y sin borrar tablas históricas.

Cada tarea OpenCode debe nombrar archivos existentes a reutilizar, prohibir la creación de un segundo Ledger/FIFO/planificador, incluir pruebas de su cambio y listar explícitamente “no tocar” (sync Buk, políticas, suplantación, esquema, producción) hasta que la fase cuente con la autorización correspondiente.

## Fuentes revisadas en el repositorio

- `docs/database/13-decisiones-arquitectonicas.md` (MotorRitmoForma operativo y MPAV persistido desconectado).
- `docs/database/05-ciclo-vida.md`, `docs/database/14-cierre-auditoria.md`.
- `db/migrations/36_2026-11-23_vacaciones_movimientos.sql`, `37_2026-11-23_vacaciones_acumulada_reasignacion.sql`, `34_2026-11-23_ledger_version_vigente.sql`.
- `src/Ibr.Domain/Entities/VacationMovement.cs`, `VacationLedgerFinal.cs`, `VacationPeriod.cs`, `EmployeePeriod.cs`, `VacationRequest.cs`, `ConvenioAcumulacion.cs`, `VacationClosure.cs`.
- `src/Ibr.Infrastructure/Vacations/VacationMovementService.cs`, `VacationLedgerConsolidatorService.cs`, `VacationPeriodRollover.cs`, `VacationFifoEngine.cs`, `VacationPlanningDataSource.cs`, `MpavVacationPlanningFacade.cs`.
- `src/Ibr.Application/Vacations/VacationLedgerProjector.cs`, `VacationBagFifo.cs`, `Planning/PlanningTwoAxis.cs`.
- [Cierre de auditoría Escenario B](../../db/db_queries/auditoria_reconstruccion/escenarioB_846_2026-11-30_derechos_2026-12-03_aprobaciones/REPORTE_CIERRE_AUDITORIA_ESCENARIO_B_846.md).
