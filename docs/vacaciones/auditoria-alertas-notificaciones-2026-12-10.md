# Auditoría funcional y técnica — Alertas y notificaciones de Control de Vacaciones

**Corte:** 2026-12-10  
**Alcance:** lectura de código, configuraciones, migraciones y pruebas locales. **No** se modificó código, base de datos, configuración ni migraciones; **no** se enviaron correos; **no** se accedió a Azure SQL, Buk, Zoho ni a Indicadores V2.  
**Objetivo:** documentar el funcionamiento actual, identificar componentes reutilizables y brechas frente al nuevo calendario y al futuro orquestador en el Portal de Remuneraciones.

---

## 1. Resumen ejecutivo

El sistema actual de alertas vacacionales **ya existe pero está parcialmente implementado y apagado**:

- Hay tablas propias (`Vacaciones_Alertas`, `Vacaciones_Alertas_Detalle`, `Vacaciones_Notificaciones`), servicios de generación, despacho y consulta, dos jobs internos y una pantalla en Control de Vacaciones.
- La **generación** y el **envío** están registrados como procesos internos, pero ambos nacen con `AutoRunEnabled = 0`; además `VacationAlerts:EnvioHabilitado = false` y el proceso de envío tiene `AllowManualRun = 0`. En la práctica **no se envían correos**.
- La generación usa la **foto operativa de Indicadores V1** (`CicloHito = operativo`, `VersionCalculo = 1`) y toma **todo colaborador con `DiasNecesarios > 0`**, sin distinguir riesgo **crítico** vs **alto**.
- **No existen** recordatorios, prórrogas, escalamiento a gerentes, reasignación ni cierre automático. Existen estados y tipos de evento en el modelo, pero **ningún proceso los crea**.
- Los **correos no llevan adjuntos** y no hay plantillas por evento; el HTML se arma en línea dentro del generador.
- **No hay envío de prueba a un destinatario específico** para alertas. Solo hay *dry-run* (previsualización) y un endpoint genérico `POST api/mail/test` que envía un correo de prueba sin relación con la alerta.
- El calendario actual **no coincide** con el nuevo (día 15 informe, 25 planificación, 30 registro; febrero 23/28).

---

## 2. Mapa de componentes

| Capa | Componente | Rol |
|---|---|---|
| Domain | `src/Ibr.Domain/Entities/VacationAlert.cs` | Caso por período/tipo/aprobador |
| Domain | `VacationAlertDetail.cs` | Colaboradores congelados en la alerta |
| Domain | `VacationAlertNotification.cs` | Outbox y auditoría de correos |
| Application | `src/Ibr.Application/Vacations/Alerts/IVacationAlertGenerationService.cs` | Contrato de generación |
| Application | `IVacationAlertNotificationDispatcher.cs` | Contrato de despacho |
| Application | `IVacationAlertQueryService.cs` | Contrato de lectura (lista y detalle) |
| Application | `VacationAlertsOptions.cs` | Interruptores (`EnvioHabilitado`, reintentos, antigüedad, lote) |
| Infrastructure | `Vacations/Alerts/VacationAlertGenerationService.cs` | Barrido mensual y armado del correo inicial |
| Infrastructure | `Vacations/Alerts/VacationAlertNotificationDispatcher.cs` | Reclamo atómico del outbox y envío |
| Infrastructure | `Vacations/Alerts/VacationAlertQueryService.cs` | Consultas de la pantalla |
| Infrastructure | `Integrations/VacationAlertJobs.cs` | Jobs `vacation-alerts-generate` y `vacation-alerts-send` |
| Infrastructure | `Persistence/Configurations/VacationAlert*Configuration.cs` | Puente EF a tablas reales |
| Web | `Components/Portals/ControlVacaciones/VacationAlerts.razor` | Pantalla `/control-vacaciones/alertas` |
| Web | `VacationAlertDetailDialog.razor` | Detalle y vista previa del HTML enviado |
| Web | `Components/Portals/GestionMaestros/EndpointRunDialog.razor` | Ejecución manual con *dry-run* |
| Web | `Components/Portals/GestionMaestros/AutomationProcessCatalog.cs` | Descripción de los procesos |
| Mail | `src/Ibr.Application/Mail/*` + `Infrastructure/Mail/GraphMailService.cs` | Envío real con Microsoft Graph |
| API | `src/Ibr.Api/Controllers/MailController.cs` | Prueba genérica de correo (`api/mail/test`) |

Registro en DI: `src/Ibr.Infrastructure/DependencyInjection.cs` (líneas 293–297).

---

## 3. Persistencia, seguimiento y auditoría

Migración base: `db/migrations/52_2026-11-25_vacaciones_alertas.sql`. Tablas:

### `Vacaciones_Alertas` (una fila por período + tipo + aprobador)
Campos relevantes: `Periodo`, `Tipo` (`Riesgo`/`Devengo`), `AprobadorEmployeeID`, `AprobadorEmail`, `AprobadorOriginalEmployeeID`, `AprobadorDesdeEl`, `ReasignadaEl`, `GerenteEmployeeID`, `Etapa`, `Estado`, `DiasRiesgoTotal`, `DiasPlanificados`, `DiasEjecutados`, `DiasDevengoTotal`, `FechaInicio`, `FechaVencePlan`, `FechaVenceEjecucion`, `CerradaEl`, timestamps.  
Índice único: `(Periodo, Tipo, AprobadorEmployeeID)`.

### `Vacaciones_Alertas_Detalle`
`AlertID`, `EmployeeID`, `BossEmployeeIDActual`, `Clasificacion`, `DiasRiesgo`, `DiasDevengo`, `DiasPlanificados`, `DiasEjecutados`, `Estado`.  
Único: `(AlertID, EmployeeID)`.

### `Vacaciones_Notificaciones` (outbox + auditoría)
`AlertID`, `TipoEvento`, `Destinatario`, `CC`, `Asunto`, `CuerpoHtml`, `Estado`, `ProgramadaEl`, `EnviadaEl`, `Intentos`, `ProximoIntentoEl`, `Error`, `ClaveIdempotencia`, `CreatedAt`.  
Único: `ClaveIdempotencia`. Índices por estado/fecha (outbox) y por alerta/fecha.

> **Precisión:** la migración `90_2026-12-07_precision_decimal_vacacional.sql` amplió los días a `decimal(12,4)` en EF (el DDL original era `decimal(10,2)`).

**Estados existentes pero sin uso completo:**
- Alerta: `Abierta`, `EnPlazo`, `Recordatorio`, `Prorroga`, `Escalada`, `Completada`, `SinRespuesta`, `Reasignada`.
- Evento: `Inicial`, `Recordatorio`, `Prorroga`, `Escalamiento`, `Reasignacion`, `Cierre`.
- Detalle: `Pendiente`, `Parcial`, `Planificado`, `Ejecutado`, `Devengo`.

Hoy **solo se crea** `Estado = Abierta`, `Etapa = Planificacion`, `TipoEvento = Inicial`. No hay transiciones posteriores.

---

## 4. Endpoints, jobs y calendario actual

No hay controladores API de alertas. La ejecución es vía el **motor de automatizaciones** (`IntegrationRunner` resuelve el job por `Provider + Code`).

| Job | Código | Cron actual | Zona | AutoRun | Manual | Recovery |
|---|---|---|---|---|---|---|
| Generación | `vacation-alerts-generate` | `0 6 1 * *` (día 1, 06:00) | America/Lima | **0 (apagado)** | 1 | `Latest` |
| Envío | `vacation-alerts-send` | `0 7 * * 1` (lunes, 07:00) | America/Lima | **0 (apagado)** | **0** | `None` |

Origen: `db/migrations/80_2026-12-02_motor_conexiones_automatizaciones.sql` (líneas 152–172).  
Los `Path` (`/alerts/generate`, `/alerts/send`) son metadatos; **no existen endpoints HTTP** con esas rutas.  
`vacation-alerts-send` usa `RecoveryPolicy = None` para no recuperar envíos atrasados.

**Planificador:** `src/Ibr.Web/Services/IntegrationSchedulerService.cs` (BackgroundService con Cronos, hora de Perú, claim atómico por `LastFiredAt`, revalida en SQL antes de ejecutar). Solo ejecuta si `IsEnabled && AutoRunEnabled && CronExpression != null`.

**Situación real:** aunque existe el calendario, está **desactivado**. El envío tampoco es manual por diseño; sumado a `VacationAlerts:EnvioHabilitado = false` (`src/Ibr.Web/appsettings.json`), hoy **no puede salir ningún correo**.

### Calendario funcional actual (calculado en el generador)
En `VacationAlertGenerationService`:
- Alerta de riesgo: `FechaVencePlan = periodo + 10 días` (≈ día 11), `FechaVenceEjecucion = +5 días` (≈ día 16).
- Alerta solo devengo: `FechaVencePlan = periodo + 15 días` (≈ día 16), `FechaVenceEjecucion = +10 días` (≈ día 26).

Esto **no** corresponde al nuevo calendario (15 / 25 / 30; febrero 23 / 28).

---

## 5. Flujo actual de generación y despacho

### 5.1 Generación (`VacationAlertGenerationService.GenerateAsync`)
1. Exige `IImpersonationWriteGuard.EnsureCanWriteAsync` si no es *dry-run*.
2. Carga empleados activos de la empresa 2 (`CompanyId = 2`), usando `BossIdMap ?? BossId`.
3. Carga snapshots de Indicadores: mismo año/mes, `CicloHito = "operativo"`, `VersionCalculo = 1`.
4. Calcula riesgo (`DiasNecesarios`) y devengo (`DiasNecesariosDevengo`); **descarta** colaboradores con ambos ≤ 0.
5. Resuelve el aprobador subiendo por la jerarquía hasta el primer jefe con `AppUser` activo, email corporativo y acceso al portal `ControlVacaciones`. Si no hay, lo reporta en `SinAprobador`.
6. Agrupa por aprobador. Si el grupo tiene algún día de riesgo → `Tipo = Riesgo` (incluye también devengo). Si no → `Tipo = Devengo` y solo incluye colaboradores con devengo > 0.
7. Congela el detalle y calcula estados del colaborador:
   - `Ejecutado` si ejecutados ≥ riesgo,
   - `Planificado` si planificados ≥ riesgo,
   - `Parcial` si planificados o ejecutados > 0,
   - `Pendiente` en otro caso,
   - `Devengo` si no hay riesgo.
8. Idempotente por `(Periodo, Tipo, AprobadorEmployeeID)`. Si ya existe, no duplica.
9. En persistencia crea alerta + detalle + **una** notificación `Inicial` en estado `Pendiente`.

**Cálculo de cumplimiento en este servicio (distinto al de Indicadores):**
- **Planificado** = suma de `Planificacion_Vacaciones.DiasPropuestos` con `FechaFinPropuesta >= inicio del período`. **No filtra** por estado, por borrado lógico (`DeletedAt`) ni por origen (`BukEspejo`/`BukIncorporado`).
- **Ejecutado** = suma de días calendario de `Solicitudes_Vacaciones` con `EndDate >= inicio`, `RequiereAuditoria != true`, `EstadoMapeo != "Corte"` y `Status in (submitted, pre_approved, approved)`, recortando el inicio al período.

> **Hallazgo:** el cálculo de la alerta **no reutiliza** el embudo de `IndicatorFunnelCalculator`. Puede incluir planes borrados o planes espejo, y cuenta como ejecutado estados que el indicador no considera "confirmados" (solo `approved`). Esto puede inflar el avance mostrado al aprobador.

### 5.2 Despacho (`VacationAlertNotificationDispatcher.DispatchAsync`)
- Reclama atómicamente filas `Pendiente` (o `Enviando` vencidas) y vigentes (`ProgramadaEl <= ahora`, no más antiguas que `MaxAgeDias = 7`).
- Solo despacha si la alerta está en estado activo (`Abierta`, `EnPlazo`, `Recordatorio`, `Prorroga`, `Escalada`).
- En *dry-run* devuelve candidatos sin tocar nada.
- Si `EnvioHabilitado = false`, no envía y explica el motivo.
- Envío real con `IMailService` (Graph), `IsHtml = true`; CC separado por `;`/`,`.
- Reintentos: hasta `MaxIntentos` (3), backoff `min(60, 2^intento)` minutos, error truncado a 1000 caracteres.
- Nunca reenvía filas ya `Enviada`.

### 5.3 Lectura/UI
- `VacationAlerts.razor` (`/control-vacaciones/alertas`, `[Authorize]`): lista por período, pestañas Riesgo/Devengo, contadores y vencimientos. Admin/RRHH ven todo; un aprobador solo lo suyo.
- `VacationAlertDetailDialog.razor`: detalle por colaborador y render del `CuerpoHtml` de cada notificación.
- `EndpointRunDialog.razor`: vista previa de generación y de envío antes de ejecutar manualmente.

---

## 6. Determinación del riesgo crítico y alto

La clasificación crítica/alta **no vive en las alertas**, sino en los balances de la matriz (`VacationTeamService` y `VacationTeamDtos`):

- `DaysCritico`: días que vencen **en menos de 3 meses** (`today.AddMonths(3)`).
- `DaysAlerta` ("Alto"): días que vencen **entre 3 y 6 meses** (`today.AddMonths(6)`).
- `Priority` / `PlanningRiskLevel`:
  - `regularizacion`: días vencidos (política Carry) o vencidos sin riesgo vigente (Freeze),
  - `critico`: acumulados por convenio o vencimiento ≤ 3 meses,
  - `alto`: vencimiento > 3 y ≤ 6 meses,
  - `normal`: sin riesgo.
- `RiskLevel` (vencido/critico/alerta/normal) se arma en `ComputeBalanceFromLedger` a partir de `DaysVencido`, `DaysAcumulados`, `DaysCritico`, `DaysAlerta`.
- Reglas compartidas en `src/Ibr.Application/Vacations/VacationNeedRules.cs` (`Overdue`, `Upcoming`, `Gross`, `Pending`).

> **Brecha:** la generación de alertas usa solo `DiasNecesarios > 0`. Para el nuevo "informe de colaboradores con riesgo crítico y alto" habrá que **filtrar por `DaysCritico`/`DaysAlerta` (o `Priority in {critico, alto}`)**, no por el total de días necesarios.

---

## 7. Destinatarios, aprobadores y gerentes

**Resolución actual:**
- **Aprobador:** primer jefe hacia arriba (`BossIdMap ?? BossId`) que tenga `AppUser` activo con `EmailCorporativo` no vacío y `IPortalAccessService.CanAccessAsync(..., ControlVacaciones)`. Si no tiene acceso, sigue subiendo.
- **Correo de destino:** `AppUser.EmailCorporativo` del aprobador (no `Employee.Email`).
- **Gerente:** se resuelve subiendo un nivel más desde el aprobador y se guarda en `GerenteEmployeeID`, pero **no se usa** para enviar ni escalar.
- **Sin aprobador válido:** se devuelve en `SinAprobador` (visible en *dry-run*), no se crea alerta.

**Lo que no existe:**
- No hay aprobadores alternos, delegación ni reasignación (`ReasignadaEl` nunca se escribe).
- No hay escalamiento al gerente (el dato se guarda, pero no se usa).
- No hay destinatarios configurables por proceso.
- Al cese del aprobador/gerente, `BukSyncService` **cancela** notificaciones pendientes/error de sus alertas; no reasigna la alerta.

---

## 8. Plantillas de correo y adjuntos

- **Plantilla:** HTML construido en línea en `VacationAlertGenerationService.BuildBody` (encabezado, resumen de tipo/riesgo/devengo/plazos y tabla de colaboradores). Asunto en `BuildSubject` (`[Vacaciones] Alerta de {tipo} - {Mes Año}`).
- **Sin plantillas por evento:** no hay recordatorio, prórroga, escalamiento, reasignación ni cierre.
- **Sin adjuntos:** el correo de alerta no tiene Excel/PDF. El único transporte con adjunto en el módulo es la comunicación de planificación (`PlanificacionEnvioService` + `PlanificacionEnvioDocumentBuilder`, Excel en memoria vía `MailAttachment`).
- **Render:** la UI muestra el `CuerpoHtml` guardado, por lo que ver exactamente lo enviado ya es posible.

**Reutilizable para el orquestador:** `IMailService`, `MailRequest`/`MailAttachment`, el patrón de vista previa con `PlanificacionEnvioPreviewDto` (destinatario sugerido, dominios autorizados, bloqueo, huella de idempotencia) y `PlanificacionEnvioDocumentBuilder` para generar adjuntos.

---

## 9. Simulación y envío de correos de prueba

| Mecanismo | Existe | Alcance |
|---|---|---|
| *Dry-run* de generación | Sí | `VacationAlertGenerationRequest(DryRun: true)` describe alertas sin escribir |
| *Dry-run* de envío | Sí | `VacationAlertDispatchRequest(DryRun: true)` lista candidatos sin enviar |
| Vista previa en UI | Sí | `EndpointRunDialog` muestra conteos/candidatos |
| Envío de prueba a destinatario específico (alerta) | **No** | No hay servicio ni botón para enviar una alerta a un correo arbitrario |
| Correo de prueba genérico | Sí | `POST api/mail/test` (`MailController`), política `IntegrationsAdmin`, cuerpo fijo sin datos de alerta |

**Conclusión:** para el orquestador hay que **crear** un envío de prueba real de la plantilla de alerta a un destinatario indicado, **sin** contaminar el outbox ni marcar la alerta como enviada (o marcándolo como evento de prueba distinguible).

---

## 10. Dependencias con Indicadores V1, V2 y Ledger

- **Indicadores V1 (operativo):** dependencia directa y única para el alcance de riesgo/devengo. La generación lee `Indicadores_Snapshot_Mensual` con `CicloHito = "operativo"` y `VersionCalculo = 1`. El job `indicators-snapshot` corre a diario 05:00 (migración 94) y actualiza la foto operativa.
- **Ledger (C4 / `Vacaciones_LedgerFinal`):** no se consulta directamente en alertas. Entra **indirectamente** porque el snapshot V1 se calcula desde el ledger/embudo.
- **Indicadores V2 (ciclo trimestral):** **no se usa** en alertas. V2 usa `CicloHito` `apertura/cierre/avance`, `VersionCalculo = 2`, `IndicadorCiclo*`, `IndicatorCycleCalendar` y capturas oficiales el día 5. La alerta ignora todo eso.
- **Planificación y Buk:** la alerta lee directamente `Planificacion_Vacaciones` y `Solicitudes_Vacaciones` (no el snapshot) para medir avance.

> **Riesgo de convivencia:** si el negocio migra el seguimiento gerencial a V2, las alertas seguirán midiendo con V1 operativo y con una fórmula distinta. Hay que decidir la fuente única antes de automatizar envíos.

---

## 11. Brechas frente al nuevo calendario

Nuevo calendario objetivo:

| Momento | Acción esperada | Situación actual |
|---|---|---|
| Día 15 | Informe inicial de riesgo **crítico y alto** | No existe; la generación corre el día 1 y no filtra por crítico/alto |
| Día 25 | Fecha límite de planificación | Los plazos actuales son día 11/16 |
| Día 30 | Fecha límite de registro en Buk | Los plazos actuales son día 16/26 |
| Febrero 23 | Planificación | No existe lógica especial de febrero |
| Febrero 28 | Registro en Buk | No existe lógica especial de febrero |

Además faltan por completo: recordatorios, prórrogas, escalamiento a gerentes, reasignación, cierre y seguimiento del avance entre hitos.

---

## 12. Qué se puede reutilizar vs. qué requiere cambio

### Reutilizable tal cual
- **Entidades y tablas** de alerta/detalle/outbox (sirven de base para el nuevo modelo).
- **Patrón de outbox** con claim atómico, idempotencia y reintentos (`VacationAlertNotificationDispatcher`).
- **Resolución de aprobador** por jerarquía + `AppUser` + acceso al portal.
- **`IMailService`/Graph** y `MailAttachment` para adjuntos.
- **Motor de automatizaciones** (`IntegrationRunner`, `IntegrationSchedulerService`, `IntegrationEndpoints`, `IntegrationRuns`) para jobs, cron y bitácora.
- **Guard de escritura y suplantación** (solo lectura).
- **Pantalla de consulta y detalle** como base del monitor de cumplimiento.
- **Patrón de vista previa con destinatario editable** de `PlanificacionEnvioService`/`EnvioPlanificacionPreviewDialog`.

### Requiere cambio o nuevo desarrollo
1. **Filtro crítico/alto:** generar el informe del día 15 usando `DaysCritico`/`DaysAlerta`/`Priority`, no `DiasNecesarios > 0`.
2. **Calendario:** hitos 15/25/30 y febrero 23/28; reprogramar cron o mover la lógica de fechas al job.
3. **Fórmula de cumplimiento:** decidir fuente única (Indicadores V1/V2 o cálculo directo) y corregir planes borrados/espejo y estados contados.
4. **Eventos y estados:** implementar recordatorio, prórroga, escalamiento, reasignación y cierre; transiciones reales de `Estado`/`Etapa`.
5. **Escalamiento a gerente:** usar `GerenteEmployeeID` (hoy solo almacenado) y definir reglas/asunto/destinatarios.
6. **Plantillas por evento y adjuntos:** separar plantillas y permitir Excel/PDF.
7. **Envío de prueba a destinatario específico** de la alerta, sin efectos en el outbox.
8. **Orquestador en Remuneraciones:** nueva pantalla/servicio bajo `src/Ibr.Web/Components/Portals/Remuneraciones`, con política explícita (p. ej. `PortalPolicies.RemuneracionesAdmin/Write`), monitoreo, visualización de correos, envíos de prueba y advertencias manuales.
9. **Gobierno de envío:** mantener un interruptor global y por proceso, y auditar quién dispara envíos manuales.
10. **Idempotencia por evento:** la clave actual solo cubre el evento `Inicial`; los nuevos eventos necesitan su propia clave.

---

## 13. Hallazgos y riesgos técnicos (sin modificar)

- **Alertas apagadas por triple candado:** `AutoRunEnabled = 0`, `AllowManualRun = 0` en envío y `EnvioHabilitado = false`. Correcto para evitar envíos accidentales, pero impide validar el flujo completo.
- **Cálculo de planificación sin filtros de vigencia:** suma planes con `DeletedAt` no nulo y planes espejo de Buk; puede sobreestimar el avance.
- **Criterio de ejecución distinto a Indicadores:** cuenta `submitted`/`pre_approved` como ejecutado; Indicadores usa `approved` para goce/registro confirmado.
- **Gerente resuelto pero inerte:** se guarda `GerenteEmployeeID` y no se usa para escalar.
- **Estados "de adorno":** `Recordatorio`, `Prorroga`, `Escalada`, `SinRespuesta`, `Reasignada`, `Completada` nunca se asignan.
- **Sin cierre:** no hay proceso que marque alertas completadas ni actualice su avance después de crearse (la foto de detalle queda congelada).
- **Pantalla con `[Authorize]` simple:** la página no declara política específica del portal (a diferencia de la regla de políticas explícitas para endpoints); conviene revisar el control de acceso al construir el orquestador.
- **Correo de prueba genérico:** `api/mail/test` no valida dominio ni contenido de alerta, solo demuestra conectividad de Graph.

---

## 14. Evidencia (archivos revisados)

- `src/Ibr.Domain/Entities/VacationAlert.cs`, `VacationAlertDetail.cs`, `VacationAlertNotification.cs`, `IndicatorSnapshot.cs`, `VacationPlan.cs`, `VacationRequest.cs`
- `src/Ibr.Application/Vacations/Alerts/*`, `Vacations/VacationNeedRules.cs`, `Vacations/VacationTeamDtos.cs`, `Vacations/Indicators/IndicatorQueries.cs`, `IndicatorFunnelCalculator.cs`, `IndicatorCycleCalendar.cs`, `Vacations/Communication/PlanificacionCommunicationDtos.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/*`, `Integrations/VacationAlertJobs.cs`, `Integrations/IndicatorsSnapshotJob.cs`, `Integrations/IntegrationRunner.cs`, `Vacations/PlanificacionEnvioService.cs`, `Vacations/VacationTeamService.cs`, `Buk/BukSyncService.cs`, `Mail/GraphMailService.cs`
- `src/Ibr.Application/Mail/*`, `src/Ibr.Api/Controllers/MailController.cs`
- `src/Ibr.Web/Components/Portals/ControlVacaciones/VacationAlerts.razor`, `VacationAlertDetailDialog.razor`, `Components/Portals/GestionMaestros/EndpointRunDialog.razor`, `AutomationProcessCatalog.cs`, `Components/Shared/IntegrationRunInfo.cs`, `Services/IntegrationSchedulerService.cs`, `appsettings.json`
- `db/migrations/52_2026-11-25_vacaciones_alertas.sql`, `80_2026-12-02_motor_conexiones_automatizaciones.sql`, `81_2026-12-02_clasificacion_procesos_persistida.sql`, `90_2026-12-07_precision_decimal_vacacional.sql`, `93_2026-12-10_indicadores_ciclo_trimestral.sql`, `94_2026-12-11_indicadores_job_ciclo.sql`
- `tests/Ibr.Tests/VacationAlertGenerationServiceTests.cs`

---

## 15. Próximos pasos recomendados (sin implementar aún)

1. **Decisión funcional:** definir fuente de verdad del riesgo (V1 operativo vs V2 ciclo) y la regla exacta de "crítico y alto".
2. **Diseño del modelo de eventos:** hitos 15/25/30 y febrero 23/28, con eventos, destinatarios y plantillas.
3. **Diseño del orquestador:** alcance en Remuneraciones, políticas, permisos, auditoría y envío de prueba.
4. **Plan de migración:** scripts idempotentes en `db/migrations/` solo cuando se autorice; no tocar `Log_Impersonation` ni Indicadores V2.
5. **Pruebas:** extender `VacationAlertGenerationServiceTests` con calendario, filtro crítico/alto, escalamiento y envío de prueba (sin correo real).
