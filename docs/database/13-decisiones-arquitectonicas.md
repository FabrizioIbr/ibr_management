# 13 · Decisiones arquitectónicas y funcionalidades desconectadas

> **Fase 3 y cierre de la auditoría.** Objetivo: decidir qué se mantiene, qué se completa, qué se
> reserva para V2 y qué se retira **antes** de implementar Zoho.
>
> **Solo diagnóstico y decisión.** No se eliminaron tablas, no se ejecutaron migraciones, no se activaron
> schedulers, no se modificó código productivo ni Zoho/CesadoProceso/portales externos, no se tocó el
> remapeo histórico, no hubo commit ni despliegue.

## 0. Corrección de la Fase 2 (transparencia)

La [Fase 2](12-auditoria-utilizacion-efectiva.md) afirmó que `PlanningCenterPresenter` «nunca se inyecta»
y que MPAV estaba «completamente desconectado». **Era incorrecto**: `PlanificacionColaborador.razor:13`
lo inyecta y lo usa en tres puntos (`:1250`, `:1304`, `:1353`). El error se originó en un grep
restringido a `*.cs` que omitió los `.razor`.

Lo que **sí** sigue en pie: `IMpavService` no tiene ningún consumidor de producción y las 4 tablas
`MPAV_*` solo se tocan desde tests. La corrección ya está aplicada en el documento 12 (nota de cabecera,
N1, §3.9, §4.3 y §7.2). Este documento reemplaza aquella conclusión con el análisis correcto.

**Consecuencia de la corrección:** no es un motor muerto, es un motor **a medio conectar**. Eso cambia
radicalmente la recomendación: no se retira, se **reserva**.

---

## 1. MPAV · arquitectura real y decisión

### 1.1 Hay tres cosas distintas llamadas «MPAV»

| Capa | Componentes | ¿En producción? | Qué hace |
|---|---|---|---|
| **A · Motor oficial** | `MotorRitmoForma` (`PlanningTwoAxis.cs`), `PlanningCoveragePolicy`, `PlanningDistributionBuilder`, `VacationTeamService` | **Sí** | Piso mensual, elección, zonas, cobertura, simulación mes a mes, y la **autoridad del servidor** al guardar planes |
| **B · Fachada H5** | `IVacationPlanningFacade` → `MpavVacationPlanningFacade` → `VacationPlanningDataSource` + `MotorRitmoForma` | **Sí**, vía `PlanningCenterPresenter` | Traduce C4/matriz a entradas del motor; expone **disponibilidad** y **postergación** con datos reales |
| **C · Motor persistido** | `IMpavService` → `MpavService` → `MpavPlanner` + `MPAV_Config` / `MpavPeriodos` / `MpavBloques` / `MpavAuditoria` | **No** (0 consumidores) | Planificador de **bloques** con estados de aprobación, centavos y auditoría |

La Fase 2 midió la capa C y concluyó «MPAV desconectado». La capa B **sí está conectada**, y su nombre
(`Mpav…`) es lo que confundió el diagnóstico.

### 1.2 Traza de ejecución real del portal operativo

```
/control-vacaciones/planificacion/{EmployeeId}      PlanificacionColaborador.razor
   │
   ├─ @inject PlanningCenterPresenter Presenter                     (:13)
   │     ├─ LoadAsync(...)                                          (:1250)
   │     │    ├─ IVacationTeamService.GetPlanContextAsync / GetMatrizAsync / GetBalancesAsync
   │     │    └─ IVacationPlanningFacade = MpavVacationPlanningFacade
   │     │         ├─ GetAvailabilityAsync  → VacationPlanningDataSource → Vacaciones_LedgerFinal (C4)
   │     │         │                          + AvailabilityCalculator
   │     │         └─ GetRitmoAsync         → VacationRitmoSnapshotLoader
   │     │                                    → PlanningCoverageReader
   │     │                                    → MotorRitmoForma.Calcular + SimularPlan
   │     ├─ SimularImpactoAsync(start,end)                          (:1304) → facade.SimularRangoAsync
   │     └─ SimularContextoAsync(...)                               (:1353) → facade.SimularContextoAsync
   │
   ├─ PlanningDistributionBuilder.Build(...)                        (:695)
   │     └─ MotorRitmoForma.Calcular / SimularPlan   → sugerencia de reparto mensual
   │
   └─ TeamService.PlanificarAsync(...)                              (:1712)
         └─ VacationTeamService → MotorRitmoForma.SimularPlan  (:1084, :1161, :1178)
            + validación de piso + FIFO + cobertura + persistencia en Planificacion_Vacaciones
```

`VacationBalances.razor` (`/control-vacaciones/planificacion`) usa **solo** `IVacationTeamService`
(matriz/saldos): no toca MPAV en absoluto.

**Respuesta a «qué motor utiliza actualmente la interfaz»:** `MotorRitmoForma`, expuesto por dos vías —
directa (`PlanningDistributionBuilder`, UI) e indirecta (fachada H5 para disponibilidad y ritmo). La
persistencia de planes la hace `VacationTeamService`. **MPAV capa C no participa.**

### 1.3 Qué reglas implementa cada motor

| Regla | `MotorRitmoForma` (A, operativo) | `MpavPlanner` (C, sin uso) |
|---|---|---|
| Granularidad | **Mes** | **Bloque de fechas** |
| Piso / mínimo | `ceil(S / mesesRestantes)` por mes | No aplica: reparte `d` entre bloques |
| Capacidad cómoda | Por nivel: gerencia 7, subgerencia 10, jefatura 15, operativo sin tope (`PlanningTwoAxis.cs:23-30`) | `BloqueA = 7`, `BloqueB = 8` fijos (`MpavModels.cs:55-56`) |
| Zonas / estados | `Obligatoria`, `Libre`, `UltimoMesLibre`, `Reduccion`, `Inviable`, `Cubierto`, `Adelanto`, `Normal`, `Vencimiento` | `TODO_DE_UNA`, `PROGRESIVO`, `SOFT`, `FLEX`, `FRACCIONAMIENTO`, `BLOQUEADO` |
| Urgencia | Implícita en la zona del mes | Explícita por meses a `MaxGoce`: `CRITICA` (≤1), `ALTA` (≤3), `MEDIA` (≤6), `BAJA` (`MpavModels.cs:105-108`) |
| Holgura | `HolguraMeses(...)` por mes | No existe |
| Elección (días opcionales) | `Eleccion(MaxDiasEleccion, SaldoUsable, S, piso)` | No existe como tal |
| Adelanto | Modo `Adelanto` | **Bloqueo**: `ADELANTO_NO_PERMITIDO`, `BLOQUEADO_POR_ADELANTO` (`MpavModels.cs:120-132`) |
| Decimales | Días decimales directamente | Resto en el **primer** bloque, nunca el último (`MpavModels.cs:142-146`) |
| Obligatoriedad | Piso mensual | Los **2 primeros bloques** en fraccionamiento/progresivo (`MpavModels.cs:237-238`) |
| Simulación de impacto | Mes a mes con existentes (`SimularPlan`) | No simula: **genera** un plan de bloques |
| Persistencia | Ninguna (calcula y devuelve) | `MPAV_Periodos` + `MPAV_Bloques` + `MPAV_Auditoria`, transacción serializable |
| Estados de bloque | No aplica | `PLANNED` → `PENDING_APPROVAL` → `APPROVED` → `TAKEN` / `CANCELLED` |
| Autoridad al guardar | `VacationTeamService` (servidor) | `writeGuard` + transacción; **no** escribe `Planificacion_Vacaciones` |

### 1.4 Funcionalidades exclusivas, duplicadas y ausentes

**Exclusivas de MPAV capa C**
1. Segmentación en bloques de 7 + 8 + resto.
2. Máquina de estados de bloque con aprobación.
3. Bloqueo por adelanto con umbrales configurables (`PermiteAdelanto`, `MaxAdelanto`).
4. Clasificación de urgencia por meses restantes.
5. Aritmética en centavos enteros con regla del decimal en el primer bloque.
6. Auditoría `BeforeJSON`/`AfterJSON` por acción sobre el periodo.
7. Parámetros persistidos en tabla (`MPAV_Config`) en lugar de constantes de código.

**Duplicado entre A y C**
1. Umbrales 15 y 10: `MotorRitmoForma.UmbralPisoLibre/UmbralReduccion = 15` frente a
   `MPAV_Config.UmbralLibre = 15` / `UmbralFlex = 10`. **Mismo concepto, distinta semántica** (días
   restantes del mes vs. días totales disponibles) → conectarlos sin unificar sería un riesgo real.
2. Capacidades por nivel (7/10/15) frente a `BloqueA = 7` / `BloqueB = 8`.
3. Meses de urgencia (`MesesUrgAlta = 3`, `MesesUrgMedia = 6`) frente a la presión de vencimiento que el
   motor A ya calcula con `FechaReferencia`/`FechaLimite`.
4. Dos formas de «cuántos días por mes»: piso del motor A frente al reparto de bloques de C.

**Ausente en ambos**
Ninguno de los dos decide **qué bolsa FIFO** consume cada día: eso vive en `VacationFifoEngine` /
`VacationMovementService`. MPAV no reemplaza al FIFO.

### 1.5 ¿Corresponde al simulador de postergación reservado para V2?

**Sí, con evidencia directa.** El planificador tiene una pestaña **oculta** con ese nombre exacto:

```csharp
// PlanificacionTabs.cs:12-15
public const int SimuladorOculto = 4;

/// <summary>El simulador se conserva en el archivo, pero no se muestra hasta nueva decisión funcional.</summary>
public static bool MostrarSimuladorPostergacion => false;
```

Y su contenido es literalmente el simulador de postergación (`PlanificacionColaborador.razor:537-577`):
«Proyección mensual — **Si esperas, el mínimo mensual puede subir**. Planificar antes te da más margen»,
con `Último mes viable` y `Pérdida inevitable`. Consume `model.Ritmo` / `model.Months`, que produce la
fachada H5 (capa B). Además `DependencyInjection.cs:232` la describe como «H5: adaptador C4 → motor y
fachada con disponibilidad/**postergación**», y `DiagnosticoMpavTests.cs:19` habla del «flujo real
(matriz → disponibilidad → postergación)».

**Conclusión:** MPAV es la infraestructura del **simulador de postergación**, deliberadamente oculto a la
espera de una decisión funcional. Es V2 por diseño, no por abandono.

### 1.6 ¿Fue sustituido por otra implementación?

**Parcialmente.** La capa C (bloques persistidos) fue **desplazada** por:
- `VacationTeamService` + `Planificacion_Vacaciones` (planes por rango, con `Connect_Id` para planes
  conjuntos) para la persistencia.
- `MotorRitmoForma` para el cálculo de mínimos.
- `VacationMovementService` + `Solicitud_Asignaciones` para el consumo FIFO.
- `Planificacion_Conciliacion_Log` para la auditoría de decisiones de conciliación.

Ninguna de esas piezas cubre la **segmentación en bloques con estados**: eso quedó huérfano.

### 1.7 ¿Ambos motores generan resultados diferentes?

**Sí, y es esperable, porque responden a preguntas distintas.** Con 27 días y nivel operativo el motor A
produce una curva mensual (piso por mes, holgura, elección); `MpavPlanner` produce una secuencia de
bloques (7, 8, 12) con urgencia y mandatorios. No son comparables punto a punto. El riesgo no es que
difieran, sino **sumarlos sin decidir cuál manda**: dos fuentes de «cuántos días este mes» con umbrales
que se parecen pero no significan lo mismo.

### 1.8 Consecuencias de conectar MPAV ahora

| Consecuencia | Detalle |
|---|---|
| Dos fuentes de verdad del plan | `MPAV_Bloques` y `Planificacion_Vacaciones` describirían el mismo plan sin FK ni sincronización |
| Duplicación de auditoría | `MPAV_Auditoria` vs `Planificacion_Conciliacion_Log` vs `Vacaciones_Movimientos` |
| Doble validación de piso | El motor A valida en `VacationTeamService`; MPAV validaría en `MpavService`. Reglas distintas → contradicciones visibles al usuario |
| Estados paralelos | `MpavBlockState` (`APPROVED`…) frente a `Solicitudes_Vacaciones.Status` de Buk |
| Riesgo funcional | El simulador está oculto por una razón de negocio no documentada; encenderlo sin esa decisión expone al usuario a una proyección no validada |
| Coste | Alto: integrar exige decidir sincronización, autoridad y migración de planes existentes |

### 1.9 Consecuencias de retirar MPAV ahora

| Consecuencia | Detalle |
|---|---|
| Se pierde el simulador de postergación | Incluida la pestaña oculta y los escenarios del presenter: habría que reescribirlos |
| Se rompen 4 suites de tests | `MpavEngineTests`, `MpavSqlServerTests`, `DiagnosticoMpavTests`, parte de `VacationPlanDesgloseBolsasTests` |
| Se pierde la fachada H5 | **Y con ella la disponibilidad C4 y el ritmo contextual que la pantalla operativa usa hoy** → esto **sí** degradaría producción |
| Se pierde la parametrización en tabla | Volver a constantes de código, que es el estado actual de facto |
| Se tira trabajo terminado | Segmentación, estados y auditoría, que ningún otro componente cubre |

> Retirar «MPAV» sin distinguir capas **rompe el planificador operativo**. Es el error que esta fase evita.

### 1.10 Decisión: **RESERVAR PARA V2**

| Elemento | Decisión |
|---|---|
| Capa A (`MotorRitmoForma`, cobertura, distribución) | **Mantener.** Es el motor oficial y la autoridad del servidor |
| Capa B (`MpavVacationPlanningFacade`, `VacationPlanningDataSource`, `VacationRitmoSnapshotLoader`) | **Mantener.** En uso; alimenta disponibilidad y ritmo. Renombrar a futuro (`PlanningFacadeC4`) para dejar de llamarlo MPAV |
| Capa C (`MpavService`, `MpavPlanner`, `MPAV_*`) | **Reservar para V2.** No conectar, no retirar, no borrar |
| Pestaña `Simulador de postergación` | **Reservar.** Mantener oculta tras `MostrarSimuladorPostergacion = false` |
| `MPAV_Config` | **Reservar.** No mover sus umbrales al motor A sin unificar semántica |

**Condiciones para pasar de «reservado» a «implementado»** (checklist de V2):
1. Decisión funcional escrita sobre qué significa «postergar» y qué debe ver el colaborador.
2. Definir la **fuente de verdad del plan**: `Planificacion_Vacaciones` o `MPAV_Bloques`, nunca ambas.
3. Unificar umbrales 15/10 en una sola definición (tabla de parámetros o constante), con test de contrato.
4. Decidir si los estados de bloque se mapean a `Solicitudes_Vacaciones.Status` o quedan internos.
5. Plan de migración de planes existentes y de reversión.
6. Aprobar la visibilidad de la pestaña.

**No se conecta automáticamente.** Y no se retira: la capa B es producción.

---

## 2. Sistema de alertas

### 2.1 Qué genera y con qué reglas

| Elemento | Evidencia |
|---|---|
| Dos tipos: `Riesgo` y `Devengo` | `VacationAlertType`; columnas `Tipo` con `CK_Vacaciones_Alertas_Tipo` (script 52) |
| Fuente de datos: **`Indicadores_Snapshot_Mensual`** del periodo | `VacationAlertGenerationService.cs:63-68` |
| `Riesgo = snapshot.DiasNecesarios`, `Devengo = snapshot.DiasNecesariosDevengo` | `:132-134` |
| Solo empleados `CompanyID = 2` y `Status = 'activo'` | `:50-58` |
| Solo si hay snapshot del mes | `:130` (sin snapshot → sin alerta) |
| Planificado = suma de `Planificacion_Vacaciones.DiasPropuestos` con `FechaFin >= inicio del periodo` | `:72-83` |
| Ejecutado = suma de días de solicitudes `submitted`/`pre_approved`/`approved`, sin `RequiereAuditoria`, sin `EstadoMapeo='Corte'` | `:33-34,87-110` |
| Agrupación por **aprobador** = `BossIdMap ?? BossId`, con cuenta activa y **acceso al portal** | `:136-152` |
| Idempotente por periodo/tipo/aprobador (índice único) y por `ClaveIdempotencia` en el outbox | scripts 52; `:272-300` |
| Modo `DryRun` que no escribe | `:40-43` |

**¿Usa el motor oficial de vacaciones?** **Sí, indirectamente:** consume `Indicadores_Snapshot_Mensual`,
que a su vez se calcula desde `Vacaciones_LedgerFinal` (C4) en `IndicatorSnapshotService`. No llama a
`MotorRitmoForma` ni a `VacationTeamService`.

### 2.2 ¿Duplica indicadores de la matriz actual?

**Sí, en parte.** `VacationBalances.razor` ya muestra por colaborador `DaysAlerta` / `DaysCritico` y un
filtro «Alertas» (`:188-189,595-596,781`). Las alertas añaden lo que la matriz **no** tiene: agregación
por aprobador, estado de seguimiento, plazo de plan/ejecución y outbox de correo. **No es duplicidad
pura**: es la capa de gestión sobre el mismo indicador.

### 2.3 Qué puede hacer el usuario hoy

**Nada más que leer.** `VacationAlerts.razor` tiene tabs, filtros, contadores y detalle; el diálogo
muestra notificaciones. No hay acciones de resolver, prorrogar, escalar, reasignar ni cerrar: solo
etiquetas de estado (`VacationAlertDetailDialog.razor:143-159`). El campo `Estado` existe en la tabla y en
los DTO, pero **ningún código lo transiciona**.

### 2.4 ¿Existe envío efectivo de notificaciones?

**No.** El outbox se llena (`VacationAlertGenerationService.cs:287-294`, estado `Pendiente`) y nadie lo
drena: no hay servicio que lea `Pendiente`, llame a `IMailService` y marque `Enviada`. La única lectura
es `BukSyncService.cs:998-1000`, que **cancela** notificaciones pendientes al desactivar un usuario.
Existe la capacidad de correo: `IMailService.SendAsync` (`IMailService.cs:7-13`) con
`GraphMailService` (`:49`) y el precedente completo de `PlanificacionEnvioService` (registra, envía,
reintenta, idempotencia por `ClaveIdempotencia`).

### 2.5 Qué falta para activar el flujo

1. **Disparador**: job que ejecute `GenerateAsync(periodo, DryRun: false)`.
2. **Drenaje del outbox**: despachador que envíe `Pendiente` y actualice estado/intentos.
3. **Acciones de resolución** en la UI (resolver, prorrogar, reasignar, cerrar).
4. **Entrada de menú** en `PortalSections` (hoy la ruta solo se alcanza por URL).
5. **Política de acceso** explícita para la página.

### 2.6 Integración con `IntegrationSchedulerService` y correo

**Recomendación: no crear un scheduler nuevo.** El motor de integraciones ya resuelve el problema:

| Pieza existente | Uso propuesto |
|---|---|
| `IIntegrationJob` (`Provider` + `Code`) | Nueva clase `VacationAlertsJob` con `Provider = "Internal"` y `Code = "vacation-alerts"` |
| `IntegrationEndpoints.CronExpression` + `TimeZoneId` | Programar sin tocar código; precedente exacto en `indicators-snapshot` (`0 5 * * *`, script 12) |
| `IntegrationRuns` | Bitácora de cada corrida, gratis |
| `IMailService` (`GraphMailService`) | Envío de los correos del outbox |
| `PlanificacionEnvioService` | Patrón a copiar: idempotencia + estado + intentos + error |

**Frecuencia propuesta** (a decidir por negocio, no por arquitectura):

| Job | Cron sugerido | Motivo |
|---|---|---|
| `vacation-alerts` (generación) | `0 6 1 * *` — día 1 de cada mes, 06:00 America/Lima | Debe correr **después** de `indicators-snapshot` (`0 5 * * *`) y del sync de Buk (`0 3,12,17`): 06:00 da una hora de holgura |
| `vacation-alerts-dispatch` (outbox) | `0 */2 * * *` o dentro del mismo job | Reintentos sin bloquear la generación |

**Idempotencia propuesta:** ya está resuelta en el esquema — `UX_Vacaciones_Alertas_Periodo_Tipo_Aprobador`
y `UX_Vacaciones_Notificaciones_Idempotencia`. La generación es repetible sin duplicar.

**Destinatarios propuestos:** aprobador (`BossIdMap ?? BossId`) con cuenta activa y acceso al portal
(lo que ya hace `ResolveApproverAsync`), con copia al gerente cuando la etapa escala. **Nunca** al
colaborador en la etapa de planificación.

**Reglas de resolución propuestas** (para la decisión funcional, no implementadas):
`Abierta → EnPlazo → Recordatorio → Prorroga → Escalada → Completada`, con `SinRespuesta` y `Reasignada`
ya previstos en `VacationAlertState`. Cierre automático cuando `DiasRiesgoTotal` llegue a 0 o el periodo
termine.

### 2.7 ¿Siguen siendo relevantes para el negocio?

**Sí, con una condición.** El indicador ya existe y el negocio lo mira en la matriz; la alerta añade
seguimiento por responsable y correo. Pero activarla sin acciones de resolución produce una pantalla de
solo lectura y correos que nadie puede cerrar. **Orden recomendado: primero acciones de resolución,
después envío de correo.**

### 2.8 Cobertura de permisos y acceso

| Aspecto | Estado | Evidencia |
|---|---|---|
| Ruta | `/control-vacaciones/alertas` existe como página | `VacationAlerts.razor:1` |
| Entrada de menú | **Ausente**: ningún `INSERT INTO PortalSections` la registra | seeds de `PortalSections` solo en scripts 05 y 16 (otras rutas) |
| Autorización de página | `[Authorize]` por cookie + `PortalLayout` según `PortalSections` | `PortalLayout.razor` |
| Filtro por jefe | `GetPageAsync(period, bossEmployeeId, esAdmin)` | `VacationAlerts.razor:262` |
| Lectura de detalle ajeno | `GetDetailAsync(AlertId, CurrentEmployeeId, Unrestricted)` | `VacationAlertDetailDialog.razor:129` |

**Acción:** añadir la sección y una prueba de matriz de autorización (sin sesión 401, sin portal 403,
recurso ajeno 404), siguiendo `AGENTS.md` §1 y la suite `ApiAuthorizationMatrixTests`.

### 2.9 Decisión: **COMPLETAR (por fases), sin activar nada ahora**

Orden: (1) acciones de resolución + permisos + sección de menú; (2) job de generación;
(3) despachador de outbox. No se activan correos ni jobs en esta fase.

---

## 3. Las siete entidades EF huérfanas

| # | Entidad | Tabla SQL | DbSet | Configuración EF | Navegaciones | Dependencias | Riesgo de ejecución | Alternativa actual | Retiro |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `VacationPeriod` | `Vacaciones_Periodos` | `VacationPeriods` | `VacationPeriodConfiguration` | ninguna (solo `Employee` FK) | **Tipo usado en memoria** por `VacationFifoEngine` y `VacationTeamService` | **Medio**: consultar la tabla falla; retirar el tipo rompe el FIFO | `Vacaciones_LedgerFinal` + `Vacaciones_Movimientos` | **Sí, en dos pasos** (primero separar VO) |
| 2 | `VacationMasterSnapshot` | `Vacaciones_MasterSnapshot` | `VacationMasterSnapshots` | `VacationMasterSnapshotConfiguration` | `States` (1:N) | FK entrante de `VacationMasterState` | Bajo: 0 consultas | `Vacaciones_ReporteExcel.LoteID` + `Vacaciones_Conciliacion` | **Sí** |
| 3 | `VacationMasterState` | `Vacaciones_MasterState` | `VacationMasterStates` | `VacationMasterStateConfiguration` | `Batch` (N:1) | FK a MasterSnapshot + Empleados | Bajo | ídem | **Sí** |
| 4 | `AuditDiscrepancy` | `Auditoria_Discrepancias` | `AuditDiscrepancies` | `AuditDiscrepancyConfiguration` | ninguna | FK a Empleados; constantes `AuditDiscrepancyType` | Bajo | `Vacaciones_Conciliacion` (`VacationAdminService.cs:311`) | **Sí** (+ constantes) |
| 5 | `VacationClosure` | `Vacaciones_Cierres` | `VacationClosures` | `VacationClosureConfiguration` | 3 FK (Empleados, EmpleadoPeriodos, Movimientos) | tabla existente | Bajo: 0 consultas | Movimiento `ReferenceType='Cierre'` (`VacationPeriodRollover.cs:104`) | **Sí**, tras decidir baja de tabla |
| 6 | `VacationMovementAudit` | `Vacaciones_Movimientos_Auditoria` | `VacationMovementAudits` | `VacationMovementAuditConfiguration` | FK a Movimientos | tabla existente | Bajo | `Vacaciones_Movimientos.EsAcumulada` | **Sí**, tras decidir baja de tabla |
| 7 | `VacationAssignmentDraft` | `Vacaciones_AsignacionBorrador` | `VacationAssignmentDrafts` | `VacationAssignmentDraftConfiguration` | FK Empleados + Solicitudes | **En uso (9 refs)** | **Alto si se retira**: rompe borradores | — (es la actual) | **NO retirar.** El script 40 la trata como eliminable: es el script el que está mal |

### 3.1 Plan de retiro controlado (código, no base)

| Paso | Acción | Requisito | Reversión |
|---|---|---|---|
| 1 | Separar `VacationPeriod` en un VO de cálculo (`FifoPeriod`) distinto de la entidad EF | `dotnet test` verde (FIFO, matriz, rollover) | `git revert` |
| 2 | Retirar `DbSet` + configuración de 1–4 | build + tests verdes; `dotnet ef dbcontext script` sin esas tablas | `git revert` |
| 3 | Retirar constantes huérfanas (`AuditDiscrepancyType`) | grep 0 referencias | `git revert` |
| 4 | Retirar entidades 5–6 **solo** cuando la tabla esté vacía/exportada y la baja aprobada | Fase 4 del [plan](10-plan-limpieza-progresivo.md) | `git revert` |

**Criterio de exclusión explícito:** no se retira ninguna entidad con consumidor indirecto —
`VacationPeriod` (tipo en memoria) y `VacationAssignmentDraft` (activa) quedan **fuera** del retiro
ciego. La primera se retira solo tras el paso 1; la segunda **no se retira**.

---

## 4. `Positions` en `GET /api/users`

### 4.1 Por qué lo usa y qué es

`UserService.GetActiveAsync` proyecta `user.Position.PositionName` (`UserService.cs:22`), lo que genera un
`JOIN` con `Positions` a través de `Users.PositionID` (`UserConfiguration.cs:21-23`). `Positions` es una
tabla **legacy del modelo de identidad anterior** (junto con `Users` y `UserRoles`), no una vista ni una
tabla retirada: es preexistente y **ningún script de migración la crea ni la altera**.

El catálogo la declara ausente en la instalación (`MaestrosCatalogRegistry.cs:145`) y, a la vez, sigue
registrada en `MaestrosCatalogRegistry.All` (`:146-155`), por lo que `/admin/posiciones` intentaría
consultarla.

**Contradicción a resolver con un dato, no con una suposición:** o existe (y entonces el comentario está
obsoleto) o no existe (y entonces `/api/users` falla hoy). Consulta en
[`verificacion/07`](verificacion/07_utilizacion_efectiva.sql) §8.4.

### 4.2 Por qué no usar `Cargos` directamente

`Cargos` es el catálogo **vigente** de Buk, asociado a `Empleados.CargoID`. `Positions` es el catálogo
**heredado** del usuario, asociado a `Users.PositionID`. Son modelos distintos y no hay FK entre ellos:
un `User` legacy no sabe qué `Employee` es, salvo por coincidencia de email o por `AppUser.EmployeeID`.

### 4.3 Corrección propuesta (compatible, sin recrear `Positions`)

**Opción recomendada — derivar el cargo del empleado vinculado, con degradación elegante:**

1. En `UserService`, resolver el cargo por la vía vigente:
   `Usuarios.EmployeeID → Empleados.CargoID → Cargos.Name`.
2. Mantener `PositionName` en el DTO, ahora **nullable**, para no romper el contrato de `/api/users`.
3. Caer a `Users.Position.PositionName` **solo si** `Positions` existe (comprobación de existencia
   cacheada al arranque) — o eliminar esa rama si la verificación confirma que no existe.
4. Retirar `Position` de `UserConfiguration` y la navegación de `User` cuando la rama 3 desaparezca.
5. Retirar el catálogo `posiciones` de `MaestrosCatalogRegistry.All`.

**Prohibido explícitamente:** recrear `Positions` para «arreglar» la referencia. Sería duplicar un modelo
retirado y reintroducir el problema.

**Impacto de contrato:** `UserSummaryDto(Id, FullName, PositionName)` pasa a poder devolver `null` en
`PositionName`. Consumidores actuales: solo `UsersController`; la UI del portal no lo consume (los
selectores usan datos de `Empleados`). Verificar con un grep antes de implementar.

**Decisión:** **Refactorizar** (código), con verificación previa obligatoria.

---

## 5. Script 40

### 5.1 Qué elimina y qué está en uso

`40_2026-11-24_drop_tablas_simplificacion.sql` borra 8 tablas:

| Tabla | ¿En uso hoy? | Evidencia | Consecuencia real si se ejecuta |
|---|---|---|---|
| `Vacaciones_ReporteExcel` | **SÍ** (C1) | `ReporteExcelImportService.cs:103`; `Consolidator:32,143`; UI `BaseMaestra.razor` | **Rompe la importación de la Base Maestra y la consolidación C4.** Borra 4.271 filas (aviso en `40:5`) |
| `Vacaciones_AsignacionBorrador` | **SÍ** | `VacationDraftService.cs:146-182`; `VacationPreviewService.cs:48` | Rompe borradores y preview de saldos |
| `Vacaciones_Cierres` | No | 0 referencias | Ninguna (candidata a baja futura) |
| `Vacaciones_Movimientos_Auditoria` | No | 0 referencias | Ninguna (candidata a baja futura) |
| `Vacaciones_EstadoEmpleado` | No | 0 referencias | Ninguna (candidata a baja futura) |
| `Vacaciones_StgLote` / `_StgReporteExcel` / `_StgMapeoSolicitudes` | No (asistente abandonado) | 0 referencias | Ninguna, pero se pierde el staging del asistente |

**Conclusión:** el script 40 está **supersedido** por los scripts 36/37/38, que reintrodujeron el modelo
de movimientos y los borradores. Ejecutarlo hoy es destructivo y rompe producción.

### 5.2 Mecanismo propuesto para marcarlo como no ejecutable

**Restricción:** preservar el historial y no modificar retrospectivamente una migración. Por eso **no se
propone añadir un `THROW` dentro del archivo** (sería alterar una migración existente), salvo que se
apruebe como estrategia.

| Opción | Qué hace | Ventaja | Inconveniente |
|---|---|---|---|
| **A. Manifiesto + renombrado (recomendada)** | `db/migrations/RETIRADOS.md` con número, ruta, fecha, motivo, evidencia y reemplazo; renombrar el archivo a `x40_..._RETIRADO_NO_APLICAR.sql` | No cambia contenido (git conserva historia); el prefijo lo saca del orden y lo hace visible | Requiere aprobación por ser cambio de nombre |
| **B. Manifiesto solamente** | `RETIRADOS.md` sin tocar el archivo | Cero riesgo de confusión con el historial | Un operador puede seguir ejecutándolo si no lee |
| **C. Guardia en runtime del repositorio** | Check de CI que falle si un archivo de la lista aparece en un pipeline de ejecución | Detecta automatización | No protege la ejecución manual |

**Decisión:** **A + C**, ambas sin tocar el contenido de la migración:
1. Crear `db/migrations/RETIRADOS.md` con la tabla de §5.1 (número, archivo, estado, motivo, reemplazo,
   fecha de retiro, aprobador).
2. Renombrar con prefijo `x` y sufijo `_RETIRADO_NO_APLICAR` (contenido intacto, historia intacta).
3. Añadir el número a la lista roja del runbook de despliegue.
4. **No** modificar `01`–`74` en su contenido.

### 5.3 Estructuras que el script 19 sí eliminó

El 19 sí se aplicó (evidencia en `VacationAdminService.cs:128` y `VacationMasterCutoff.cs:6`). Sus 4
tablas ya no existen y sus **mapeos EF** son la deuda a retirar (§3). No hay nada que hacer en la base.

---

## 6. Centro de Notificaciones Empresariales (verificado)

**Hechos verificados en SQL Server (cierre 2026-11-30):**

| # | Hecho | Implicación |
|---|---|---|
| 1 | `Portal_Notificaciones` existe físicamente y tiene **0 registros** | Estructura lista, nunca usada |
| 2 | `Notificaciones_Log` existe físicamente y tiene **0 registros** | Ídem |
| 3 | Existe **FK** `Notificaciones_Log.PortalNotificacionId → Portal_Notificaciones.Id` | El par está normalizado como cabecera 1 : N detalle |
| 4 | **No** se hallaron dependencias SQL declaradas adicionales | Ningún SP, vista, función ni trigger las consume |
| 5 | **No** existe FK `Portal_Notificaciones.PortalId → Portals` | El destino de `PortalId` está sin definir |

Con esto queda **descartada** la hipótesis de «restos de un sistema anterior» (H3): la FK interna
demuestra intención de diseño, no residuo. Y descarta H2 (log del proveedor de correo): el detalle cuelga
de una **notificación por portal**, no de un envío de Graph. El par es, con alta probabilidad,
**infraestructura de un Centro de Notificaciones Empresariales**: un outbox por portal con su bitácora de
entrega.

### 6.1 Lo que el repositorio sigue sin conocer

| Comprobación | Resultado |
|---|---|
| ¿DDL en `db/migrations/01–74`? | **No** |
| ¿Entidad EF o `DbSet`? | **No** |
| ¿Consulta LINQ o SQL crudo? | **No** |
| ¿Cadena en `.razor`, configuración o secreto? | **No** |
| ¿Catálogo dinámico que las resuelva por nombre? | **No** |
| ¿Columnas exactas y tipos? | **Pendientes** (solo se confirmaron `Id`, `PortalId`, `PortalNotificacionId`) |

Es decir: **existen, están diseñadas y este repositorio no las usa**. Eso las convierte en
**infraestructura preparada**, no en obsoletas ni en un error de nomenclatura.

### 6.2 Clasificación y decisión

**Clasificación: `Preparada para funcionalidad futura`.** Conservar. No eliminar, no renombrar, no migrar.

La convención de nombres (`Id`, `PortalId`, `PortalNotificacionId`) no sigue el estándar del resto del
esquema (español + sufijo `*ID`). No se corrige: la BD es intacta y el puente sería, en todo caso, la
configuración EF.

### 6.3 Evaluación de reutilización (obligatoria antes de crear nada nuevo)

| Pieza existente | Qué aporta | Qué le falta para un Centro de Notificaciones |
|---|---|---|
| `GraphMailService` (`IMailService`) | Transporte real de correo vía Graph con credenciales | Nada: es el transporte |
| `IntegrationSchedulerService` + `IntegrationEndpoints` | Cron por fila, zona horaria, bitácora en `IntegrationRuns`, ejecución manual | Reutilizable tal cual: un `IIntegrationJob` (`Provider="Internal"`, `Code="notifications-dispatch"`) |
| `Vacaciones_Notificaciones` | Outbox de alertas con `ClaveIdempotencia`, `Estado`, `Intentos`, `Error` | Un drenaje que envíe y actualice estado |
| `Planificacion_Envios` | Patrón completo: registra, envía, reintenta, idempotente | Nada; es el modelo a copiar |
| **`Portal_Notificaciones` + `Notificaciones_Log`** | Cabecera por portal + log de intentos, **ya normalizado y vacío** | Código, columnas documentadas y decisión sobre `PortalId` |

**Conclusión:** el par **no compite** con los outbox existentes; los **complementa** con dimensión
«portal». La arquitectura correcta a futuro es **una sola tubería**:

```
Dominio (alertas, planificación, ceses…)
        │  encola
        ▼
Portal_Notificaciones  (cabecera por portal)  ──FK──▶  Notificaciones_Log (intentos/entrega)
        │
        ▼  dispatch job (IIntegrationJob + cron en BD)
GraphMailService (IMailService)
```

`Vacaciones_Notificaciones` y `Planificacion_Envios` podrían converger en ese modelo **solo** si el negocio
lo decide; hoy funcionan y no se tocan.

### 6.4 Decisiones pendientes antes de implementar (no en esta fase)

1. **`PortalId`**: ¿referencia `Portals.PortalId` (y falta la FK), otro catálogo, o un código lógico?
   Es la decisión bloqueante: sin ella no puede escribirse una fila válida.
2. **Columnas exactas** de ambas tablas (obtener con Q1 de §6.5).
3. **Alcance**: ¿solo correo o también notificaciones in-app?
4. **Retención** de `Notificaciones_Log` (es una bitácora: necesita política de purga).
5. **Idempotencia**: qué clave evita duplicados por evento.
6. **Propietario funcional** del Centro de Notificaciones.

### 6.5 Consultas pendientes (columnas exactas y dependencias)

**Regla registrada:** no se creará otro subsistema de notificaciones sin evaluar antes este par junto con
`GraphMailService`, `IntegrationSchedulerService`, `Vacaciones_Notificaciones` y `Planificacion_Envios`.

```sql
-- Q1 · Forma
SELECT c.column_id, c.name, t.name AS Tipo, c.max_length, c.is_nullable
FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id IN (OBJECT_ID('dbo.Notificaciones_Log'), OBJECT_ID('dbo.Portal_Notificaciones'))
ORDER BY c.object_id, c.column_id;

-- Q2 · Existencia y filas
SELECT o.name, o.type_desc,
       (SELECT SUM(p.rows) FROM sys.partitions p
         WHERE p.object_id = o.object_id AND p.index_id IN (0,1)) AS Filas
FROM sys.objects o
WHERE o.name IN ('Notificaciones_Log','Portal_Notificaciones') AND o.is_ms_shipped = 0;

-- Q3 · Actividad (si hay columna de fecha; ajustar el nombre)
-- SELECT TOP (1) * FROM dbo.Notificaciones_Log ORDER BY 1 DESC;

-- Q4 · Dependencias en ambas direcciones
SELECT OBJECT_NAME(d.referencing_id) AS Dependiente, d.referenced_entity_name AS Referenciada
FROM sys.sql_expression_dependencies d
WHERE d.referenced_entity_name IN ('Notificaciones_Log','Portal_Notificaciones')
   OR d.referencing_id IN (OBJECT_ID('dbo.Notificaciones_Log'), OBJECT_ID('dbo.Portal_Notificaciones'));

-- Q5 · SP, funciones y triggers
SELECT o.type_desc, o.name
FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
WHERE m.definition LIKE '%Notificaciones_Log%' OR m.definition LIKE '%Portal_Notificaciones%';

SELECT OBJECT_NAME(parent_id) AS Tabla, name AS Trigger_
FROM sys.triggers WHERE is_ms_shipped = 0
  AND OBJECT_NAME(parent_id) IN ('Notificaciones_Log','Portal_Notificaciones');

-- Q6 · SQL Agent
SELECT j.name AS Job, s.step_name, s.command
FROM msdb.dbo.sysjobs j JOIN msdb.dbo.sysjobsteps s ON s.job_id = j.job_id
WHERE s.command LIKE '%Notificaciones_Log%' OR s.command LIKE '%Portal_Notificaciones%';

-- Q7 · Metadatos y FKs
SELECT * FROM sys.extended_properties
WHERE major_id IN (OBJECT_ID('dbo.Notificaciones_Log'), OBJECT_ID('dbo.Portal_Notificaciones'));

SELECT fk.name, OBJECT_NAME(fk.parent_object_id) AS Hija, OBJECT_NAME(fk.referenced_object_id) AS Padre
FROM sys.foreign_keys fk
WHERE fk.parent_object_id IN (OBJECT_ID('dbo.Notificaciones_Log'), OBJECT_ID('dbo.Portal_Notificaciones'))
   OR fk.referenced_object_id IN (OBJECT_ID('dbo.Notificaciones_Log'), OBJECT_ID('dbo.Portal_Notificaciones'));
```

**Decisión:** **Conservar y reutilizar (reservado).** El par se clasifica como infraestructura preparada
para el futuro Centro de Notificaciones Empresariales. No se implementa en esta fase, no se elimina, no se
renombra y no se le añaden FK sin aprobación. Su reutilización pasa por las seis decisiones de §6.4 y por
la evaluación de §6.3.

---

## 7. Matriz de decisión

| Funcionalidad | Implementación actual | Implementación alternativa | Duplicidad | Dependencias | Riesgo | Recomendación |
|---|---|---|---|---|---|---|
| **Cálculo de piso, elección y zonas** | `MotorRitmoForma` (`PlanningTwoAxis`) | — | No | `VacationTeamService`, `PlanningDistributionBuilder`, UI | **Alto** si se toca | **Mantener** (no alterar reglas) |
| **Cobertura plan↔solicitud** | `PlanningCoveragePolicy` + `PlanningCoverageReader` | — | No | Envíos, conciliación, snapshot loader | Alto | **Mantener** |
| **Persistencia de planes** | `Planificacion_Vacaciones` + `VacationTeamService` | `MPAV_Bloques` | **Sí, potencial** | FIFO, conciliación, envíos | Alto | **Mantener** (fuente de verdad) |
| **Disponibilidad / ritmo con C4** | Fachada H5 (`MpavVacationPlanningFacade`) + `VacationPlanningDataSource` | Cálculo local en el presenter (fallback) | No | C4, snapshot loader, motor A | **Alto** si se retira | **Mantener** (renombrar a futuro) |
| **Simulador de postergación** | Pestaña oculta (`MostrarSimuladorPostergacion = false`) + escenarios del presenter | — | No | Fachada H5, motor A | Bajo (oculto) | **Reservar para V2** |
| **Planificador de bloques persistido** | `MpavService` + `MpavPlanner` + `MPAV_*` | Ninguna | **Sí** (umbrales, capacidades) | 4 tablas, 4 suites de tests | Bajo (sin uso) | **Reservar para V2** |
| **Parametrización de política** | `MPAV_Config` (tabla) vs constantes `PlanningTwoAxis` | Constantes (actual) | **Sí** | `MpavService` | Bajo | **Reservar para V2** (unificar antes de usar) |
| **Generación de alertas** | `VacationAlertGenerationService` (sin disparador) | — | Parcial con matriz | `Indicadores_Snapshot_Mensual`, jerarquía, accesos | Medio | **Completar** (fase 1: resolución + permisos) |
| **Consulta de alertas** | `VacationAlertQueryService` + 2 páginas | — | Parcial con matriz | Alertas, notificaciones | Bajo | **Mantener** |
| **Acciones sobre alertas** | No existen (solo lectura) | — | — | `Estado` en tabla | Medio | **Completar** |
| **Envío de notificaciones de alerta** | Outbox sin drenaje | `PlanificacionEnvioService` (patrón) | Parcial | `IMailService`, Graph | Medio | **Completar** (fase 3) |
| **Scheduler** | `IntegrationSchedulerService` + cron en BD | Job nuevo | No | `IntegrationEndpoints` | Bajo | **Mantener** y reutilizar |
| **Correo transaccional** | `GraphMailService` | — | No | Key Vault / config | Bajo | **Mantener** |
| **Identidad de usuario** | `Usuarios` (Entra) + `Users` (legacy) + `Positions` | `Cargos` | **Sí** | `/api/users`, catálogo, `IntegrationRuns` | Medio | **Refactorizar** (Positions) / **Retirar progresivamente** (Users) |
| **Entidades EF sin tabla** | `VacationPeriod`, `MasterSnapshot`, `MasterState`, `AuditDiscrepancy` | — | No | Modelo EF | Medio (latente) | **Retirar progresivamente** |
| **Tablas sin escritor** | `Vacaciones_Cierres`, `Movimientos_Auditoria`, `EstadoEmpleado`, `Stg*` | — | **Sí** (sustituidas) | — | Bajo | **Retirar progresivamente** (solo tablas, tras Fase 4) |
| **Script 40** | Migración peligrosa y supersedida | — | — | 8 tablas | **Crítico** | **Retirar progresivamente** (marcar, no ejecutar) |
| **`Notificaciones_Log` / `Portal_Notificaciones`** | Existen, 0 filas, FK interna; sin código | Un solo outbox por portal (a futuro) | **Sí, potencial** con los dos outbox actuales | Ninguna (hoy) | **Nulo** mientras estén vacías y sin FK a `Portals` | **Reservar para V2** (Centro de Notificaciones Empresariales) |
| **Zoho / Ceses / Portal externo** | Scripts 56–74, parcialmente sin aplicar | — | No | Empleados, Companies | Alto | **Mantener fuera de alcance** |
| **Remapeo histórico** | `Remapeo_Lotes` + 5 `*_Temp` | — | No | Proceso activo | **Crítico** | **Mantener (protegido)** |

---

## 8. Decisiones por categoría

### 8.1 Mantener
`MotorRitmoForma`, `PlanningCoveragePolicy/Reader`, `PlanningDistributionBuilder`,
`VacationRitmoSnapshotLoader`, `VacationPlanningDataSource`, `MpavVacationPlanningFacade` (renombrar a
futuro), `VacationTeamService`, `VacationAlertQueryService`, `IntegrationSchedulerService`,
`GraphMailService`, y las 6 tablas de remapeo **sin tocar**.

### 8.2 Completar
| Orden | Qué | Por qué |
|---|---|---|
| 1 | Acciones de resolución de alertas + permisos + sección en `PortalSections` | Sin acciones, la pantalla es de solo lectura |
| 2 | `VacationAlertsJob` (`Provider="Internal"`, `Code="vacation-alerts"`) | Reutiliza scheduler, `IntegrationRuns` y cron en BD |
| 3 | Drenaje del outbox de notificaciones | Cierra el flujo iniciado en el punto 1 |
| 4 | ~~Contrato de `/api/users` sin `Positions` (§4)~~ | **Hecho** en el cierre: ver §4.3 y [14-cierre-auditoria.md](14-cierre-auditoria.md) |
| 5 | Versionar `vw_Solicitudes_Vacaciones_Limpio` | Fallo silencioso de saldos si desaparece |

### 8.3 Reservar para V2
`MpavService`, `MpavPlanner`, `MPAV_Config`, `MPAV_Periodos`, `MPAV_Bloques`, `MPAV_Auditoria`, la
pestaña `Simulador de postergación` y los escenarios de postergación del presenter. **No conectar, no
retirar, no borrar.** Condiciones de salida en §1.10.

También quedan reservadas `Portal_Notificaciones` y `Notificaciones_Log` como base del **Centro de
Notificaciones Empresariales** (§6). **No implementar todavía**; evaluar su reutilización con
`GraphMailService`, `IntegrationSchedulerService` y los outboxes existentes antes de crear cualquier
subsistema nuevo.

### 8.4 Refactorizar
| Qué | Cambio | Riesgo | Estado |
|---|---|---|---|
| `Positions` en `UserService` | Se eliminó el `JOIN` obligatorio: se comprueba la existencia del catálogo y, si falta, `PositionName = null` | Bajo | **Hecho** (2026-11-30) |
| Nombre de la fachada | `MpavVacationPlanningFacade` → `PlanningFacadeC4` | Nulo (cosmético) | Pendiente |
| Pestaña oculta | Mantener el flag, pero mover la lógica del simulador a un componente propio | Bajo | Pendiente |
| `IntegrationRuns.TriggeredByUserID` → `Usuarios` | Alinear con el modelo vigente | Medio | Pendiente |

### 8.5 Retirar progresivamente
| # | Qué | Cuándo |
|---|---|---|
| 1 | Entidades EF 1–4 (`VacationPeriod` como entidad, `MasterSnapshot`, `MasterState`, `AuditDiscrepancy`) | Tras separar el VO del FIFO |
| 2 | Entidades 5–6 (`VacationClosure`, `VacationMovementAudit`) | Tras la Fase 4 (baja de tablas) |
| 3 | Tablas `Vacaciones_Cierres`, `Vacaciones_Movimientos_Auditoria`, `Vacaciones_EstadoEmpleado` | Fase 4, con respaldo y aprobación |
| 4 | Tablas `Vacaciones_Stg*` | Tras confirmación del dueño del remapeo |
| 5 | Script 40 | **Hecho**: retirado con `THROW 51140` + `db/migrations/RETIRADOS.md` — **nunca ejecutar** |
| 6 | `Users` / `UserRoles` / `Positions` | Solo tras converger identidad (C4) |

### 8.6 Pendiente de verificación
Existencia real de `Vacaciones_Conciliacion`, existencia de `Planificacion_Conciliacion_Log` y estado de
aplicación del script 66. Las dos tablas de notificaciones ya están **verificadas** (§6) y `Positions` ya
tiene corrección defensiva (§4.3), aunque sigue pendiente saber si la tabla existe para decidir sobre el
catálogo `posiciones`. Protocolo en [`verificacion/07`](verificacion/07_utilizacion_efectiva.sql).

---

## 9. Estado de la ruta (actualizado al cierre)

| # | Paso | Estado |
|---|---|---|
| 1 | Verificación física de las tablas desconocidas | **Hecho**: ambas existen, 0 filas, FK interna, sin FK a `Portals`, sin dependencias (§6) |
| 2 | Corrección de `Positions` | **Hecho**: `UserService` ya no depende del `JOIN` a `Positions`; contrato nullable (§4.3) |
| 3 | Protección del script 40 | **Hecho**: `THROW 51140` + `RETIRADOS.md` + lista roja en `LEEME.md` (§5.2) |
| 4 | Marcar entidades EF sin tabla | Pendiente (requiere separar el VO del FIFO) |
| 5 | Decidir alertas | Pendiente de negocio: primero acciones y permisos, después job y correo |
| 6 | Congelar MPAV | Recomendado: comentario de decisión que remita a este documento |
| 7 | Confirmar `Vacaciones_Conciliacion` y `Planificacion_Conciliacion_Log` | Pendiente (8 consultas de §10) |
| 8 | Zoho / Ceses y Liquidaciones | **Habilitado** tras este cierre; dominio D11 aislado |

### Lo que NO se hará en esta fase
No implementar el Centro de Notificaciones · no conectar MPAV · no activar jobs ni correos · no eliminar
tablas · no ejecutar migraciones · no tocar Zoho, `CesadoProceso` ni portales externos · no tocar el
remapeo · no commit ni despliegue.

---

## 10. Consultas SQL pendientes (resumen)

| # | Pregunta | Consulta | Estado |
|---|---|---|---|
| 1 | ¿Existen `Notificaciones_Log` / `Portal_Notificaciones`? | §6.5 Q1 | **Resuelto**: existen, 0 filas |
| 2 | ¿FK entre ellas y hacia `Portals`? | §6.5 | **Resuelto**: FK interna sí; hacia `Portals` **no** |
| 3 | ¿Dependencias SQL declaradas? | §6.5 Q4–Q6 | **Resuelto**: ninguna adicional |
| 4 | Columnas exactas y tipos del par | §6.5 Q1 | **Pendiente** (solo se conocen 3 columnas) |
| 5 | ¿Existe `Positions`? ¿Cuántas filas? | `verificacion/07` §8.4 | Pendiente (la corrección ya no depende de ello) |
| 6 | ¿Existen `Vacaciones_Conciliacion` y `Planificacion_Conciliacion_Log`? | `verificacion/07` §8.6 | **Pendiente y bloqueante** |
| 7 | ¿Se aplicó el script 40? | `verificacion/07` §8.6 | Pendiente (la protección ya impide ejecutarlo) |
| 8 | ¿Las 4 tablas MPAV tienen datos? | `verificacion/07` §8.2 | Pendiente |
| 9 | ¿Se generó alguna alerta? | `verificacion/07` §8.3 | Pendiente |
| 10 | ¿`/control-vacaciones/alertas` tiene sección de menú? | `verificacion/07` §8.7 | Pendiente |
| 11 | ¿Triggers/SP/jobs escriben lo que creemos sin productor? | `verificacion/07` §8.9 | Pendiente |

Las preguntas 6 y 7 son las únicas que aún pueden cambiar una decisión de arquitectura. El resto son
confirmaciones operativas.
