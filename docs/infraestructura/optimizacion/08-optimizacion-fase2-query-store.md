# 08 · Optimización Fase 2 — Evidencia real de Query Store

> **Alcance:** análisis exclusivo de los QueryID aportados (últimos 7 días). No es una auditoría
> genérica. **No se modificó** código funcional, configuración Azure, índices ni migraciones.
> No hay acceso a producción; los QueryID y sus métricas son datos **reportados** por el solicitante.
>
> **Limitación de evidencia:** el repositorio no contiene el texto SQL de cada `query_id`. La
> correspondencia QueryID → código se estableció por **forma de la consulta + conteo de ejecuciones**
> y se valida con `09-verificacion-query-store-fase2.sql` (sección 1). Toda correspondencia se marca
> como **comprobada** (coincide con el código y los conteos) o **hipótesis** (requiere texto/plan real).
>
> **Datos de partida (7 días):** 30 planes, 367.567 ejecuciones, 51.959,90 ms CPU, 4.382.723 lecturas
> lógicas. Plataforma sin adopción multiusuario y sin evidencia de saturación: el foco es **trabajo
> repetitivo**, no capacidad.

---

## 0. Resumen ejecutivo y priorización

| # | Hallazgo | QueryID | Causa raíz | Naturaleza |
|---|---|---|---|---|
| **H1** | Recálculo de snapshot **por empleado y por mes** al guardar un plan; recalcula meses no afectados y repite lectura completa | 3151, 3150, 3252 (+6679, 6080) | `RefrescarSnapshotAsync` expande el rango a **todos los `MaxUseDate`** del ledger y llama `RecalcularEmpleadoAsync` mes a mes | **N+1 por diseño + fan-out de meses** |
| **H2** | Recomputación FIFO/ledger **por empleado** en cada carga de saldos/cola; consulta de revisión **por solicitud** | 6065/5891, 6064/5890, 5940/6081, 6679, 6080 | `GetBalancesAsync → LoadPlanningLedgerAsync → ReservationBuilder → ProposeCore`, y `HasPendingReviewAsync` dentro del `foreach (request)` | **N+1 / trabajo repetido** |
| **H3** | Catálogo de 7 definiciones consultado en cada recálculo | 1733 | No hay caché; `VacationDefinitions` se lee completa por empleado/mes | **Lectura repetida de catálogo** |
| **H4** | `UPDATE` de solo `ActualizadoEn` aun sin cambios | 3395 | `AplicarEntrada` siempre asigna `ActualizadoEn` y `SaveChanges` persiste el cambio | **Escritura no-op** |
| **H5** | CTE recursivo con `COALESCE(BossIDMap, BossID)` no sargable | 872 | `COALESCE` impide seek; `IX_Empleados_BossIDMap` no cubre `BossID` ni `Status/CompanyID`; además el CTE se repite por chequeo de alcance | **Plan/índice** |
| **H6** | `OPENJSON` sobre `Solicitud_Asignaciones` con arrays grandes | 6623/6290 | `ids.Contains(assignment.Movement.EmployeeId)` (traducción EF) con hasta ~500 IDs | **Cardinalidad/compilación** |

### Orden de implementación recomendado (independiente y medible)

| Fase | Cambio | Riesgo | Impacto esperado | Medición |
|---|---|---|---|---|
| **P1-a** | Revisión pendiente **por lote** en vez de por solicitud (H2) | Bajo | Elimina la mayor parte de 34.149 ejecuciones | 6065/5891 ↓; mismo set bloqueado |
| **P1-b** | Reducir fan-out de meses y **deduplicar** recálculos (H1) | Medio | 22.956 recalcs y 10.296 updates ↓ | 3151/3150/3252/3395 ↓; snapshots idénticos |
| **P1-c** | Caché de `Vacaciones_Definitions` (H3) | Bajo | 23.526 ejecuciones ↓ | 1733 ↓; invalidación tras sync |
| **P2-a** | Reutilizar ledger/reservas/propuesta ya calculados en la misma operación (H2) | Medio | 6679/6080/5940/6081 ↓ | mismas respuestas de saldos |
| **P2-b** | CTE sargable + caché de IDs de equipo (H5) | Medio | 872 lecturas lógicas ↓ | mismo conjunto de IDs |
| **P3-a** | Suprimir `UPDATE` de solo `ActualizadoEn` (H4) | Medio (semántica) | 10.296 updates ↓ | valores y semántica acordada |
| **P3-b** | Chunking de `OPENJSON` / TVP (H6) | Bajo | CPU 5.157 ms ↓ | mismas filas |

> **Regla:** cada cambio se libera y mide por separado. Ninguno reduce autorización, guard de escritura,
> suplantación read-only, idempotencia, integridad del ledger ni reglas de cierre.

---

## 1. Origen de las consultas repetitivas

### 1.1 Mapa QueryID → código (evidencia)

| QueryID | Ejec. reportadas | Forma | Método exacto | Línea | Cadena de llamadas |
|---|---:|---|---|---|---|
| **3151** | 22.956 | solicitudes por `EmployeeID` | `IndicatorSnapshotService.RecalcularEmpleadoAsync` → `db.VacationRequests.Where(EmployeeId == …)` | `IndicatorSnapshotService.cs:226-229` | `PlanificacionColaborador.razor:1553-1554` → `VacationTeamService.RefreshIndicatorSnapshotsAsync` (`:2040-2041`) → `RefrescarSnapshotAsync` (`:2048`) → `foreach month` (`:2083`) → `RecalcularEmpleadoAsync` (`:184`) |
| **3150** | 22.956 | planificaciones vigentes por empleado | `RecalcularEmpleadoAsync` → `db.VacationPlans.Where(EmployeeId == …)` | `IndicatorSnapshotService.cs:221-224` | misma cadena que 3151 |
| **3252** | 22.956 | snapshot por empleado/año/mes | `RecalcularEmpleadoAsync` → `db.IndicatorSnapshots.FirstOrDefault(Anio/Mes/EmployeeId)` | `IndicatorSnapshotService.cs:234-236` | misma cadena que 3151 |
| **6679 / 5023** | 52.274 | lectura completa de empleado por PK | `RecalcularEmpleadoAsync` (`:203-208`) **+** `VacationFifoProposalService.ProposeCoreAsync` (`:63-68`) **+** `VacationMatrixService` (`:24-29`) | ver columna | `22.956` (recálculo) + `≈29.172` (propuesta FIFO) = **52.128**, muy próximo a 52.274 |
| **6080 / 6683** | 29.172 | períodos laborales por empleado | `ProposeCoreAsync` → `db.EmployeePeriods.Where(EmployeeId == …)` | `VacationFifoProposalService.cs:70-73` | `GetBalancesAsync` (`:262`) → `ComputeBalancesAsync` (`:279`) → `LoadPlanningLedgerAsync` (`:57`) → `OfficialV2PlanningLedgerReader.LoadAsync` (`:15`) → `VacationReservationBuilder.BuildAsync` (`:15`) → `ProposeCoreAsync` (`:95-97`) |
| **6065 / 5891** | 34.149 | movimientos **pendientes de revisión** | `VacationOpeningReviewPolicy.HasPendingReviewAsync` (`ReviewState == 'Revision'`) | `VacationOpeningReviewPolicy.cs:81-95` | Invocada **dentro del `foreach (request)`** de `ProposeCoreAsync` (`:128-139`) → por eso supera a 29.172 |
| **6064 / 5890** | 28.083 | ledger vigente con **confianza Baja** | `VacationOpeningReviewPolicy.GetBlockedEmployeeIdsAsync` → `LedgerFinales.Where(IsCurrent && Confidence == 'Baja')` | `VacationOpeningReviewPolicy.cs:25-32` | `IsBlockedAsync` (`:46-50`) / `IsBlockedForPeriodAsync` (`:103-113`); llamadores: `VacationPeriodCloseV2.cs:48-50`, `VacationClosingRepairService.cs:216`. **Hipótesis alterna:** lectura `IsCurrent` de `OfficialV2PlanningLedgerReader.cs:38-41` (requiere confirmar texto). |
| **5940 / 6081** | 18.830 | movimientos de **goce vigentes** | `VacationReservationBuilder` goce (`Type == 'Goce' && State == 'Vigente'`) y/o `VacationEffectiveAssignments.LoadAsync(goceOnly:true)` | `VacationReservationBuilder.cs:50-58`; `VacationEffectiveAssignments.cs:57-64` | `OfficialV2PlanningLedgerReader.LoadAsync` (`:29-30`, `:47-48`) → `ReservationBuilder.BuildAsync` |
| **872** | 335 | CTE recursivo de jerarquía | `TeamHierarchy.GetEmployeeIdsAsync` | `TeamHierarchy.cs:22-34` | `VacationTeamService.GetTeamEmployeeIdsAsync` (`:3193-3196`) por **cada chequeo de alcance**; `IndicatorSnapshotService.GetAsync/GetProjectionAsync` (`:421`, `:615`) |
| **1733** | 23.526 | `Vacaciones_Definitions` | `RecalcularEmpleadoAsync` → `ToDictionaryAsync` | `IndicatorSnapshotService.cs:216-218` (dominante); también `CaptureAsync:68-70`, `VacationTeamService.cs:303`, `MaestrosService.cs:198-200` | recálculo por empleado/mes |
| **3395** | 10.296 | `UPDATE` solo de `ActualizadoEn` | `AplicarEntrada` asigna `snapshot.ActualizadoEn = capturedAt`; `SaveChangesAsync` | `IndicatorSnapshotService.cs:401`; `:278-285` | subconjunto de los 22.956 recálculos que sí guardan |
| **6623 / 6290** | 27 | `OPENJSON` sobre `Solicitud_Asignaciones` | `VacationEffectiveAssignments.LoadAsync` → `ids.Contains(assignment.Movement.EmployeeId)` | `VacationEffectiveAssignments.cs:57-80` | `VacationQueueService.GetQueueAsync` (`:94-95`, ≤500 IDs), `VacationFractionationService` (`:111-112`), `OfficialV2PlanningLedgerReader` (`:29-30`) |

### 1.2 La coincidencia de 22.956: causa raíz

No es casualidad: **22.956 es el número de llamadas a `RecalcularEmpleadoAsync`**. Cada llamada
ejecuta **exactamente** una consulta de solicitudes (3151), una de planes (3150) y una de snapshot
(3252). La cadena es:

```
PlanificacionColaborador.razor:1553
  └─ VacationTeamService.RefreshIndicatorSnapshotsAsync(employeeId, desde, hasta)   :2040
       └─ RefrescarSnapshotAsync(employeeId, desde, hasta)                          :2048
            ├─ months = [ mes actual, meses de [desde..hasta], TODOS los MaxUseDate del ledger ]  :2051-2073
            └─ foreach (month in months)                                            :2083
                 └─ IIndicatorSnapshotService.RecalcularEmpleadoAsync(employeeId, anio, mes)      :2087
                      ├─ Empleado por PK                                               :203-208
                      ├─ OfficialV2PlanningLedgerReader.LoadAsync([employeeId])         :211-214
                      │    ├─ movimientos vigentes + Vacaciones_Movimientos             :24-28
                      │    ├─ VacationEffectiveAssignments.LoadAsync ([employeeId])     :29-30
                      │    ├─ LedgerFinal vigente                                       :38-41
                      │    ├─ VacationReservationBuilder.BuildAsync([employeeId])       :47-48
                      │    │    ├─ Employees + EmployeePeriods                          :26-33
                      │    │    ├─ goce vigente                                         :50-58
                      │    │    ├─ solicitudes aprobadas                                 :69-76
                      │    │    ├─ effective goce (goceOnly)                             :80-81
                      │    │    └─ ProposeCoreAsync(employee)                            :95-97
                      │    └─ Employees + EmployeePeriods (segunda vez)                 :71-78
                      ├─ Definiciones (tabla completa)                                  :216-218
                      ├─ Planes por empleado                                            :221-224
                      ├─ Solicitudes por empleado                                       :226-229
                      └─ Snapshot por empleado/año/mes                                  :234-236
```

**Motivo histórico del fan-out:** el comentario de `RefrescarSnapshotAsync` (`:2060-2062`) explica que
los vencimientos del ledger pueden caer en un mes distinto al del plan y el mismo plan cambia el
`Necesario` de ese mes. Es una regla **correcta**, pero hoy se implementa recalculando **todos** los
meses de vencimiento en **cada** guardado, aunque solo cambie el plan del mes editado.

**Trabajo repetido demostrable por conteo:**

- `ProposeCoreAsync` se invoca dentro de `ReservationBuilder` una vez por empleado del lote
  (`:88-106` ya tiene `proposalCache` **por lote**), pero el recálculo de snapshot crea un **nuevo**
  lector, un **nuevo** `ReservationBuilder` y un **nuevo** `ProposeCoreAsync` por cada mes.
- `HasPendingReviewAsync` se ejecuta **una vez por solicitud** dentro de `ProposeCoreAsync`
  (`:128-139`): de ahí 34.149 > 29.172.
- `VacationDefinitions` se relee completa en cada recalculo (7 filas, pero 23.526 veces).

### 1.3 Consultas que **no** justifican cambio

- Las lecturas de catálogo (`Areas`, `Cargos`, `Companies`, `Portals`) y la jerarquía de indicadores
  en `GetAsync`/`GetProjectionAsync` son de baja frecuencia; **no** son el problema.
- El scheduler no consulta SQL por minuto (ya optimizado). No tocar.

---

## 2. Caso A — N+1 y fan-out del refresco de snapshots

### A.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| Expansión de meses | `src/Ibr.Infrastructure/Vacations/VacationTeamService.cs:2051-2073` |
| Bucle mes a mes | `...VacationTeamService.cs:2083-2096` |
| Recálculo individual | `src/Ibr.Infrastructure/Vacations/Indicators/IndicatorSnapshotService.cs:184-287` |
| Consultas repetidas | `:203-208`, `:216-218`, `:221-224`, `:226-229`, `:234-236` |
| Llamada desde UI | `src/Ibr.Web/Components/Portals/ControlVacaciones/PlanificacionColaborador.razor:1553-1554` |
| Llamadas internas tras guardar | `VacationTeamService.cs:1125, 1519-1520, 1607, 1672, 2022, 2190, 2278, 2303` |
| Recálculo del lote diario | `IndicatorSnapshotService.cs:710-731` (5 pasadas/día) |

**¿Por qué existe?** Mantener actualizados los indicadores del colaborador tras guardar/editar/cancelar
un plan, incluyendo el mes del plan y los meses de vencimiento; se difiere para no bloquear la respuesta
(`deferIndicatorSnapshots`, `PlanificacionColaborador.razor:2035-2118`).

**Causa comprobada:** por cada operación se recalculan **todos** los meses de vencimiento vigentes del
empleado, no solo los afectados. Cada mes vuelve a leer empleado, definiciones, planes, solicitudes y
snapshot; y además dispara toda la cadena de ledger/reservas/FIFO.

**Consultas actuales por operación [ESTIMADO]:** si un empleado tiene 5–8 `MaxUseDate` distintos y el
plan abarca 1–2 meses, `RefrescarSnapshotAsync` ejecuta **~6–10** `RecalcularEmpleadoAsync`; cada uno
genera ~20-30 sentencias (ver árbol §1.2). Total ~150–300 sentencias por guardado de plan. Los 22.956
recálculos producen ~10.296 escrituras (el resto se omite por mes cerrado, sin datos o bloqueado).

### A.2 Alternativa propuesta

0. **Salida temprana antes de cargar datos (alto impacto, bajo riesgo).** En
   `RecalcularEmpleadoAsync` el snapshot se consulta **después** de cargar ledger, definiciones, planes
   y solicitudes (`:211-236`), y recién en `:240` se descarta el mes cerrado. Mover la lectura del
   snapshot y el chequeo `Cerrado && mode != Recalculo` **antes** de `OfficialV2PlanningLedgerReader`,
   definiciones, planes y solicitudes evita casi todo el trabajo de los meses cerrados, con la **misma**
   semántica (no se reescribe un cerrado). Igual para el chequeo de "sin datos".
1. **Calcular los meses afectados, no todos los vencimientos.** Derivar los meses del delta real:
   - meses del rango anterior/nuevo del plan (para `Actualizar` ya se llama con ambos rangos);
   - meses de vencimiento **solo de las bolsas consumidas/producidas por el plan** (no de todo el ledger);
   - mes actual.
   Si por regla de negocio un plan puede alterar el `Necesario` de cualquier vencimiento, acotar a los
   vencimientos cuyo período cruza el plan, no a todos.
2. **Deduplicar** la lista de meses (ya usa `Contains`, mantener) y **descartar** los meses cerrados
   antes de llamar (`Cerrado = true` y modo Diario) sin abrir el mes.
3. **Recalcular en lote** los meses del empleado en **una sola** carga: nuevo método
   `RecalcularEmpleadoMesesAsync(employeeId, (anio,mes)[])` que cargue una vez
   empleado/definiciones/planes/solicitudes/snapshots y reutilice un **contexto de cálculo** por
   empleado (ledger, reservas, propuesta FIFO). Esto reduce de `M × ~25` a `~25 + M`.
4. **Reutilizar el contexto** ya calculado por `Presenter.LoadAsync`/`GetBalancesAsync` de la misma
   operación (ver Caso B), en vez de reconstruirlo en cada mes.
5. **Coalescer** refrescos concurrentes del mismo empleado (debounce por clave empleado+día) para que
   una ráfaga de guardados no genere N refrescos completos. Mantener ejecución **después** de confirmar
   el plan (no cambiar la semántica: el plan ya está guardado).

### A.3 Impacto

| Dimensión | Impacto |
|---|---|
| **CPU** | Reduce proporcionalmente las 51.959,90 ms de CPU, especialmente 3151/3150/3252/1733 y toda la cadena FIFO. |
| **RAM** | Menos `DbContext`, listas de movimientos/ledger/planes materializadas por mes. |
| **Red** | Menos round-trips a SQL (crítico en Azure SQL remoto). |
| **SQL** | Menos ejecuciones, menos presión de plan cache y bloqueos; menos `UPDATE` no-op (3395). |

### A.4 Riesgos funcionales

- **No cambiar** el valor de ningún indicador ni la regla de meses cerrados. El modo `Cierre` y
  `Recalculo` conservan su semántica (`:118-123`, `:238-240`).
- Si se acota el fan-out, validar que un plan que modifica un vencimiento **de otro período** siga
  recalculando ese mes. La prueba de equivalencia debe cubrir ese caso.
- Mantener `BlockedEmployees` (No escribir snapshots de empleados bloqueados por revisión/confianza).

### A.5 Pruebas de equivalencia

1. Para una muestra de empleados con 1, 2 y 3 períodos y planes en distintos meses: comparar
   `Indicadores_Snapshot_Mensual` campo por campo antes/después para **todos** los meses del rango.
2. Mes cerrado: mismo `Cerrado`, `FechaCierre`, `ActualizadoEn` (con la regla acordada) y valores.
3. Plan que cruza vencimiento: el mes de vencimiento se recalcula igual.
4. Ráfaga de 3 guardados seguidos: resultado final idéntico y menos ejecuciones.
5. Repetir con empleado bloqueado por `ReviewState='Revision'` o `Confianza='Baja'`.

### A.6 Rollback

- Cambio detrás de flag/parámetro (`IndicatorSnapshots:ModoRecalculo = Individual|Lote`).
- Conservar el método individual intacto; el lote lo reutiliza por dentro o se revierte el commit.
- Sin cambios de esquema. Sin cambios de cron.

---

## 3. Caso B — Recomputación FIFO/ledger por empleado y revisión por solicitud

### B.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| Revisión **por solicitud** | `src/Ibr.Infrastructure/Vacations/VacationFifoProposalService.cs:128-139` |
| Query de revisión | `src/Ibr.Infrastructure/Vacations/VacationOpeningReviewPolicy.cs:81-95` |
| Bloqueo por confianza Baja | `...VacationOpeningReviewPolicy.cs:25-32` |
| Propuesta FIFO por empleado | `...VacationFifoProposalService.cs:54-270` (empleado `:63-68`, períodos `:70-73`, movimientos `:77-83`, solicitudes `:85-94`) |
| Llamada por empleado en lote | `src/Ibr.Infrastructure/Vacations/VacationReservationBuilder.cs:88-106` (`ProposeCoreAsync` en `:95-97`) |
| Cadena de saldos | `VacationTeamService.GetBalancesAsync:262` → `ComputeBalancesAsync:279` → `LoadPlanningLedgerAsync:57` → `OfficialV2PlanningLedgerReader.LoadAsync:15` → `ReservationBuilder.BuildAsync:15` |
| Cola de conciliación | `VacationQueueService.GetQueueAsync:19-105` (lote ≤500); `GetRequestsAsync:184` |
| Matriz | `VacationMatrixService.GetMatrixAsync:18-143`; `BuildQualityAsync:145-153` |

**¿Por qué existe?** `ProposeCoreAsync` es la **única** resolución de bolsa/período (comentario
`:52-53`); reservas y goces deben consumir la misma decisión. La revisión por solicitud acota el bloqueo
al período afectado y evita que una revisión histórica congele todo el empleado (`:99-114`).

**Causa comprobada:** `HasPendingReviewAsync` se ejecuta **una vez por cada solicitud aprobada** dentro
del `foreach` de `ProposeCoreAsync`, cuando bastaría **una** consulta por lote para todo el empleado
(o para todo el conjunto). Por eso 34.149 > 29.172. Además, cada carga de saldos vuelve a ejecutar la
propuesta FIFO por empleado, y cada recálculo de snapshot la vuelve a ejecutar para el mismo empleado.

**Consultas actuales [ESTIMADO]:** por cada lote de N empleados en la cola/saldos:
`1 CTE + ~6 consultas de lote + N × (1 empleado + 1 períodos + 1 movimientos + 1 solicitudes +
R solicitudes × 1 revisión + 1 propuesta)`. Con N≈500 y R≈3, ~2.500+ sentencias por carga.

### B.2 Alternativa propuesta

1. **Revisión por lote (P1, bajo riesgo):** reemplazar el `HasPendingReviewAsync` por solicitud por:
   - una sola consulta `GetBlockedEmployeeIdsAsync(db, employeeIds)` (ya existe, `:17-44`) por lote, o
   - una consulta por empleado que devuelva el conjunto de `(EmployeeId, Period, Vinculo)` en revisión,
     y resolver en memoria con la misma regla (excluir revisión heredada de apertura).
   Respeta el alcance por período/vínculo si se conserva la clave; para el caso de `ProposeCoreAsync`
   por empleado, al menos hacer **una** consulta por empleado en lugar de R.
2. **Batch de propuesta FIFO:** nuevo `ProposeCoreBatchAsync(employeeIds)` que cargue movimientos,
   solicitudes, períodos y empleados en lote y construya las propuestas en memoria reutilizando un
   único `DbContext`. Mantener la lógica `BuildLots/Allocate` intacta.
3. **Contexto de cálculo por operación:** en `GetBalancesAsync`/`Presenter.LoadAsync`, calcular
   ledger + reservas + propuesta **una vez por empleado** y pasarlo a matriz, indicadores y refresco de
   snapshot de la misma operación (evita reconstruir en cada mes/servicio).
4. **Reutilizar empleados/períodos ya cargados:** `OfficialV2PlanningLedgerReader` (`:71-78`) y
   `VacationReservationBuilder` (`:26-33`) vuelven a leer `Employees` y `EmployeePeriods` que el
   recálculo ya tiene. Pasar esas colecciones al builder.

### B.3 Impacto

- **CPU/SQL:** elimina la mayor parte de 34.149 + 28.083 + 18.830 ejecuciones y de 52.274/29.172.
- **RAM:** menos materialización repetida de movimientos/ledger/planes por empleado.
- **Red:** menos round-trips; mejora p95 de la pantalla de saldos/cola.
- **Riesgo:** la regla de revisión es de **autorización operativa**; debe preservarse exactamente.

### B.4 Riesgos funcionales

- Conservar la exclusión de revisión heredada de apertura (`IsInheritedOpeningReview`, `:57-63`).
- Conservar el alcance por `period`/`vinculo` (`:89-94`).
- No cambiar el orden FIFO, identidad de vínculo, reservas ni idempotencia.
- El batch debe usar el mismo `asOf` y las mismas reglas de `PriorizarLegales`/`Freeze`.

### B.5 Pruebas de equivalencia

1. Para una muestra con solicitudes en varios períodos: mismo conjunto de casos
   (`ConfianzaBaja`, `SinSaldo`, `Solapada`, etc.) y mismas asignaciones antes/después.
2. Empleado con revisión en un período y no en otro: el bloqueo sigue acotado.
3. Revisión heredada de apertura: no bloquea, igual que hoy.
4. Lote de 1, 50, 500 empleados: mismos resultados que la ejecución individual.
5. Comparar `Solicitud_Asignaciones` y reservas generadas en una operación de goce.

### B.6 Rollback

- Flag `Vacations:Fifo:Modo = Individual|Lote`; conservar `ProposeCoreAsync` y usarlo como fallback.
- Revertir el commit; sin DDL. La consulta de revisión por lote ya existe y es reversible.

---

## 4. Caso C — Jerarquía recursiva (QueryID 872)

### C.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| CTE | `src/Ibr.Infrastructure/Vacations/TeamHierarchy.cs:22-34` |
| Uso desde alcance | `VacationTeamService.GetTeamEmployeeIdsAsync:3193-3196`; llamadas de chequeo en `:492, 509, 783, 821, 992, 1382, 1547, 1629, 1983, 2155, 2212, 2250, 3159` |
| Uso desde indicadores | `IndicatorSnapshotService.GetAsync:421`, `GetProjectionAsync:615` |
| Índice actual | `IX_Empleados_BossIDMap` (`EmployeeConfiguration.cs:72-73`; migración 61:40) |
| Filtros | `COALESCE(BossIDMap, BossID)`, `Status='activo'`, `CompanyID=2`, `EmployeeID<>@bossId`, tope 50 |

**¿Por qué existe?** Un solo CTE compartido para que matriz, indicadores y auditoría resuelvan el mismo
equipo; `COALESCE` implementa la regla **BossIDMap manda sobre BossID** (comentario `:20`).

**Causa comprobada:** `COALESCE(BossIDMap, BossID)` **no es sargable**. El índice sobre `BossIDMap` no
sirve para el `UNION ALL` ni cubre `BossID`; `Status`/`CompanyID` no están en el índice. Además
`GetTeamEmployeeIdsAsync` **no** usa la caché de 20 s que sí usa `GetTeamEmployeesAsync` (`:3165-3171`),
por lo que cada chequeo de alcance re-ejecuta el CTE.

### C.2 Alternativa propuesta (dos niveles, sin DDL primero)

**Nivel 1 (sin esquema, preferido):** reescribir el CTE con predicados **sargables** por separado,
preservando exactamente la precedencia:

```sql
-- Ancla
SELECT EmployeeID, BossIDMap, BossID
FROM Empleados
WHERE Status='activo' AND CompanyID=2 AND EmployeeID<>@bossId
  AND (BossIDMap = @bossId OR (BossIDMap IS NULL AND BossID = @bossId))
UNION ALL
-- Recursión
SELECT e.EmployeeID, e.BossIDMap, e.BossID
FROM Empleados e
JOIN Jerarquia j
  ON (e.BossIDMap = j.EmployeeID OR (e.BossIDMap IS NULL AND e.BossID = j.EmployeeID))
WHERE e.Status='activo' AND e.CompanyID=2 AND j.NivelJerarquico < 50
```

Esto permite seek por `BossIDMap` y por `BossID` (con `BossIDMap IS NULL`), sin `COALESCE`.

**Nivel 2 (si Nivel 1 no basta):** columna calculada persistida e indexada, **sujeta a autorización de
esquema**:

```sql
ALTER TABLE dbo.Empleados
  ADD JefeEfectivoID AS (COALESCE(BossIDMap, BossID)) PERSISTED;
CREATE INDEX IX_Empleados_JefeEfectivo_Activo
  ON dbo.Empleados (CompanyID, Status, JefeEfectivoID)
  INCLUDE (EmployeeID);
```

La columna calculada **no** cambia la regla: es exactamente `COALESCE(BossIDMap, BossID)`. No se
reemplaza la lógica de negocio; solo se materializa para el seek.

**Nivel 3 (rendimiento de aplicación):** cachear el **conjunto de IDs** por jefe (no las entidades) con
TTL corto e invalidación tras sync/BossIDMap; o memoizar por operación (scoped). Hoy
`GetTeamEmployeesAsync` cachea 20 s pero `GetTeamEmployeeIdsAsync` no.

### C.3 Impacto

- 932.260 lecturas lógicas en 335 ejecuciones (~2.783 lecturas/ejecución). Con seeks, bajaría a
  decenas/cientos según el tamaño del árbol.
- Menos CPU y menos latencia en cada chequeo de alcance (afecta a toda la UI de vacaciones).
- Índice adicional: coste de escritura en `Empleados` (bajo; el padrón cambia poco).

### C.4 Riesgos funcionales

- **Autorización:** el conjunto de IDs debe ser idéntico. Cubrir `BossIDMap` nulo, override, ciclo
  (tope 50), inactivos, otra empresa y auto-referencia.
- La caché de IDs es de **seguridad**: si se implementa, invalidar en el sync de empleados y en el
  cambio de `BossIDMap`; TTL corto y por jefe. Alternativa más segura: memoización por operación.

### C.5 Pruebas de equivalencia

1. Comparar `SELECT EmployeeID` del CTE viejo vs nuevo para raíces con: sin subordinados, 1 nivel,
   varios niveles, `BossIDMap` nulo/override, ciclo, empleado inactivo, otra empresa, jefe incluido.
2. Prueba de autorización: un jefe no ve empleados fuera de su árbol (mismos 403/404).
3. Medir lecturas lógicas y CPU antes/después con el mismo árbol.

### C.6 Rollback

- Nivel 1: revertir el SQL del CTE (cambio aislado, sin DDL).
- Nivel 2: `DROP INDEX` + `DROP COLUMN` (script reversible, previa autorización).
- Nivel 3: desactivar caché por configuración.

---

## 5. Caso D — Caché de `Vacaciones_Definitions` (QueryID 1733)

### D.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| Lectura en recálculo | `IndicatorSnapshotService.cs:216-218` (dominante) |
| Lectura en captura diaria | `IndicatorSnapshotService.cs:68-70` |
| Lectura en saldos | `VacationTeamService.cs:303` |
| Otras lecturas | `MaestrosService.cs:198-200`; `VacationAdminService.cs:169-171`; `VacationPeriodCloseV2.cs:235`; `VacationConsolidationStateService.cs:77`; `VacationLedgerConsolidatorService.cs:84,341` |
| Escritura (sync) | `VacationSyncService.UpsertDefinitionsAsync:1527-1558` (SaveChanges `:1555`) |
| Carga del sync | `VacationSyncService.LoadVacationDefinitionsAsync:1090-1097` |
| Caché existente | `AddMemoryCache()` (`DependencyInjection.cs:73`; `Program.cs:109`); usada por `PortalService`, `MaestrosService`, `VacationTeamService` |

**¿Por qué existe?** El catálogo se consulta en cada operación para resolver políticas por
`DefinitionId`; se lee de BD para reflejar cambios de Buk sin reiniciar.

**Causa comprobada:** no hay caché para definiciones; 7 filas leídas 23.526 veces. El 99 % proviene de
`RecalcularEmpleadoAsync` (22.956) + captura diaria (≈570 en 7 días) + saldos.

### D.2 Alternativa propuesta

1. Crear `IVacationDefinitionCache` (singleton/`IMemoryCache`) con clave única y `GetAsync(db)`:
   - valor: `IReadOnlyDictionary<int, VacationDefinition>` inmutable;
   - TTL de seguridad (p. ej. 30–60 min) **además** de invalidación explícita.
2. **Invalidar** en `UpsertDefinitionsAsync` **después** de `SaveChangesAsync` (`:1555`) — único punto
   de escritura en el repositorio — y en cualquier futura edición administrativa. Si se desea robustez
   multi-instancia, incluir `LastSyncAt` máximo como versión y validar contra BD de forma barata.
3. Inyectar la caché primero en la ruta caliente: `IndicatorSnapshotService` (captura y recálculo) y
   `VacationTeamService.ComputeBalancesAsync`. Extender después a los demás consumidores.
4. Mantener el `ToDictionary` como fallback cuando la caché esté deshabilitada.

### D.3 Impacto

- Elimina ~23.500 ejecuciones de una lectura trivial (bajo CPU individual, alto en frecuencia).
- RAM: 7 objetos por proceso; despreciable.
- SQL: menos round-trips y menos ruido en Query Store.
- Riesgo: datos obsoletos si falla la invalidación.

### D.4 Riesgos funcionales

- Las definiciones afectan política vacacional y clasificación de bolsas: una caché obsoleta puede
  cambiar un cálculo. Invalidar **siempre** tras sync; TTL corto; log de versión.
- No cachear por usuario; es catálogo global.
- Si hay varias instancias, la invalidación explícita solo afecta a la instancia que sincroniza; el TTL
  acota la obsolescencia. Documentar.

### D.5 Pruebas de equivalencia

1. `GetAsync` devuelve exactamente el mismo diccionario que la consulta directa.
2. Tras `UpsertDefinitionsAsync`, la siguiente lectura refleja los nuevos valores (invalidación).
3. Concurrencia: dos lecturas simultáneas no corrompen la caché.
4. Cálculo de política/snapshot idéntico antes/después.

### D.6 Rollback

- `Vacations:DefinitionsCache:Enabled = false` → vuelve a BD.
- Revertir el commit; sin DDL.

---

## 6. Caso E — Escrituras de solo `ActualizadoEn` (QueryID 3395)

### E.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| Asignación de `ActualizadoEn` | `IndicatorSnapshotService.cs:401` (`AplicarEntrada`) |
| Guardado | `IndicatorSnapshotService.cs:278-285` (`RecalcularEmpleadoAsync`) |
| Guardado por lote | `IndicatorSnapshotService.cs:167-179` (`CaptureAsync`) |
| Regla de mes cerrado | `:118-123`, `:238-240` |

**¿Por qué existe?** `ActualizadoEn` registra la última vez que se calculó la foto; el recálculo
siempre lo actualiza aunque los 20+ campos calculados no cambien.

**Causa comprobada:** de 22.956 recálculos, 10.296 llegaron a `SaveChanges` con **solo** `ActualizadoEn`
modificado. No es un problema de índice ni de bloqueo; es **escritura no-op**.

### E.2 Alternativa propuesta (respetando la semántica)

**Opción 1 (preferida, sin cambio semántico):** reducir primero los recálculos (Caso A). Al recalcajustar
solo meses afectados, los 10.296 updates bajan proporcionalmente sin tocar el significado de
`ActualizadoEn`.

**Opción 2 (supresión de escritura, requiere aprobación funcional):** antes de asignar, comparar todos
los campos calculados con el snapshot existente (incluyendo `Cerrado`, `FechaCierre`). Si son iguales y
`mode == Diario`, **no** asignar `ActualizadoEn` ni llamar `SaveChanges`. Esto cambia el significado
operativo de `ActualizadoEn` ("última evaluación" vs "último cambio real"): **decisión del dueño
funcional**.

**Opción 3 (preserva semántica, requiere DDL):** añadir columna `UltimaEvaluacionEn` para registrar la
evaluación aunque no haya cambio, y actualizar `ActualizadoEn` **solo** cuando cambien datos. Requiere
migración y autorización.

> **No** cambiar `Cerrado`, `FechaCierre`, `OrigenCalculo` ni la regla de mes cerrado.

### E.3 Impacto

- Menos `UPDATE`, menos log, menos bloqueo y menos presión de escritura en `Indicadores_Snapshot_Mensual`.
- Sin impacto en lecturas.
- Riesgo: interpretación de `ActualizadoEn` en UI/auditoría.

### E.4 Riesgos funcionales

- Si se suprime la escritura, la UI puede mostrar una fecha de actualización más antigua aunque el
  cálculo se ejecutó. Acordar con RRHH/TI.
- No suprimir escrituras en `Cierre` ni `Recalculo` manual.
- No perder cambios reales por comparaciones con tolerancia incorrecta (usar igualdad exacta de
  `decimal` ya calculado, no redondeos nuevos).

### E.5 Pruebas de equivalencia

1. Para N empleados/meses: mismo conjunto de valores antes/después.
2. Mes con cambio real: se actualiza `ActualizadoEn` (según la opción elegida).
3. Mes sin cambio: no se escribe (Opción 2/3) o se escribe solo `ActualizadoEn` (comportamiento actual).
4. Mes cerrado: intacto.

### E.6 Rollback

- Opción 1: revertir el cambio de fan-out (Caso A).
- Opción 2: flag `IndicatorSnapshots:EscribirSoloCambios = false`.
- Opción 3: conservar la columna nueva; revertir el uso.

---

## 7. Caso F — `OPENJSON` sobre `Solicitud_Asignaciones` (QueryID 6623/6290)

### F.1 Evidencia y ubicación

| Elemento | Archivo / línea |
|---|---|
| Consulta EF | `VacationEffectiveAssignments.LoadAsync` → `ids.Contains(assignment.Movement.EmployeeId)` | `VacationEffectiveAssignments.cs:57-80` |
| Reversos | `VacationEffectiveAssignments.cs:85-95` |
| Llamador con lote grande | `VacationQueueService.GetQueueAsync:94-95` (hasta 500 IDs) |
| Llamador por lote | `VacationFractionationService:111-112` |
| Llamador por recálculo | `OfficialV2PlanningLedgerReader.LoadAsync:29-30` |
| Otros | `VacationReservationBuilder:80-81`; `VacationLedgerRegularizationService:181,302`; `VacationPreviewService`; `VacationHistoryService` |

**¿Por qué existe?** EF Core traduce `Contains` sobre una colección de parámetros a `OPENJSON` en SQL
Server/Azure SQL. Se usa para evitar N+1 al cargar asignaciones de varios empleados.

**Causa comprobada (forma):** `ids.Contains(assignment.Movement.EmployeeId)` obliga a un `JOIN` a
`Vacaciones_Movimientos` y a `OPENJSON(@ids)`. Con arrays grandes, el coste es de **compilación/parseo**
y de join, no de lecturas (162 lecturas lógicas en 27 ejecuciones). El plan puede quedar fijado para un
tamaño de array y degradarse con otro (parameter sniffing de cardinalidad).

### F.2 Alternativa propuesta

1. **Chunking:** dividir `ids` en lotes de 100–200 y unir resultados en memoria; evita arrays enormes y
   planes inestables. Mantener el orden final si el consumidor lo requiere.
2. **Evitar `Contains` sobre navegación:** cargar primero `Vacaciones_Movimientos` por
   `EmployeeId` (batch) y luego `Solicitud_Asignaciones` por `MovementId IN (...)`; o usar una tabla
   temporal/TVP con join. Esto hace el join explícito y sargable.
3. **Caso escalar:** si `ids.Count == 1`, usar `assignment.Movement.EmployeeId == id` (sin OPENJSON).
   Esto cubre el recálculo por empleado (la mayoría de ejecuciones de otros QueryID).
4. **Reutilizar** las asignaciones ya cargadas por `OfficialV2PlanningLedgerReader`/`ReservationBuilder`
   en la misma operación (evitar la segunda consulta `goceOnly`).
5. **Índices a validar** (no crear aún): `Vacaciones_Movimientos(EmployeeId, Estado, TipoMovimiento)`
   INCLUDE (`ReferenceType`, `ReferenceId`, `Days`, `ReversalOfMovementId`) y
   `Solicitud_Asignaciones(MovementId)` (ya existe `IX_Asig_Movimiento`, `:26`).

### F.3 Impacto

- **CPU:** 5.157,33 ms en 27 ejecuciones (~191 ms/ejeción) es el mayor coste unitario del set; chunking
  y el caso escalar lo reducen.
- **RAM:** menos materialización de arrays/parámetros grandes.
- **Red:** más round-trips con chunking, pero mucho más baratos; compensa por CPU.
- **SQL:** planes más estables; menos presión de compilación.

### F.4 Riesgos funcionales

- El resultado debe ser **idéntico** (mismas asignaciones, mismos días efectivos, mismos reversos).
- No alterar la lógica de reverso (`:96-138`) ni la tolerancia `0.00005`.
- Mantener el `DISTINCT`/agrupación y el orden si algún consumidor lo asume.

### F.5 Pruebas de equivalencia

1. Mismos resultados para 1, 100, 500 y 1.000 IDs.
2. Empleado con movimientos revertidos total/parcial: mismos días efectivos.
3. Comparar `VacationEffectiveAssignmentRow` antes/después (incluye `IdentidadCompleta`).
4. Medir CPU/lecturas del plan con arrays de distinto tamaño.

### F.6 Rollback

- Flag `Vacations:EffectiveAssignments:ChunkSize` (0 = sin chunking).
- Revertir el commit; sin DDL.

---

## 8. Consultas de producción necesarias (antes de implementar)

Todas están en `09-verificacion-query-store-fase2.sql` (solo lectura):

1. **Texto y plan real** de cada `query_id` (`sys.query_store_query_text`, `sys.query_store_plan`).
   Confirma la correspondencia inferida, especialmente 6064/5890.
2. **Estadísticas por intervalo** (`sys.query_store_runtime_stats`): ejecuciones, CPU, lecturas,
   duración, filas, memoria concedida.
3. **Esperas** (`sys.query_store_wait_stats`) y planes con advertencias.
4. **Parámetros/cardinalidad:** número de IDs por ejecución (App Insights o muestreo de parámetros en
   logs de EF), para dimensionar el chunking.
5. **Índices reales y uso** (`sys.indexes`, `sys.index_columns`, `sys.dm_db_index_usage_stats`) de
   `Empleados`, `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_LedgerFinal`,
   `EmpleadoPeriodos`, `Indicadores_Snapshot_Mensual`.
6. **Volumen**: `COUNT(*)` de `Vacaciones_Definitions`, empleados activos, movimientos, asignaciones.
7. **Distribución de revisión/confianza**: cuántos empleados tienen `ReviewState='Revision'` o
   `Confianza='Baja'` (para estimar el beneficio del batch).
8. **Frecuencia real** de llamadas a `RefrescarSnapshotAsync` (logs `refresh_snapshot_ms`,
   `PlanificacionColaborador` stage timings) y de `GetBalancesAsync` por pantalla.

> Sin estos datos, las estimaciones de ahorro son **hipótesis**. La aceptación de cada cambio se fija
> contra Query Store en la misma ventana de carga.

---

## 9. Matriz de impacto consolidada

| Caso | CPU | RAM | Red | SQL | Riesgo funcional | Prioridad |
|---|---|---|---|---|---|---|
| A. Fan-out snapshots | Alto | Alto | Alto | Alto | Medio (reglas de meses/cierre) | **P1-b** |
| B. FIFO/revisión por empleado | Alto | Alto | Alto | Alto | Medio (autorización operativa) | **P1-a / P2-a** |
| C. CTE jerarquía | Medio | Bajo | Bajo | Medio | Medio (alcance/autorización) | **P2-b** |
| D. Caché definiciones | Bajo | Muy bajo | Medio | Medio | Bajo (invalidación) | **P1-c** |
| E. Update no-op | Bajo | Ninguno | Bajo | Bajo | Medio (semántica) | **P3-a** |
| F. OPENJSON | Alto (unitario) | Medio | Medio | Medio | Bajo | **P3-b** |

---

## 10. Qué NO se propone

- No desactivar jobs, cron ni integraciones para “ahorrar”.
- No tocar `Always On`, scheduler, claim de `LastFiredAt`, recuperación ni idempotencia.
- No retirar índices únicos/filtrados del ledger ni relajar `EnsureCanWriteAsync`.
- No cambiar `Log_Impersonation` ni la suplantación read-only.
- No crear índices ni columnas calculadas sin autorización y migración revisada.
- No modificar el significado de cierre mensual, auditoría o evidencia.

---

## 11. Registro de implementación (plantilla por cambio)

| Campo | Contenido a completar |
|---|---|
| Hallazgo / prioridad | (p. ej. B / P1-a) |
| QueryID y baseline | ejecuciones, CPU, lecturas, duración (7 días) |
| Archivo:método:línea | |
| Cadena de llamadas | |
| Motivo histórico | |
| Causa demostrada / hipótesis | |
| Alternativa | |
| Consultas adicionales ejecutadas | (salida de `09`) |
| Impacto medido | CPU / RAM / red / SQL |
| Riesgo funcional | |
| Pruebas de equivalencia | |
| Rollback | |
| Responsable y ventana | |
| Resultado | aceptado / rechazado (medir igual ventana) |

---

## 12. Fichas de caso con los campos exigidos

### Caso A — Fan-out del refresco de snapshots

- **Archivo/método/línea:** `VacationTeamService.RefrescarSnapshotAsync` (`:2048-2097`); `IndicatorSnapshotService.RecalcularEmpleadoAsync` (`:184-287`) y consultas `:203-208, :216-218, :221-224, :226-229, :234-236`.
- **Cadena:** `PlanificacionColaborador.razor:1553-1554` → `RefreshIndicatorSnapshotsAsync:2040` → `RefrescarSnapshotAsync:2048` → `foreach month:2083` → `RecalcularEmpleadoAsync:184`.
- **Motivo histórico:** refrescar el indicador del colaborador tras guardar/editar/cancelar un plan; incluir meses de vencimiento porque el mismo plan cambia el `Necesario` (`:2060-2062`); diferir para no bloquear (`deferIndicatorSnapshots`).
- **Causa:** **comprobada**: recalcula todos los `MaxUseDate` (no solo los afectados) y repite toda la cadena ledger/reservas/FIFO por mes; además consulta el snapshot cerrado **después** de cargar datos.
- **Consultas actuales [ESTIMADO]:** 22.956 `RecalcularEmpleadoAsync`; ~20-30 sentencias por llamada; ~150–300 por guardado de plan; 10.296 updates.
- **Alternativa:** salida temprana de mes cerrado antes de cargar datos; acotar meses al delta real; deduplicar; recalcular en lote con un contexto por empleado; reutilizar el contexto de la operación; coalescer refrescos.
- **Consultas adicionales:** `09` §1-§5, §7d (vencimientos por empleado), y logs `refresh_snapshot_ms`/stages de `PlanificacionColaborador`.
- **Impacto:** CPU, RAM, red y SQL altos (proporcional a ejecuciones).
- **Riesgos:** no alterar valores, cierre mensual, `Cerrado`/`FechaCierre` ni bloqueados.
- **Pruebas:** snapshots campo a campo para todos los meses, casos de vencimiento cruzado, mes cerrado, ráfaga de guardados, empleado bloqueado.
- **Rollback:** flag `IndicatorSnapshots:ModoRecalculo=Individual|Lote`; conservar método individual; sin DDL.

### Caso B — FIFO/ledger por empleado y revisión por solicitud

- **Archivo/método/línea:** `VacationFifoProposalService.ProposeCoreAsync` (`:54-270`; revisión por solicitud `:128-139`); `VacationOpeningReviewPolicy.HasPendingReviewAsync` (`:81-95`); `VacationReservationBuilder.BuildAsync` (`:88-106`).
- **Cadena:** `GetBalancesAsync:262` → `ComputeBalancesAsync:279` → `LoadPlanningLedgerAsync:57` → `OfficialV2PlanningLedgerReader.LoadAsync:15` → `ReservationBuilder.BuildAsync:15` → `ProposeCoreAsync:95-97`.
- **Motivo histórico:** `ProposeCoreAsync` es la única resolución FIFO de bolsa/período (comentario `:52-53`); la revisión se acota al período para no congelar todo el empleado (`:99-114`).
- **Causa:** **comprobada**: `HasPendingReviewAsync` se ejecuta una vez por solicitud dentro del `foreach`; cada carga de saldos/snapshot reconstruye la propuesta por empleado.
- **Consultas actuales [ESTIMADO]:** ~29.172 propuestas; ~34.149 revisiones; ~28.083 lecturas de bloqueo; ~18.830 goces; ~2.500+ sentencias por carga de 500 empleados.
- **Alternativa:** revisión por lote (`GetBlockedEmployeeIdsAsync` ya existe); `ProposeCoreBatchAsync`; contexto de cálculo por operación; reutilizar empleados/períodos ya cargados.
- **Consultas adicionales:** `09` §2-§5 (texto/plan de 6065/5891 y 6064/5890), §7b (empleados en revisión/baja), §7c (solicitudes/movimientos por empleado).
- **Impacto:** CPU, RAM, red y SQL altos.
- **Riesgos:** preservar exclusión de revisión heredada, alcance período/vínculo, orden FIFO, reservas e idempotencia.
- **Pruebas:** mismos casos/asignaciones; revisión acotada por período; lote 1/50/500; comparar asignaciones y reservas.
- **Rollback:** flag `Vacations:Fifo:Modo=Individual|Lote`; fallback a `ProposeCoreAsync`; sin DDL.

### Caso C — Jerarquía recursiva (872)

- **Archivo/método/línea:** `TeamHierarchy.GetEmployeeIdsAsync` (`:22-34`); `VacationTeamService.GetTeamEmployeeIdsAsync` (`:3193-3196`); índices `EmployeeConfiguration.cs:72-73` y migración `61:40`.
- **Cadena:** chequeos de alcance en `VacationTeamService` (`:492, 509, 783, 821, 992, 1382, 1547, 1629, 1983, 2155, 2212, 2250, 3159`) e indicadores (`IndicatorSnapshotService.cs:421, 615`).
- **Motivo histórico:** CTE único para que matriz, indicadores y auditoría resuelvan el mismo equipo; `COALESCE` honra `BossIDMap` sobre `BossID`.
- **Causa:** **comprobada**: `COALESCE` no es sargable, el índice no cubre `BossID/Status/CompanyID`, y los chequeos de alcance no usan la caché de 20 s.
- **Consultas actuales:** 335 ejecuciones, 932.260 lecturas (~2.783/ejeción).
- **Alternativa:** CTE sargable con `BossIDMap = @id OR (BossIDMap IS NULL AND BossID = @id)`; opcional columna calculada persistida `COALESCE(BossIDMap,BossID)` + índice; cachear IDs por jefe/operación.
- **Consultas adicionales:** `09` §6a/§6b (índices reales/uso), §2 (plan 872).
- **Impacto:** CPU/latencia medios; índice con bajo coste de escritura.
- **Riesgos:** autorización/alcance exactos; ciclos, inactivos, otra empresa, auto-referencia; invalidación de caché.
- **Pruebas:** comparar conjuntos de IDs en todos los casos; matriz de autorización; lecturas antes/después.
- **Rollback:** revertir SQL; `DROP INDEX/COLUMN` si se autoriza; desactivar caché por config.

### Caso D — Caché de definiciones (1733)

- **Archivo/método/línea:** `IndicatorSnapshotService.cs:216-218` (dominante), `:68-70`; `VacationTeamService.cs:303`; escritura `VacationSyncService.UpsertDefinitionsAsync:1527-1558` (SaveChanges `:1555`).
- **Cadena:** `RecalcularEmpleadoAsync` → `db.VacationDefinitions.ToDictionaryAsync`.
- **Motivo histórico:** reflejar cambios de Buk sin reiniciar; catálogo pequeño.
- **Causa:** **comprobada**: no hay caché; 7 filas leídas 23.526 veces.
- **Consultas actuales:** 23.526 (≈22.956 recálculos + captura diaria/saldos).
- **Alternativa:** `IVacationDefinitionCache` con `IMemoryCache` + TTL + invalidación en `UpsertDefinitionsAsync`; inyectar en rutas calientes.
- **Consultas adicionales:** `09` §7a (conteo/`LastSyncAt`), §2 (1733).
- **Impacto:** CPU bajo unitario, alto por frecuencia; RAM despreciable; menos round-trips.
- **Riesgos:** obsolescencia si falla invalidación; invalidar tras sync; TTL corto; multi-instancia.
- **Pruebas:** diccionario idéntico; invalidación tras upsert; concurrencia; snapshot idéntico.
- **Rollback:** `Vacations:DefinitionsCache:Enabled=false`; sin DDL.

### Caso E — Escrituras de solo `ActualizadoEn` (3395)

- **Archivo/método/línea:** `IndicatorSnapshotService.cs:401` (`ActualizadoEn`), `:278-285` (`SaveChangesAsync`), `:167-179` (lote).
- **Cadena:** `RecalcularEmpleadoAsync` → `AplicarEntrada` → `SaveChanges`.
- **Motivo histórico:** registrar la última vez que se calculó la foto.
- **Causa:** **comprobada**: se asigna siempre y EF persiste el cambio aunque los demás campos no cambien.
- **Consultas actuales:** 10.296 updates (subconjunto de 22.956 recálculos).
- **Alternativa:** (1) reducir recálculos (Caso A); (2) comparar campos y no escribir si no cambian (requiere aprobación semántica); (3) columna `UltimaEvaluacionEn` separada (requiere DDL).
- **Consultas adicionales:** `09` §2 (3395), §7a.
- **Impacto:** menos escrituras/log/bloqueo; sin impacto en lecturas.
- **Riesgos:** interpretación de `ActualizadoEn`; no suprimir en Cierre/Recalculo; no perder cambios reales.
- **Pruebas:** valores idénticos; cambio real actualiza; sin cambio no escribe (según opción); cerrado intacto.
- **Rollback:** flag `IndicatorSnapshots:EscribirSoloCambios=false`; revertir Caso A.

### Caso F — OPENJSON (6623/6290)

- **Archivo/método/línea:** `VacationEffectiveAssignments.LoadAsync` (`:57-80`); reversos `:85-95`.
- **Cadena:** `VacationQueueService.GetQueueAsync:94-95` (≤500 IDs); `VacationFractionationService:111-112`; `OfficialV2PlanningLedgerReader:29-30`; `VacationReservationBuilder:80-81`.
- **Motivo histórico:** evitar N+1 al cargar asignaciones de varios empleados; EF traduce `Contains` a `OPENJSON`.
- **Causa:** **comprobada (forma)**: `ids.Contains(assignment.Movement.EmployeeId)` con arrays grandes; coste de parseo/compilación y join; 162 lecturas en 27 ejecuciones.
- **Consultas actuales:** 27 ejecuciones, 5.157,33 ms CPU (~191 ms/ejeción).
- **Alternativa:** chunking 100–200; cargar movimientos y luego asignaciones por `MovementId IN`; caso escalar sin OPENJSON; reutilizar asignaciones ya cargadas; validar índices.
- **Consultas adicionales:** `09` §2 (planes 6623/6290), §4 (variabilidad por plan), §6a/§6b, §7a.
- **Impacto:** CPU alto unitario; RAM/media; red/media; SQL/planes estables.
- **Riesgos:** mismos días efectivos/reversos; tolerancia `0.00005`; orden/agrupación.
- **Pruebas:** 1/100/500/1.000 IDs; reversos total/parcial; comparación de filas; CPU/lecturas.
- **Rollback:** `Vacations:EffectiveAssignments:ChunkSize` (0 = sin chunking); sin DDL.
