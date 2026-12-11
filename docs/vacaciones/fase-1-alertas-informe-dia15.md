# Fase 1 — Informe inicial del día 15 y simulador de alertas

**Corte:** 2026-12-12  
**Alcance:** implementación de la primera fase del rediseño de alertas vacacionales. No se activaron envíos automáticos reales, no se desplegó a producción y las pruebas no envían correos reales.

---

## 1. Objetivo cumplido

Se reemplazó la generación de alertas basada en snapshots operativos de Indicadores V1 por un informe que se calcula directamente desde el **Ledger V2 vigente**, sin depender de un ciclo oficial de Indicadores V2.

El informe:

- Se emite el **día 15** de cada mes (regla centralizada).
- Incluye colaboradores con riesgo **crítico**, **alto**, **vencido/regularización** y **acumulados protegidos**.
- No genera alertas independientes por devengo.
- Congela la necesidad comunicada en `Vacaciones_Alertas` y `Vacaciones_Alertas_Detalle`.
- Informa explícitamente cuando el ledger está bloqueado y marca el informe como **no definitivo**.

Además se creó un **simulador en el Portal de Remuneraciones** que genera el informe con datos reales en cualquier fecha, muestra el correo completo y permite enviar una copia de prueba a un destinatario autorizado sin crear alertas oficiales.

---

## 2. Calendario centralizado

Archivo: `src/Ibr.Application/Vacations/Alerts/VacationAlertCalendar.cs`.

| Hito | Regla general | Febrero |
|---|---|---|
| Informe inicial | día 15 | día 15 |
| Límite de planificación | día 25 | día 23 |
| Límite de registro en Buk | día 30 | día 28 |
| Zona horaria | `America/Lima` | `America/Lima` |

La fecha efectiva se obtiene con `clock.PeruToday()`. La generación usa el período del mes consultado y el calendario para `FechaVencePlan` y `FechaVenceEjecucion`.

Pruebas: `tests/Ibr.Tests/VacationAlertCalendarTests.cs`.

---

## 3. Motor de riesgo y cobertura

### 3.1 Fuente de datos

`VacationAlertReportBuilder` (`src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertReportBuilder.cs`):

- Carga empleados activos de la empresa 2.
- Carga el ledger con `IPlanningLedgerReader` (implementación oficial `OfficialV2PlanningLedgerReader`).
- Carga `Planificacion_Vacaciones` con `DeletedAt == null` y `FechaFinPropuesta >= hoy`.
- Carga `Solicitudes_Vacaciones` con `VacationId > 0`, `EndDate >= hoy` y sin auditoría pendiente.
- No lee `Indicadores_Snapshot_Mensual` ni exige `CicloHito`/`VersionCalculo` de Indicadores V2.

### 3.2 Reglas de riesgo

`VacationAlertRiskCalculator` (`src/Ibr.Application/Vacations/Alerts/VacationAlertRiskCalculator.cs`):

- **Crítico:** vencimiento dentro de los próximos 3 meses.
- **Alto:** vencimiento entre 3 y 6 meses.
- **Regularización:** tramos `Legales_Vencidas` y días `Legales` ya vencidos.
- **Acumulado protegido:** `Legales_Acumuladas` y la parte rescatada por convenio de `Legales_Vencidas`.
- **Truncas:** se excluyen de la necesidad de planificación.
- **Saldo sin vencimiento:** no entra al informe.
- La política mensual **Carry/Freeze** se informa explícitamente en el correo y en el simulador. Los vencidos se muestran como obligación para no ocultar deuda; la política indica si aún son regularizables o están congelados.
- Los tramos protegidos se pueden cubrir con un plan/solicitud aunque su fecha ya haya pasado; los tramos críticos/altos solo se cubren si el plan/solicitud cae antes del vencimiento (FIFO).

### 3.3 Reglas de cobertura

- Se excluyen planes con `DeletedAt != null`, estados cerrados y planes espejo (`BukEspejo`).
- Se deduplican planes con idénticas fechas y solicitudes con idénticas fechas.
- La cobertura se reparte contra los tramos de riesgo con el mismo FIFO del motor (`FifoPool`), respetando vencimientos.
- Se diferencia:
  - **Planificación válida:** planes locales/incorporados que cubren riesgo.
  - **Registrado en Buk:** solicitudes vigentes, incluidas `submitted` y `pre_approved`.
  - **Aprobado en Buk:** solo solicitudes `approved`.
- La **cobertura única** usa la unión de planes y solicitudes, por lo que un plan vinculado a una solicitud no cuenta dos veces.
- La cobertura se recorta desde la fecha de corte: una solicitud anterior a la fecha del informe no cubre riesgo futuro.

Pruebas: `tests/Ibr.Tests/VacationAlertRiskCalculatorTests.cs`.

---

## 4. Generación y persistencia

`VacationAlertGenerationService`:

- Reutiliza las entidades y tablas existentes (`Vacaciones_Alertas`, `Vacaciones_Alertas_Detalle`, `Vacaciones_Notificaciones`).
- Solo crea alertas de tipo `Riesgo`.
- Usa `FechaVencePlan = calendario.FechaLimitePlanificacion` y `FechaVenceEjecucion = calendario.FechaLimiteRegistroBuk`.
- Congela en la alerta y el detalle:
  - días de riesgo,
  - planificación válida,
  - registro en Buk.
- El estado del detalle se resume como `Pendiente`, `Parcial` o `Ejecutado`.
- Crea la notificación `Inicial` en estado `Pendiente`; **no envía**.
- Es idempotente por `(Período, Riesgo, Aprobador)`.
- Reporta en el resultado:
  - `SinAprobador`: colaboradores en riesgo sin jefe con acceso.
  - `Bloqueados`: colaboradores con ledger bloqueado.
  - `InformeCompleto = false` si existe cualquiera de los dos casos.

Los estados históricos de devengo se conservan. La generación nueva no crea devengo.

---

## 5. Simulador en Remuneraciones

Página: `/remuneraciones/alertas-simulador`  
Componente: `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesAlertasSimulador.razor`  
Política: `[Authorize(Policy = PortalPolicies.RemuneracionesAdmin)]`.

Servicio: `VacationAlertSimulationService` (`IVacationAlertSimulationService`).

Permite:

- Seleccionar un aprobador real resuelto por la jerarquía y el acceso al portal.
- Generar el informe del día 15 con datos reales en cualquier fecha.
- Ver colaboradores, días de riesgo, vencidos, acumulados, críticos, altos, planificado, registrado, aprobado y pendiente.
- Ver el detalle por período vacacional.
- Ver el correo completo tal como se enviaría.
- Ver los destinatarios originales y los CC/BCC originales (hoy no hay CC/BCC configurados).
- Cambiar **solo** el destinatario de prueba.
- Enviar únicamente al destinatario de prueba autorizado.
- El asunto se marca como `[PRUEBA]`, el cuerpo muestra un banner `CORREO DE PRUEBA` y se eliminan CC/BCC.

Garantías:

- No crea alertas oficiales.
- No altera fechas.
- No marca notificaciones como enviadas.
- No activa el despacho automático.
- Solo acepta dominios configurados en `VacationAlerts:DominiosAutorizados`.
- El envío de prueba se puede apagar con `VacationAlerts:PermitirEnvioPrueba=false`.
- El envío real automático sigue apagado (`VacationAlerts:EnvioHabilitado=false` y `AutoRunEnabled=0`).

Auditoría: se registra un evento estructurado con `ActorUserId`, aprobador, destinatario, asunto y la marca de que no se crearon alertas ni se activó el despacho automático.

Pruebas: `tests/Ibr.Tests/VacationAlertGenerationServiceTests.cs` (incluye simulación y envío de prueba con `IMailService` falso).

---

## 6. Migración incremental

Archivo: `db/migrations/95_2026-12-12_alertas_calendario_simulador.sql`.

Justificación:

1. El cron de `vacation-alerts-generate` cambia de día 1 a **día 15 a las 06:00 America/Lima**. Se mantiene `AutoRunEnabled = 0`: la migración no activa la ejecución automática.
2. Se publica la sección del simulador en `PortalSections` bajo el portal `remuneraciones`, porque el menú se alimenta de la base de datos.

No modifica tablas de alertas, snapshots de Indicadores V2 ni migraciones históricas. Es idempotente y transaccional.

### Compatibilidad con SQL Server y reintentos

- La generación no abre transacciones explícitas: escribe alerta, detalle y notificación en un solo `SaveChangesAsync`. Por eso no hay una transacción manual que interfiera con `EnableRetryOnFailure`.
- El simulador no escribe en la base de datos.
- La migración usa SQL estándar de SQL Server (`UPDATE`, `INSERT ... SELECT`, `OBJECT_ID`, `SYSUTCDATETIME`) y es idempotente.
- Las consultas nuevas usan EF Core con `Contains` sobre listas de IDs y filtros compatibles con SQL Server; las pruebas focalizadas se ejecutaron sobre SQLite en memoria.


---

## 7. Archivos principales

### Application

- `src/Ibr.Application/Vacations/Alerts/VacationAlertCalendar.cs`
- `src/Ibr.Application/Vacations/Alerts/VacationAlertRiskModels.cs`
- `src/Ibr.Application/Vacations/Alerts/VacationAlertRiskCalculator.cs`
- `src/Ibr.Application/Vacations/Alerts/VacationAlertSimulationContracts.cs`
- `src/Ibr.Application/Vacations/Alerts/VacationAlertsOptions.cs`
- `src/Ibr.Application/Vacations/Alerts/IVacationAlertGenerationService.cs`

### Infrastructure

- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertReports.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertReportBuilder.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertEmailBuilder.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertGenerationService.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertSimulationService.cs`
- `src/Ibr.Infrastructure/DependencyInjection.cs`

### Web

- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesAlertasSimulador.razor`
- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesAlertasSimulador.razor.css`
- `src/Ibr.Web/Components/Portals/ControlVacaciones/VacationAlerts.razor` (etiqueta “Registrado Buk”)
- `src/Ibr.Web/Components/Portals/ControlVacaciones/VacationAlertDetailDialog.razor` (etiqueta “Registrado Buk”)
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationProcessCatalog.cs`
- `src/Ibr.Web/Components/Shared/IntegrationRunInfo.cs`
- `src/Ibr.Web/appsettings.json`

### Base de datos

- `db/migrations/95_2026-12-12_alertas_calendario_simulador.sql`

### Pruebas

- `tests/Ibr.Tests/VacationAlertCalendarTests.cs`
- `tests/Ibr.Tests/VacationAlertRiskCalculatorTests.cs`
- `tests/Ibr.Tests/VacationAlertGenerationServiceTests.cs`

---

## 8. Validación ejecutada

Compilación:

```powershell
dotnet build src/Ibr.Web/Ibr.Web.csproj --no-restore
dotnet build tests/Ibr.Tests/Ibr.Tests.csproj --no-restore
```

Pruebas focalizadas:

```powershell
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-build --filter "FullyQualifiedName~VacationAlert"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-build --filter "FullyQualifiedName~VacationAlert|FullyQualifiedName~PlanningCoveragePolicyTests|FullyQualifiedName~VacationDashboardClassificationTests|FullyQualifiedName~OfficialV2PlanningLedgerReaderTests|FullyQualifiedName~PlanificacionCommunicationTests|FullyQualifiedName~PortalDependencyArchitectureTests|FullyQualifiedName~IndicatorFunnelTests"
```

Resultado: **126 pruebas superadas, 0 fallidas** en el conjunto focalizado.

No se enviaron correos reales. Las pruebas usan un `IMailService` falso.

---

## 9. Límites de esta fase

No implementado todavía:

- Recordatorios automáticos.
- Prórrogas.
- Escalamiento automático a gerentes.
- Reasignación.
- Cierre definitivo.
- Adjuntos en el correo de alerta.
- Persistencia separada de días aprobados (el correo y el simulador los muestran; la tabla conserva planificado y registrado en los campos existentes).
- Envío real automático de alertas.

Estos puntos quedan para las siguientes fases, manteniendo el outbox y las entidades actuales como base.

---

## 10. Notas operativas

- El proceso `vacation-alerts-generate` queda programado para el día 15 a las 06:00 America/Lima, pero con `AutoRunEnabled = 0`. Para ejecutarlo manualmente, usar la pantalla de procesos y confirmar la vista previa.
- `vacation-alerts-send` sigue con `AllowManualRun = 0` y `AutoRunEnabled = 0`; no se habilitó el despacho automático.
- El simulador requiere el rol más alto de Remuneraciones (`PortalPolicies.RemuneracionesAdmin`).
- Si se desea deshabilitar el envío de prueba, configurar `VacationAlerts:PermitirEnvioPrueba=false`.
- Si un colaborador aparece como bloqueado, no se presenta su caso como definitivo hasta regularizar su ledger oficial.
