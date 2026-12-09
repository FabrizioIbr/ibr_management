# 03 · Riesgos técnicos y dependencias

> Riesgos detectados en la Fase 1, con impacto, probabilidad y mitigación propuesta. Ninguno se
> mitiga todavía con código en esta fase.

## 1. Riesgos contables

| ID | Riesgo | Evidencia | Impacto | Mitigación propuesta |
|---|---|---|---|---|
| R-C01 | **Duplicidad de derecho** por truncas + devengo anual | Proyector ignora `Truncas`; rollover convierte y C4 conserva `TruncatedDays` | Alto | `EarningPeriodId` + regla `T/P/C` de ADR-08; proyección única. |
| R-C02 | **Doble consumo** por sync repetido o goce + Macro + Buk | Idempotencia solo por índice de referencia; no cubre `ReferenciaID NULL` | Alto | `PostingKey` por hecho; upsert de solicitudes sin recontabilizar. |
| R-C03 | **Reverso que descuadra** por excluir original y crear contrapartida a la vez | `AnularAsync` excluye; no hay `ReversalOfMovementId` | Alto | Reverso único (ADR-03); invariante "original + contrapartida = 0". |
| R-C04 | **Compensación no periodizada** altera saldo de períodos | Compensación nula cae en `Legales` (`VacationMovementService.cs:249-265`) | Alto | Suspense explícito (ADR-07); no FIFO. |
| R-C05 | **Reserva contada como goce** (aprobación futura consume ya) | `VacationFifoEngine.cs:392-394`; `VacationFifoProposalService.cs:55-64` | Alto | Proyección de reservas (ADR-06); posteo por fecha efectiva. |
| R-C06 | **Apertura no reproducible** | Apertura por empleado, sin hash/cabecera (`VacationMovementService.cs:730-737`) | Alto | Cabecera inmutable y hash de inputs (ADR-05). |
| R-C07 | **Ajuste negativo proyectado positivo** | `VacationLedgerProjector.cs:210-223` usa `Math.Abs` | Medio | Corregir signo y prueba de propiedad. |
| R-C08 | **Doble conteo por vínculo** en reingresos | Diario solo con `EmployeeID` | Alto | Identidad de vínculo (ADR-02); bloquear publicación sin vínculo. |
| R-C09 | **Cuenta negativa silenciada** | Sin invariante de negativo; el disponible global no bloquea | Medio | Invariante global y alerta; no compensar con otro vínculo. |
| R-C10 | **Traspaso/vencimiento no atómico** en algún camino | Parejas escritas en un `SaveChanges`, pero rollover muta en sitio | Medio | Parejas atómicas y neto cero (ADR-03/ADR-08). |

## 2. Riesgos de datos y esquema

| ID | Riesgo | Evidencia | Mitigación |
|---|---|---|---|
| R-D01 | **`Vacaciones_Periodos` modelada pero sin `CREATE` vivo** | Eliminada en `19_...sql:43-44`, no recreada; entidad/config/DbSet activos | Verificación física read-only antes de usarla; no asumir migraciones aplicadas. |
| R-D02 | **`VinculoLaboralId` llega en script 70 "no ejecutar"** | `db/migrations/70_...sql:359-365` | Confirmar estado físico; backfill aprobado en Fase 2. |
| R-D03 | **Columnas BD no mapeadas** (`Convenios_Acumulacion.MovimientoID`, `Empleados.BukEmployeeID`, etc.) | Configuraciones EF | Mapear en fase de esquema, sin renombrar objetos españoles. |
| R-D04 | **Versionado C4 frágil**: lectores sin filtro `EsVigente` | `VacationTeamService.cs:282-285,1234,1919,1976,2118`; `VacationPlanReconciler.cs:278`; `RemuneracionesWorkbenchService.cs:100` | Alinear lectores y, tras cutover, no usar C4 como autoridad. |
| R-D05 | **Consolidación destructiva** (delete+insert C4) | `VacationLedgerConsolidatorService.cs:83-89,851-857` | Degradar a herramienta de migración; proteger con permiso/flag. |
| R-D06 | **Paquete de auditoría fuera de Git** | `db/db_queries/` excluido; manifiesto SHA-256 en especificación §12 | Copia inmutable externa verificada por hash antes de congelar. |

## 3. Riesgos de integración y regresión

| ID | Riesgo | Evidencia | Mitigación |
|---|---|---|---|
| R-I01 | **Dos saldos en la misma pantalla** si se cambia solo el datasource | `PlanningCenterPresenter.cs:247-302` combina fachada + `IVacationTeamService` | Cutover conjunto de datasource + saldo/matriz/cobertura (ADR-10). |
| R-I02 | **Cambio de comportamiento de `MotorRitmoForma`** por insumos distintos | `VacationTeamService` define `SBruto`/`UsableNow`/`LimitExpiration` | Pruebas de caracterización con insumos idénticos; no tocar `PlanningTwoAxis.cs`. |
| R-I03 | **Doble conteo plan aprobado vs goce** en snapshot loader | `VacationRitmoSnapshotLoader.cs:46`; `PlanningCoverageReader` | Deduplicar reservas/planes frente al Ledger. |
| R-I04 | **Rollover y sync siguen escribiendo C4** tras cutover | `VacationSyncService.cs:97-98,111`; `VacationPeriodRollover.cs:46-208` | Reorientar a movimientos; pausar escritura C4 autoritativa por flag. |
| R-I05 | **Edición inline de C4** en Remuneraciones | `RemuneracionesWorkbenchService.cs:367-439` | Migrar edición a comandos del Ledger o marcar C4 como histórica. |
| R-I06 | **Convenios/compras solo tocan C4** | `RemuneracionesService.cs:382-448` | Escribir movimientos o puente transaccional. |
| R-I07 | **Indicadores/alertas con fuente vieja** | `IndicatorSnapshotService.cs:62-95` | Cambiar `BuildSlices` a la proyección si negocio lo requiere. |
| R-I08 | **Rollback incompleto** apuntando solo a C4 tras escrituras nuevas | Falta adaptador | No permitir rollback simple; adaptador/proyección compatible (ADR-10). |
| R-I09 | **Conciliación no contable confundida con la contable** | `VacationConciliationService.cs` concilia plan/solicitud | Separar conciliación de invariantes del Ledger. |
| R-I10 | **Guard de escritura ausente en caminos opcionales** | `VacationConciliationService.cs:22` guard nullable | Hacer obligatorio `EnsureCanWriteAsync` en toda mutación. |

## 4. Dependencias

### 4.1 Dependencias internas (reutilización obligatoria)

- `IImpersonationWriteGuard.EnsureCanWriteAsync` en toda escritura; suplantación solo lectura.
- `TimeProvider`/reloj: `clock.PeruToday()` para negocio (`DateOnly`), `clock.UtcStamp()` para
  auditoría. Prohibido `DateTime.Now`.
- Contratos en `src/Ibr.Application/Vacations` (`IVacationMovementService`,
  `IVacationLedgerConsolidator`, `IVacationHistoryService`, `IVacationFifoProposalService`,
  `PlanningDataContracts`).
- `SchemaDataGrid`/`SchemaForm` y Radzen para UI; textos en español.
- Migraciones idempotentes y transaccionales en `db/migrations/`, con autorización explícita.

### 4.2 Dependencias externas / fuera de alcance de esta fase

- SQL Server real para validar esquema e integraciones (la suite usa SQLite en memoria).
- Copia inmutable externa del paquete de auditoría (hash verificado) antes de abrir la Fase 2.
- Aprobación funcional de: corte homogéneo de apertura, política de adelantos, tratamiento de los
  30 casos de baja confianza y reglas de compra/venta/compensación.
- `MotorRitmoForma` y `VacationTeamService`: congelados funcionalmente; solo cambia la fuente.

### 4.3 Dependencias entre fases

```
Fase 1 (este documento)
  └─► Fase 2  vínculo canónico + contratos (requiere autorización de esquema)
        └─► Fase 3  contabilidad pura (proyector, días, reservas, suspense)
              └─► Fase 4  persistencia idempotente (migración aditiva, comandos)
                    └─► Fase 5  Buk como evidencia (consumidor idempotente)
                          └─► Fase 6  aperturas (diagnósticas + homogénea)
                                └─► Fase 7  planificación (solo datasource/proyección)
                                      └─► Fase 8  UI ControlVacaciones/Remuneraciones
                                            └─► Fase 9  sombra y piloto
                                                  └─► Fase 10 rollout y retiro gradual
```

## 5. Guardas de no-regresión

- **No** tocar `VacationSyncService` ni `BukJobs` en esta fase; en fases posteriores, sin cambiar
  el contrato de sync, solo añadir consumidor idempotente.
- **No** modificar `PlanningTwoAxis.cs`, `PlanningCoveragePolicy`, `PlanningDistributionBuilder`
  ni el flujo de envíos/conciliaciones.
- **No** crear otro Ledger, otra FIFO ni otro planificador.
- **No** alterar autorización, políticas ni suplantación.
- **No** ejecutar migraciones ni modificar la BD sin autorización explícita.
- Suite verde (`dotnet build`, `dotnet test`) antes de cerrar cada fase.
