# 01 · Matriz de componentes, consumidores y brechas

> Inventario de solo lectura sobre la rama `feat/ledger-vacacional-v2`
> (`main` = `290a390`). Referencias en formato `archivo:línea`. No se modificó código.

## 1. Dominio y esquema actual

### 1.1 Entidades del dominio vacacional

| Concepto | Entidad | Tabla física | Identidad | Notas clave |
|---|---|---|---|---|
| Asiento | `VacationMovement` | `Vacaciones_Movimientos` | `MovimientoID` | Diario con `EmployeeID`, `TipoMovimiento`, `Bolsa`, `Periodo` (texto), `Dias` con signo, `Estado`, `ReferenciaTipo/ID`, `EsAcumulada`, `MovimientoAnteriorID`. **Sin FK a vínculo, sin `PostingKey`, sin `ReversalOfMovementId`.** `src/Ibr.Domain/Entities/VacationMovement.cs:7-57` |
| Distribución de goce | `VacationRequestAssignment` | `Solicitud_Asignaciones` | `AsignacionID` | Detalle por `VacationID`/`MovimientoID`/`Bolsa`/`Periodo`/`Dias`; único `(VacationID,MovimientoID,Bolsa,Periodo)`. `VacationRequestAssignment.cs:8-25` |
| Período vacacional | `VacationPeriod` | `Vacaciones_Periodos` | `PeriodID` | Fechas, `EarnedDays`, `IsProportional`, `ExpirationDate`, `TipoBolsa`, `Origen`. **Sin vínculo.** Config marca índice no único por doble fila Buk. `VacationPeriod.cs:3-24`, `VacationPeriodConfiguration.cs:13-16` |
| Vínculo cerrado | `EmployeePeriod` | `EmpleadoPeriodos` | `PeriodoID` | Tiene `VinculoLaboralId` (`BUK:{EmployeeID}:{FechaIngreso}`) **pero ningún código lo escribe**; solo se insertan períodos cerrados en `BukSyncService.cs:676-690`. `EmployeePeriod.cs:22-23` |
| Persona | `Employee` | `Empleados` | `EmployeeID` | Vínculo vigente = `HireDate` + `FechaCese = NULL`; saldos Buk en `SaldoActualBuk`/`SaldoLegalesBuk`/`SaldosBukSyncAt` (comparador). `Employee.cs:16,40-45` |
| Solicitud | `VacationRequest` | `Solicitudes_Vacaciones` | `VacationID` | Réplica Buk: `Status`, rango, `CalendarDays`, `WorkingDays`, `EstadoMapeo`, `ApprovedAt`. `VacationRequest.cs:3-25` |
| Acuerdo | `ConvenioAcumulacion` | `Convenios_Acumulacion` | `Id` | Documento + período de origen + días; EF no mapea `MovimientoID` ni `NumeroDocumentoLegal` presentes en BD. `ConvenioAcumulacion.cs:3-16` |
| Cierre | `VacationClosure` | `Vacaciones_Cierres` | `CierreID` | Snapshot con `EmpleadoPeriodoID`; sin productor vigente. `VacationClosure.cs:7-31` |
| Proyección C4 | `VacationLedgerFinal` | `Vacaciones_LedgerFinal` | `LedgerID` | Fotografía versionada (`EsVigente`, `LoteOrigen`) con 8 columnas de días; único filtrado `(EmployeeID,Periodo,Tipo) WHERE EsVigente=1`. `VacationLedgerFinal.cs:10-42` |
| Evidencia Buk | `VacationApiBuk` | `Vacaciones_ApiBuk` | `ApiPeriodoID` | Espejo de períodos Buk. `VacationApiBuk.cs:7-30` |
| Conciliación | `VacationConciliacion` | `Vacaciones_Conciliacion` | `ConciliacionID` | Evidencia de descuadres. `VacationConciliacion.cs:7-32` |
| Evidencia importada | `VacationReporteExcel` | `Vacaciones_ReporteExcel` | `ReporteID` | Espejo crudo del Excel C1. `VacationReporteExcel.cs:8-53` |

No existe entidad ni tabla `Vacaciones_Acumuladas`: el término aparece como columna, tipo de bolsa
y nombre de archivo, no como fuente.

### 1.2 Hallazgos de esquema que condicionan la fase

- **`Vacaciones_Periodos` no tiene `CREATE` vivo en `db/migrations/`**: el script
  `19_2026-11-18_reset_4capas_schema.sql:43-44` la elimina y ningún script posterior la recrea,
  aunque entidad/config/DbSet y `VacationPeriodResolver`/`VacationFifoEngine` la asumen. Requiere
  verificación física antes de cualquier uso (ver riesgo R-01).
- **`EmpleadoPeriodos.VinculoLaboralId` llega en el script 70**, marcado "NO ejecutar todavía".
  Si 70 no está aplicado, el campo ni existe físicamente.
- **El diario no distingue dos vínculos con el mismo `EmployeeID`** (reingreso). Es la brecha
  canónica central de la especificación (§1, §4 de la especificación).
- Columnas en BD no mapeadas por EF: `Empleados.BukEmployeeID/SourceHash/LastChangedAt`,
  `Convenios_Acumulacion.MovimientoID/NumeroDocumentoLegal`.

## 2. Servicios actuales

| Componente | Rol | Estado frente a la especificación |
|---|---|---|
| `VacationMovementService` | Único escritor estructural del diario (devengo, goce, traspaso, vencimiento, compensación, ajuste, apertura, reasignación). `VacationMovementService.cs:47-762` | Idempotencia por índice de referencia (no `PostingKey`); anulación = exclusión; apertura por empleado; compensación sin período. **Evolucionar.** |
| `VacationLedgerProjector` | Proyección pura del diario a columnas C4. `VacationLedgerProjector.cs:35-332` | Ignora movimientos `Truncas`; `Ajuste` negativo se proyecta como positivo; sin reservas/suspense. **Corregir y extender.** |
| `VacationBagFifo` (+`VacationBagPool`) | FIFO de 4 bolsas sobre C4 (Vencida→Acumulada→Disponible→Adelantada). `VacationBagFifo.cs:58-171` | Opera sobre C4, no sobre el diario; tercera implementación FIFO. **Reutilizar solo como adaptador de proyección.** |
| `VacationFifoEngine` | FIFO de cálculo sobre `VacationPeriod`+`VacationRequest` (dos modos). `VacationFifoEngine.cs:25-297` | No es diario; aprobaciones futuras consumen ya. **Reutilizar/adaptar.** |
| `VacationFifoProposalService` | Propuesta FIFO read-only sobre movimientos. `VacationFifoProposalService.cs:27-199` | Orden configurable, no estrictamente legal; adelanto roto (`SuggestsAdelanto(null)`). **Reutilizar como base.** |
| `VacationPeriodResolver` | Resuelve aniversarios y etiqueta `YYYY-(YYYY+1)`. `VacationPeriodResolver.cs:16-64` | Sin identidad de vínculo; ancla en `EmployeePeriod` abierto o `HireDate`. **Extender con vínculo.** |
| `VacationPeriodRollover` | Cierre de aniversario: convierte Truncas→Devengo y muta movimientos/C4 en sitio. `VacationPeriodRollover.cs:22-215` | Viola append-only; depende de C4. **Reescribir el cierre como asientos pareados.** |
| `VacationLedgerConsolidatorService` | Construye C4 desde C1/API/C2; auditorías. `VacationLedgerConsolidatorService.cs:21-870` | Escritor C4 destructivo (delete+insert). **Degradar a herramienta de migración/rollback.** |
| `VacationHistoryService` | Superpone movimientos sobre C4. `VacationHistoryService.cs:22-156` | Escribe C4 como autoridad. **Reorientar a proyección.** |
| `VacationLedgerReferenceService` | Lee C4 vigente para pestaña "Situación Actual". `VacationLedgerReferenceService.cs:14-45` | Solo lectura; puede quedar como histórico. |
| `VacationConciliationService` | Conciliación plan/solicitud (no contable). `VacationConciliationService.cs:30-199` | No concilia diario vs C4. Guard opcional. **Complementar, no confundir.** |

## 3. Consumidores de `Vacaciones_LedgerFinal` (C4)

C4 es hoy **autoridad de saldo**, no solo vista. Consumidores por categoría:

### 3.1 Escritores

| Escritor | Ubicación | Efecto |
|---|---|---|
| Sync Buk | `VacationSyncService.cs:97-98, 676-760` | Crea/actualiza filas C4 y dispara rollover. |
| Rollover | `VacationPeriodRollover.cs:46-208` | Muta C4 + movimientos. |
| Consolidación | `VacationLedgerConsolidatorService.cs:58, 726-857` | Delete+insert C4 por lote. |
| Superposición | `VacationHistoryService.cs:75-138` | Upsert y retiro lógico de C4. |
| Remuneraciones | `RemuneracionesService.cs:382-448` | Convenios/compras escriben C4. |
| Workbench | `RemuneracionesWorkbenchService.cs:367-439` | Edición celda a celda de C4. |

### 3.2 Lectores

| Lector | Ubicación | Riesgo si C4 deja de ser autoridad |
|---|---|---|
| `VacationTeamService.ComputeBalancesAsync` / `ComputeBalanceFromLedger` | `VacationTeamService.cs:236-303, 2459-2579` | **Alto**: alimenta dashboard, matriz, excepciones, API saldos; varios puntos **no filtran `EsVigente`**. |
| `VacationTeamService.GetMatrizAsync` | `VacationTeamService.cs:1556-1790` | **Alto**: `DaysPending`, vencidos, `LimitExpiration`, cobertura para `MotorRitmoForma`. |
| `VacationPlanningDataSource` | `VacationPlanningDataSource.cs:39-160` | **Medio (seam natural)**: adapta C4 a `AvailabilityBucketsInput`. |
| `VacationPlanReconciler` | `VacationPlanReconciler.cs:278-304` | **Alto**: reescribe `DesgloseBolsas` desde C4. |
| `PlanificacionEnvioService` | `PlanificacionEnvioService.cs:399-440` | **Medio**: ventanas de período en correos/Excel. |
| `IndicatorSnapshotService` | `IndicatorSnapshotService.cs:62-95, 205-208, 728-861` | **Alto**: indicadores/alertas desde C4. |
| `RemuneracionesWorkbenchService` | `RemuneracionesWorkbenchService.cs:79, 100-147, 173-199` | **Alto**: lectura y edición directa. |
| `VacationQueueService` | `VacationQueueService.cs:108-159` | **Medio**: compara proyección con C4. |
| `VacationLedgerReferenceService` | `VacationLedgerReferenceService.cs:27-43` | Bajo: referencia histórica. |
| API/UI | `VacationTeamController.cs:27-73`, `PlanificacionController.cs:19-25`, `RemuneracionesController.cs:33-92,156-163`; `VacationBalances.razor`, `PlanningCenterPresenter.cs`, `CollaboratorDetailDialog.razor`, `VacationDashboard.razor`, `VacationExceptions.razor`, `VacacionesLedgerPanel.razor`, `RemuneracionesSaldos.razor` | **Alto/Medio** por herencia de los servicios anteriores. |

## 4. Integración con `MotorRitmoForma`

- El motor (`PlanningTwoAxis.cs:5-515`) es **puro**: no accede a BD ni a reloj. Recibe
  `EntradaRitmo`/`EntradaSimulacion` y devuelve `ResultadoRitmo`/`ImpactoPlan`. **Congelado.**
- La fachada `MpavVacationPlanningFacade` (`MpavVacationPlanningFacade.cs:34-180`) consume
  `IVacationPlanningDataSource` y no toca C4 directamente.
- `VacationPlanningDataSource` (`VacationPlanningDataSource.cs:52-160`) es el **seam limpio**:
  lee C4 vigente, clasifica a `AvailabilityBucketsInput` y arma `RitmoInput`.
- **Pero el seam no es suficiente**: `PlanningCenterPresenter` combina la fachada con
  `IVacationTeamService` (`GetPlanContextAsync`, `GetMatrizAsync`, `GetBalancesAsync`) que leen
  C4. Cambiar solo el datasource produciría dos saldos distintos en la misma pantalla.
- `VacationTeamService` es también autoridad de escritura del plan:
  `SimularPlanAsync` (`:1059-1107`), `DesgloseBolsasAsync` (`:1232-1243`), `PlanificarAsync`
  (`:722-830`) y `VacationPlanReconciler` leen C4 directamente.
- `VacationRitmoSnapshotLoader` (`:46`) calcula `SBruto` desde `PlanningCoveredDays +
  PendingPlanningDays` de la matriz; si cambia la cobertura, cambia la salida del motor.

**Conclusión de integración:** el cutover debe mover conjuntamente
`IVacationPlanningDataSource` **y** las lecturas de saldo/matriz/cobertura de
`VacationTeamService`, con pruebas de caracterización que demuestren salidas idénticas del motor
para insumos idénticos.

## 5. Brechas entre implementación y especificación

| Requisito de la especificación | Estado actual | Brecha concreta |
|---|---|---|
| `PostingKey` única por hecho (§8) | Índice de referencia filtrado; no cubre `ReferenciaID = NULL` | Añadir `PostingKey` + índice único / tabla de comandos. |
| Reverso = contrapartida contabilizada (§3,§9) | `AnularAsync` marca `Anulado` y la proyección excluye | Implementar `ReversalOfMovementId`; original permanece contabilizado. |
| Vínculo en cada movimiento (§1,§4,§9) | Solo `EmployeeID`; `Periodo` es texto | Añadir FK/identificador canónico de vínculo y `EarningPeriodId`. |
| Evidencia de fuente (§2,§12) | Solo `ReferenciaTipo/ID` libre | `SourceSystem`, `SourceRecordKey`, `OpeningRunId`, `SourceHash`. |
| Reservas separadas de saldo pendiente (§3,§5) | Aprobaciones futuras consumen ya | Modelo/proyección de reservas y `SaldoDisponible`. |
| Suspense para compensación sin período (§3,§6) | Compensación nula cae en `Legales` | Cuenta de suspense explícita y `SaldoEnSuspense`. |
| Truncas como derecho propio (§3,§4) | Proyector ignora tipo `Truncas` | Proyectar Truncas y regla de cierre `T/P/C` con `EarningPeriodId`. |
| Ajuste con signo (§3) | `Ajuste` negativo se proyecta positivo (`VacationLedgerProjector.cs:210-223`) | Corregir signo y prueba. |
| Apertura inmutable por corrida (§4,§12) | Apertura por empleado, sin cabecera/hash | `Vacaciones_Aperturas` + detalle de evidencia. |
| Una sola FIFO por vínculo (§5,§11) | Tres implementaciones | Unificar sobre el diario. |
| Journal append-only (§3,§8) | Rollover muta en sitio | Convertir a parejas de asientos. |
| C4 como histórico/rollback (§11) | C4 es autoridad | Cutover por feature flag y adaptador de lectura. |
| Concurrencia serializable (§8) | Transacciones por defecto | Bloqueo por vínculo/período al asignar FIFO. |
| Auditoría de toda mutación (§8) | `MarcarAcumuladaAsync` no audita | Persistir auditoría de negocio. |

## 6. Matriz de decisión por componente

| Componente | Decisión | Motivo |
|---|---|---|
| `Vacaciones_Movimientos` / `VacationMovement` | **Reutilizar y ampliar** | Ya es el diario; solo faltan dimensiones. |
| `VacationMovementService` | **Evolucionar** | Reforzar vínculo, `PostingKey`, reversos, compensación periodizada. |
| `Solicitud_Asignaciones` | **Reutilizar** | Desglose no contable correcto. |
| `VacationLedgerProjector` | **Reutilizar y corregir** | Única proyección; corregir truncas/ajuste y añadir reservas/suspense. |
| `VacationBagFifo` / `VacationFifoEngine` / `VacationFifoProposalService` | **Consolidar en una FIFO operativa** | Evitar tres órdenes distintos. |
| `VacationPeriodResolver` | **Extender** | Añadir identidad de vínculo. |
| `VacationPeriodRollover` | **Reescribir cierre** | Append-only con `EarningPeriodId`. |
| `Vacaciones_Periodos` / `VacationPeriod` | **Reutilizar tras verificar existencia física** | Base de períodos; riesgo R-01. |
| `EmpleadoPeriodos` / `EmployeePeriod` | **Canonicalizar vínculo** | Poblar `VinculoLaboralId` y modelar vínculo vigente. |
| `Solicitudes_Vacaciones` | **Mantener como réplica** | Evidencia Buk, no asiento. |
| `Convenios_Acumulacion` | **Reutilizar como metadato** | No crea derechos por sí mismo. |
| `VacationClosure` | **Reutilizar como snapshot** | Validación contra libro, no nueva base. |
| `Vacaciones_LedgerFinal` | **Histórico/rollback** | Deja de ser autoridad tras cutover. |
| `VacationSyncService` / `BukJobs` | **Mantener sync; añadir consumidor idempotente** | No acoplar saldo Buk como fuente. |
| `MotorRitmoForma` / `VacationTeamService` | **Mantener reglas; cambiar solo fuente** | Congelado funcionalmente. |
| `MPAV_*` persistido | **No conectar** | Fuera de alcance. |
