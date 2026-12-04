# 04 · Plan de implementación por fases

> Cada fase se ejecuta en rama separada y con alcance cerrado. No se implementa nada de este
> plan en la Fase 1. Cada tarea debe nombrar archivos existentes a reutilizar, prohibir un
> segundo Ledger/FIFO/planificador, incluir pruebas de su cambio y listar "no tocar".

## Fase 1 · Exploración y ADR (esta entrega)

**Estado:** completada. Solo documentación.

- Entregables: `01-matriz-componentes.md`, `02-adr.md`, `03-riesgos-dependencias.md`,
  `04-plan-implementacion.md`, especificación versionada.
- Verificación: `dotnet build` (0/0) y `dotnet test` (710 pasadas, 6 omitidas, 0 fallos).

## Fase 2 · Modelo de vínculo y contratos

**Objetivo:** identidad canónica de vínculo y DTOs de apertura, sin tocar auth/sync.

Archivos a reutilizar/extender:
- `src/Ibr.Domain/Entities/EmployeePeriod.cs` (poblar `VinculoLaboralId`).
- `src/Ibr.Domain/Entities/VacationMovement.cs`, `VacationPeriod.cs`,
  `VacationRequest.cs`, `VacationRequestAssignment.cs` (dimensión de vínculo).
- `src/Ibr.Infrastructure/Persistence/Configurations/*` para los mapeos.
- `src/Ibr.Application/Vacations/IVacationMovementService.cs` (DTOs de comando).
- `src/Ibr.Application/Ceses/CesesClaves.cs` (reutilizar `VinculoLaboralId`).

Entregables:
- Contrato `VinculoLaboralId` documentado y usado de forma consistente.
- DTOs de apertura/corrida y de movimiento con `PostingKey`/evidencia.
- Pruebas puras de resolución de vínculo (reingreso, mismo Buk ID, sin reingreso comprobado).

**No tocar:** autorización, sync Buk, esquema físico (solo tras autorización separada).

## Fase 3 · Contabilidad pura

**Objetivo:** proyección correcta de saldo, reservas, suspense y truncas, sin EF/UI.

Archivos:
- `src/Ibr.Application/Vacations/VacationLedgerProjector.cs` (corregir `Truncas`, signo de
  `Ajuste`, añadir dimensiones reserva/suspense).
- `src/Ibr.Application/Vacations/VacationBagFifo.cs` (adaptar a proyección).
- `src/Ibr.Application/Vacations/VacationPeriodResolver.cs` (vínculo).
- Nuevos tipos puros en `src/Ibr.Application/Vacations/` (movimiento, saldo, reserva) —
  **sin** duplicar el diario.
- `tests/Ibr.Tests/VacationLedgerProjectorTests.cs`, `VacationLedgerBalanceTests.cs` y nuevas
  pruebas de propiedades.

Entregables:
- Invariantes de §9 de la especificación como pruebas: aritmética por cuenta, total global,
  jerarquía, derecho, goce, compensación, reserva, AC-VN, reverso, publicación reproducible.
- Casos `P=10,C=4,T=30` y `C=13` de la especificación.

**No tocar:** EF, migraciones, UI, motor.

## Fase 4 · Persistencia idempotente

**Objetivo:** comandos de apertura y movimientos con `PostingKey`, reverso, auditoría, guard,
autorización y concurrencia.

Archivos:
- `src/Ibr.Infrastructure/Vacations/VacationMovementService.cs` (evolucionar; sustituir
  anulación por contrapartida; compensación periodizada; cierre idempotente).
- `src/Ibr.Infrastructure/Vacations/VacationPeriodRollover.cs` (reescribir como parejas).
- `src/Ibr.Infrastructure/Persistence/Configurations/VacationMovementConfiguration.cs`.
- `db/migrations/` (una migración **aditiva** idempotente, numerada, con autorización explícita).
- `tests/Ibr.Tests/VacationMovementServiceTests.cs`, `VacationPeriodRolloverTests.cs`,
  `IntegrationSchemaTests.cs`.

Entregables:
- `PostingKey` único, `ReversalOfMovementId`, FK de vínculo, índices por vínculo/período/fecha.
- Transacción serializable/bloqueo lógico por cuenta.
- Toda mutación con `EnsureCanWriteAsync` y política explícita en endpoints.

**No tocar:** sync Buk, políticas, suplantación, producción. Migración requiere aprobación.

## Fase 5 · Buk como evidencia

**Objetivo:** sync de solicitudes sin escribir saldo; consumidor idempotente de goces/reservas
modo dry-run y luego habilitación controlada.

Archivos:
- `src/Ibr.Infrastructure/Buk/VacationSyncService.cs` (dejar de escribir C4 autoritativo).
- `src/Ibr.Infrastructure/Buk/BukJobs.cs` (job separado para consumidor de hechos).
- `src/Ibr.Application/Buk/IVacationSyncService.cs` (contrato).
- `tests/Ibr.Tests/VacationSyncServiceTests.cs`, `BukSyncServiceTests.cs`.

Entregables:
- Upsert por `VacationID` sin recontabilizar.
- Goce posteado por fecha efectiva; futuro como reserva.
- `SaldoActualBuk` solo comparador con corte explícito.

**No tocar:** contrato de sync, comportamiento funcional de planificación.

## Fase 6 · Aperturas

**Objetivo:** registrar Escenario B y variante corroborada como corridas diagnósticas
inmutables; generar apertura homogénea operativa.

Archivos:
- `src/Ibr.Infrastructure/Vacations/VacationMovementService.cs` (`RegistrarAperturaAsync`).
- Nuevo servicio de apertura/corrida (sin duplicar diario) en `src/Ibr.Infrastructure/Vacations/`.
- Contratos en `src/Ibr.Application/Vacations/`.
- `db/migrations/` (cabecera y detalle de apertura, con autorización).
- Pruebas con hashes de inputs y reprocesamiento.

Entregables:
- Escenario B congelado como diagnóstico, no publicable operativamente.
- Apertura homogénea con `EffectiveDate`/`ApprovedAt`/`ObservedAt`.
- 30 casos de baja en cuarentena lógica (`CandidatoNoCertificado`), regla general sin IDs fijos.

**No tocar:** datos de auditoría personales; no subirlos al repo.

## Fase 7 · Planificación

**Objetivo:** cambiar solo la fuente detrás de contratos existentes, sin alterar el motor.

Archivos:
- `src/Ibr.Infrastructure/Vacations/VacationPlanningDataSource.cs` (nueva fuente/proyección).
- `src/Ibr.Infrastructure/Vacations/MpavVacationPlanningFacade.cs` (sin cambio de contrato).
- `src/Ibr.Infrastructure/Vacations/VacationTeamService.cs` (solo lecturas de saldo/matriz/
  cobertura).
- `src/Ibr.Infrastructure/Vacations/VacationPlanReconciler.cs`,
  `PlanificacionEnvioService.cs` (fuente).
- `src/Ibr.Infrastructure/Vacations/VacationRitmoSnapshotLoader.cs` (deduplicación).
- `tests/Ibr.Tests/MotorRitmoFormaTests.cs`, `PlanningDataSourceTests.cs`,
  `VacationPlanDesgloseBolsasTests.cs` (caracterización).

Entregables:
- Pruebas de caracterización: insumos idénticos → salidas del motor idénticas.
- Deduplicación de planes/reservas para no contar doble.
- Feature flag para alternar datasource.

**No tocar:** `PlanningTwoAxis.cs`, `PlanningCoveragePolicy`, `PlanningDistributionBuilder`,
reglas, mínimos, capacidades, validaciones, envíos, conciliaciones.

## Fase 8 · UI ControlVacaciones/Remuneraciones

**Objetivo:** exponer saldo, reservas, suspense, evidencia y calidad; extraer lógica de
componentes grandes.

Archivos:
- `src/Ibr.Web/Components/Portals/ControlVacaciones/VacationBalances.razor` (1205 líneas).
- `src/Ibr.Web/Components/Portals/ControlVacaciones/CollaboratorDetailDialog.razor`.
- `src/Ibr.Web/Components/Portals/Remuneraciones/VacacionesLedgerPanel.razor` (376 líneas).
- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesSaldos.razor`.
- Nuevos servicios/DTOs en Application/Infrastructure; componentes por debajo de 300 líneas,
  Radzen, `SchemaDataGrid`/`SchemaForm`, español.

**No tocar:** reglas de negocio dentro de `.razor`; no crear otra pantalla global.

## Fase 9 · Sombra y piloto

**Objetivo:** lectura paralela sin escritura masiva; comparar invariantes y comportamiento de
una cohorte de confianza alta.

Entregables:
- Reporte por persona/vínculo/período contra C4 y Buk.
- Invariantes globales y por cuenta; revisión de duplicados, huérfanos, negativos, reservas
  conflictivas y los 30 de baja.
- Aprobación explícita antes de habilitar posting.

**No tocar:** saldos operativos durante la sombra.

## Fase 10 · Rollout y retiro gradual

**Objetivo:** activar por cohortes con feature flag; retirar autoridad de C4 tras ventana
acordada y sin borrar tablas históricas.

Entregables:
- Feature flag por cohorte; monitoreo diario inicial.
- Rollback documentado: pausar consumidor/escrituras, drenar checkpoint/outbox, adaptador de
  lectura compatible; nunca apuntar solo a C4 tras escrituras nuevas.
- C4 conservada como histórico/rollback.

**No tocar:** movimientos válidos no se borran ni se revierten como parte del rollback.
