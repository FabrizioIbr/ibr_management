# Motor de fraccionamiento vacacional 7-8-15

## Alcance

Motor funcional de solo lectura sobre el Ledger V2. No crea un segundo sistema contable ni
reproyecta saldos. Las políticas y atribuciones solo se escriben mediante operaciones explícitas
auditadas; las consultas y simulaciones no las modifican.

## Políticas

- `FixedFlexible7815`: 7 + 8 continuos + flexible = derecho reconocido − 15.
- `LegacyFlexible`: transición histórica legítima; todo el derecho se trata como flexible y no
  se certifica incumplimiento histórico.
- `CustomEntitlement`: derecho especial con capacidad propia; no se impone 7-8-15.
- `ReviewRequired`: identidad insuficiente, derecho menor a 15 días o evidencia ambigua.

## Transición histórica

La fecha de consolidación no determina por sí sola la excepción. Se evalúa el consumo:

- Consumo anterior a la adopción (`EndDate < TransitionCutoff`) incompatible: permite
  `LegacyFlexible`, conserva el saldo contable y registra `HistoricalIncompatible`.
- Consumo posterior a la adopción incompatible: mantiene `FixedFlexible7815`, registra
  `PostAdoptionConflict` y no degrada automáticamente a legado.
- `AccountingTakenDays` incompatible sin consumo fechado suficiente: `InsufficientEvidence`.
- Saldo contable negativo: `NegativeBalance`, sin disponibilidad artificial.

## Atribución de reservas y planificaciones

- `Confirmed` usa la atribución explícita y prevalece.
- `Inferred` reconoce 7 u 8 días como bloque fijo solo con identidad, continuidad y período
  completos, y si el bloque está disponible; si no, intenta flexible y, si tampoco cabe, queda
  `Unresolved`.
- `Unresolved` no inventa disponibilidad: registra `ReservationConflict` y bloquea la
  planificación.
- Una reserva o planificación no equivale a goce efectivo.
- Los planes con `SolicitudId` o con las mismas fechas de una solicitud Buk vigente no se
  descuentan otra vez.
- Al editar, `excludePlanId` excluye la reserva lógica del propio plan antes de revalidar.
- Los planes con borrado lógico no participan.

## Invariantes

1. El derecho nominal no es saldo disponible en períodos en devengo.
2. Los bloques fijos solo se asignan completos: 7 y 8 días.
3. La capacidad flexible es `max(0, reconocido − 15)` y conserva decimales.
4. El residuo decimal permanece contabilizado y no genera una obligación planificable en días
   enteros.
5. Las compras solo reducen el bloque flexible y se toman de `Compensadas` del Ledger.
6. No se suman `Compensadas` y `DiasComprados`.
7. Reservas y planificaciones reducen disponibilidad, pero no equivalen a goce efectivo.
8. Un bloque fijo histórico solo se acredita con una solicitud completa, aprobada, ejecutada y
   asignada íntegramente al mismo vínculo y período.
9. Una solicitud parcialmente asignada a varios períodos no acredita bloques fijos.
10. Un movimiento revertido no acredita goce efectivo.
11. Freeze excluye el vencido de la planificación ordinaria sin modificar el Ledger.
12. Carry conserva la identidad y política del período original; no traslada saldo ni reinicia bloques.
13. Saldo contable negativo nunca produce disponibilidad artificial.
14. Una distribución no puede solaparse y debe cubrir exactamente los días solicitados.
15. Una compra futura se valida contra el saldo flexible comprable y no contra los bloques fijos.
16. El diagnóstico temporal no se persiste como política definitiva.

## Excepciones

- `HistoricalIncompatible`: consumo anterior a la adopción que no cabe en 7-8-15; transición legado.
- `PostAdoptionConflict`: consumo posterior a la adopción incompatible; no degrada a legado.
- `InsufficientEvidence`: no se puede distinguir historial de conflicto posterior.
- `SpecialEntitlement`: derecho menor a 15 o política especial no configurada.
- `IdentityAmbiguous`: falta vínculo o período de devengo.
- `NegativeBalance`: saldo contable negativo.
- `ReservationConflict`: reserva/planificación sin atribución completa o sin bloque disponible.

## Persistencia aplicada

La migración `db/migrations/89_2026-12-07_fraccionamiento_7_8_15.sql` ya fue aplicada en Azure SQL
(`sqldb-ibrmanagement`). El script del repositorio refleja el esquema productivo:

- Tablas temporales con `SYSTEM_VERSIONING`.
- Historial `Vacaciones_Fraccionamiento_Politica_Historial` y
  `Vacaciones_Fraccionamiento_Atribucion_Historial`.
- Columnas de período `SysStartTime` y `SysEndTime`.
- `RowVersion` como token de concurrencia.
- Campos de creación y modificación con actor.
- `Motivo` obligatorio.
- FK compuesta de atribución hacia política.
- `ReviewRequired` excluido de las políticas persistibles.

### Prioridad de lectura

1. Política previamente adoptada y persistida.
2. Evaluación funcional cuando no existe política persistida.
3. `ReviewRequired` cuando no puede determinarse una política segura.

La consulta y la simulación nunca adoptan ni modifican una política.

### Adopción explícita

`VacationFractionationPolicyService.AdoptAsync` es la única vía de escritura. Valida identidad,
versión, motivo, origen y derecho especial; usa guard, transacción, bloqueo de la clave funcional
e historial temporal. Es idempotente para una solicitud idéntica.

### Atribuciones persistidas

`VacationFractionationAttributionService.SaveAsync` valida origen efectivo, bloque, días, JSON y
capacidades agregadas. Bloquea la política por vínculo/período y además serializa en proceso para
evitar dos inserciones concurrentes que consuman el mismo bloque fijo.

- `Confirmada` prevalece sobre `Inferida`.
- Una solicitud anulada, revertida o modificada deja de consumir.
- Una planificación eliminada o representada por una solicitud aprobada no consume dos veces.
- Una compra solo se atribuye a `Flexible` o `NoResuelta`.
- Las atribuciones son metadatos, no movimientos contables.

### Simulación inicial de solo lectura

```powershell
$env:ConnectionStrings__Default = (Get-Content "$env:APPDATA\Microsoft\UserSecrets\265b7c5a-23a4-4628-9403-f7536c49a56c\secrets.json" -Raw | ConvertFrom-Json).'ConnectionStrings:Default'
dotnet run --project tools/Ibr.VacationFractionationSimulation -- --out C:\Temp\fraccionamiento --as-of 2026-12-07
```

Genera un CSV de inventario y un JSON resumen. No escribe políticas, atribuciones, Ledger ni
movimientos.



## Cierre funcional 6.4.1

`PendingConsolidation` is an independent functional state. It may expose a projected policy based on nominal entitlement, but never offers current availability or qualifies for adoption. `Ganadas = 0` during accrual is not evidence of a special entitlement. `ExpiredFreeze` retains accounting balance and offers zero ordinary availability; `ExpiredCarry` retains the original period identity and policy.

Policy adoption uses SQL key-range locking in a serializable transaction. An existing different policy is rejected, including when concurrent writers race. Attribution writes use the same SQL lock and revalidate capacity from the current diagnostic; the in-memory semaphore is only an additional local gate.

The simulation runner includes current `LedgerFinal` periods missing from the V2 projection for diagnostic purposes only. It distinguishes functional state, adopted/proposed/projected policy, authorized current availability, effective commitments, exceptions, and exhausted periods. It does not write the ledger.

### Future adoption tool

`tools/Ibr.VacationFractionationAdoption` accepts a JSON array with `EmployeeId`, `VinculoLaboralId`, `EarningPeriodId`, `Policy`, `SpecialEntitlement`, `PolicyVersion`, `Reason`, and `Origin`. It revalidates each candidate against the selected database. Simulation is the default; `--apply` is required to write. It reports inserted, skipped, conflicted, and failed candidates. It does not create block attributions or modify the ledger.

```powershell
dotnet run --project tools/Ibr.VacationFractionationAdoption -- --input .\candidatos.json --database <target-database> --actor-email <email> [--actor-id <id>]
```

Add `--apply` only for a future explicitly authorized application after reviewing the simulation report. This phase did not run the adoption tool.

### Hallazgos comprobables del inventario 2026-12-07

- El CSV tiene 1.294 períodos y 67 filas con `VinculoLaboralId` vacío; `EarningPeriodId` sí está informado. La ambigüedad identificable en este artefacto es la falta de vínculo laboral. Requieren bloquear adopción y disponibilidad hasta reconciliar identidad.
- Los casos especiales 15309 y 15450 muestran derecho nominal y reconocido de 6 días, con saldos 5 y 1. El artefacto no demuestra por sí solo la fuente de Buk/política que acredita ese derecho; no se adoptaron políticas. El candidato `CustomEntitlement` exige que nominal, reconocido y valor especial coincidan exactamente.
- El caso 17245 / LedgerID 33034 presenta derecho reconocido -0,33 en devengo y saldo 0. El inventario no identifica el movimiento que origina ese valor; ahora queda marcado como `NegativeBalance` y bloquea adopción. La causa contable requiere revisar movimientos fuente.
- Los tres saldos negativos son 16902 (-21,75), 17678 (-3,92) y 17760 (-2). Se bloquean operativamente; no se corrigieron.
- `ReservationConflict` aparece en 6841, 14117, 16612 y 17119. El CSV muestra 33 días planificados para 14117 y cero días agregados para las otras tres filas, lo que indica evidencia no atribuida que no aparece en los totales agregados. El detalle de origen es necesario para confirmar causa; se mantienen bloqueados.
- Hay 71 filas con 783 días planificados. En el artefacto, 24 filas exceden su saldo contable, aunque el diagnóstico previo mencionado en la solicitud indica 21. Las filas excedentes son de devengo; son planes vigentes agregados por período, no consumos ejecutados. No se descuentan del saldo devengado ni se borran.
- Los ejemplos 6887, 13664, 10005, 6854 y 14117 aparecen en devengo. Sus pares saldo/plan son 28/1, 26,42/2, 22,58/8, 8/15 y 14,92/33 respectivamente. La cifra planificada se obtiene de planes vigentes por fechas y período, no constituye disponibilidad autorizada.
- El inventario previo no clasifica períodos vencidos y el lector operativo parte de la proyección V2. El runner/adaptador diagnóstico ahora complementa períodos actuales ausentes con filas `LedgerFinal`; el comportamiento para las 53 filas y Jenni (6761) no se verificó en base porque esta fase no ejecutó consultas productivas.

Estos resultados describen el CSV previo a las correcciones y no son un nuevo inventario. El runner debe ejecutarse manualmente en un entorno autorizado para producir cifras posteriores.

## Correcci�n focalizada 6.4.2 � V2 a V3

Se preserva la clasificaci�n de V2 (incluidos los 228 per�odos FixedFlexible7815 y 157 Legacy consolidados observados en el CSV) y se ajustan la proyecci�n y la cadena del simulador:

- La causa de `DisponibilidadFuturaProyectada=15` con nominal 30 era que se le�a la capacidad flexible actual, que durante devengo es cero. El motor calcula ahora un escenario de consolidaci�n separado (7+8+15), incorpora consumo y compromisos efectivos y deja `DisponibilidadActualAutorizada` en cero para devengos. No cambia `SaldoContable` ni el lector operativo.
- `CompromisosEfectivos` en cero se originaba en la proyecci�n del runner: se exportaba el total de reservas, no el diagn�stico con planes efectivos. Ahora proviene del motor/adaptador, que concilia planes representados por solicitudes aprobadas para evitar doble descuento. Los planes se restan solo de la capacidad proyectada del mismo per�odo financiador; no del saldo devengado. Los casos excedidos siguen en `ReservationConflict`.
- La p�rdida de vencidos estaba en filtros `BagType == Legales` tanto al recuperar filas como al construir diagn�sticos y exportar. El runner y el adaptador incluyen ahora `Legales_Vencidas` actuales, y la selecci�n conserva el tipo de bolsa en su clave para no colapsar una fila vencida con otra legal. La pol�tica Freeze/Carry determina estado y disponibilidad; los vencidos no califican para adopci�n ordinaria.
- Se a�adi� cobertura de proyecci�n nominal, anticipos, bloque fijo, Legacy, compromisos, conflictos por exceso y saldo negativo. La prueba de servicio recorre recuperaci�n desde LedgerFinal, adaptaci�n, clasificaci�n y generaci�n CSV para un vencido en Freeze y Carry.
- La protecci�n de escrituras usa transacci�n serializable y bloqueo SQL por clave en adopci�n y atribuciones. La prueba de concurrencia SQL Server cubre instancias de servicio/contextos separados, pero depende de `IBR_SQLSERVER_TEST_CONNECTION`; aqu� qued� omitida. No se ejecut� validaci�n entre procesos SQL Server.

El CSV V2 reporta 1.294 per�odos; el conteo reproducible de filas exactamente nominal 30/reconocido 0/sin tomas ni planes es 646 (la solicitud report� 647). V2 reporta 775 d�as planificados y cero compromisos exportados. La consulta previa hall� 53 per�odos vencidos/713 d�as y mencion� LedgerID 31674 (EmployeeID 6761), pero no se hizo consulta productiva para comprobar que siga actual, su `BagType` y el detalle de sus 53 filas. La correcci�n cubre ambos tipos de bolsa durante la recuperaci�n/exportaci�n; la cifra real posterior requiere generar V3 con acceso autorizado.

Comando manual (solo lectura; no se ejecut� en esta fase):

```powershell
dotnet run --project tools/Ibr.VacationFractionationSimulation -- --out artifacts/fraccionamiento-v3 --as-of 2026-12-07
```

Configura previamente `IBR_FRACTIONATION_CONNECTION` o `ConnectionStrings__Default` seg�n el entorno autorizado. El runner genera archivos locales y no aplica adopciones.
