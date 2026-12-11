# Fase 2 — Orquestador de alertas vacacionales en Remuneraciones

**Corte:** 2026-12-12  
**Alcance:** sección centralizada «Gestión de alertas vacacionales» con seguimiento, notificaciones, simulador y configuración. No se habilitaron envíos automáticos, no se modificó Indicadores V2 y no se ejecutaron migraciones en producción.

---

## 1. Validación previa

### 1.1 Equivalencia del motor de riesgo

Se agregó `tests/Ibr.Tests/VacationAlertRiskCalculatorEquivalenceTests.cs`. Compara, sobre el mismo ledger V2, los días de riesgo de `VacationAlertRiskCalculator` contra `VacationTeamService.GetBalancesAsync` para las políticas **Carry** y **Freeze**.

Cubre:

- críticos y altos;
- vencidos de `Legales` y `Legales_Vencidas`;
- acumulados protegidos;
- truncas;
- regla «si existe `Legales_Vencidas`, la deuda vencida sale de esa bolsa; si no, de `ExpiredDays` de `Legales`».

Resultado: **2 pruebas superadas**. El cálculo de alertas queda alineado con el motor de Planificación; no se creó un segundo motor paralelo.

### 1.2 Colaboradores bloqueados

- El reporte de generación continúa aislando los bloqueos por aprobador.
- El orquestador muestra el bloqueo como observación del colaborador y del aprobador correspondiente.
- Un bloqueo ajeno **no** impide ver el informe completo de otro aprobador.
- Pruebas: `A_blocked_employee_of_another_approver_does_not_hide_a_complete_report` y `Follow_up_preserves_the_frozen_need_and_updates_current_progress`.

### 1.3 Integridad del informe

El seguimiento agrega observaciones sin ocultar diferencias:

- necesidad actual distinta de la comunicada (sin cambiar el denominador original);
- riesgo actual en cero;
- colaborador inactivo;
- cambio de jefe;
- ausencia de cobertura;
- ledger bloqueado.

### 1.4 Migración 95 revisada

`db/migrations/95_2026-12-12_alertas_calendario_simulador.sql`:

- mantiene el cron de generación en día 15 y `AutoRunEnabled = 0`;
- publica la sección centralizada `/remuneraciones/gestion-alertas`;
- si la versión anterior creó `/remuneraciones/alertas-simulador`, la reubica;
- si por una ejecución previa coexistieran ambas rutas, desactiva la antigua;
- usa solo columnas existentes (`IntegrationEndpoints`, `PortalSections`, `Portals.Code`);
- es idempotente y transaccional; no borra datos ni toca tablas de alertas.

### 1.5 Consultas para equipos numerosos

`tests/Ibr.Tests/VacationAlertOrchestratorServiceTests.cs` incluye una prueba con 40 colaboradores adicionales y un interceptor de comandos. El seguimiento se resuelve con un número acotado de consultas consistentes (alertas, detalles, ledger, planes y solicitudes en bloque), no una consulta por colaborador.

Resultado: la prueba exige **≤ 12 comandos** para el equipo numeroso y pasa.

---

## 2. Interfaz centralizada

Ruta: `/remuneraciones/gestion-alertas`  
Componente: `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesGestionAlertas.razor`  
Política: `PortalPolicies.RemuneracionesAdmin`.

Cuatro pestañas:

1. **Seguimiento**
2. **Notificaciones**
3. **Simulador**
4. **Configuración**

El simulador de la Fase 1 se extrajo a `Components/AlertasSimuladorPanel.razor` y se reutiliza dentro de la pestaña. La ruta anterior `/remuneraciones/alertas-simulador` redirige a la sección centralizada con `?tab=simulador`; no hay duplicación de página ni de servicio.

---

## 3. Seguimiento

Servicio: `IVacationAlertOrchestratorService` / `VacationAlertOrchestratorService`.

Muestra:

- período evaluado y selector de períodos con alertas de riesgo;
- calendario de hitos del período;
- aprobadores responsables;
- colaboradores con clasificación congelada (crítico, alto, regularización);
- necesidad inicial congelada;
- planificación válida actual;
- registro en Buk actual;
- aprobación en Buk actual;
- pendiente y porcentajes de cumplimiento;
- observaciones por aprobador y por colaborador.

Cada aprobador se puede expandir para ver su equipo. El detalle por empleado incluye los vencimientos actuales, pero **no** reemplaza la necesidad comunicada: el numerador de cumplimiento sigue siendo la necesidad congelada en la alerta oficial.

Diseño sin N+1:

- una carga de alertas y detalles con `AsSplitQuery`;
- una carga masiva del ledger V2;
- una carga masiva de planes;
- una carga masiva de solicitudes;
- cálculo en memoria por colaborador.

---

## 4. Notificaciones

Muestra el historial de `Vacaciones_Notificaciones` con:

- período, aprobador, destinatario, CC, tipo de evento, estado, asunto, intentos y error;
- previsualización del HTML original;
- filtros por período, tipo y estado.

Recordatorios manuales:

- `PrepareReminderAsync` construye el correo de recordatorio con el avance actual y una nota con la necesidad original;
- `QueueReminderAsync` lo guarda en el outbox con `TipoEvento = Recordatorio`, estado `Pendiente` y clave de idempotencia por período/aprobador/día;
- no se envía automáticamente;
- si ya existe el recordatorio del día, devuelve el existente (`YaExiste = true`) y no duplica.

Pruebas de notificación:

- `SendNotificationTestAsync` prueba una notificación histórica;
- `SendReminderTestAsync` prueba un recordatorio aún no guardado;
- ambas envían solo a un destinatario autorizado, sin CC/BCC, con asunto `[PRUEBA]` y banner de prueba;
- no modifican el estado de la notificación ni marcan envíos;
- usan la misma política de dominios del simulador (`VacationAlerts:DominiosAutorizados`).

Trazabilidad y autorización:

- la página exige `RemuneracionesAdmin`;
- la preparación del recordatorio y los envíos de prueba usan `IImpersonationWriteGuard` (denegados bajo suplantación);
- cada acción deja un evento estructurado con actor, alerta, aprobador, destinatario y asunto.

---

## 5. Simulador

Se reutiliza el servicio `IVacationAlertSimulationService` de la Fase 1. El panel permite:

- seleccionar aprobador;
- generar el informe del día 15 con datos reales;
- ver colaboradores, días y correo completo;
- ver destinatarios originales;
- cambiar solo el destinatario de prueba;
- enviar únicamente al dominio autorizado, sin CC/BCC y con asunto `[PRUEBA]`.

No crea alertas, no altera fechas, no marca notificaciones y no activa el despacho automático.

---

## 6. Configuración

Muestra en solo lectura:

- calendario vigente: informe día 15, planificación día 25, registro día 30; febrero 23 y 28; zona `America/Lima`;
- interruptores: envío real (`EnvioHabilitado`), envío de prueba, reintentos, antigüedad, lote y dominios autorizados;
- estado de los procesos `vacation-alerts-generate` y `vacation-alerts-send`: cron, zona, habilitado, automático, manual, recuperación y última ejecución.

Los envíos automáticos permanecen deshabilitados (`EnvioHabilitado = false`, `AutoRunEnabled = 0`).

---

## 7. Archivos principales

### Application

- `src/Ibr.Application/Vacations/Alerts/VacationAlertOrchestratorContracts.cs`
- `src/Ibr.Application/Vacations/Alerts/VacationAlertRiskCalculator.cs` (reglas de vencidos alineadas con Planificación)
- `src/Ibr.Application/Vacations/Alerts/VacationAlertSimulationContracts.cs`

### Infrastructure

- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertOrchestratorService.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertEmailBuilder.cs` (recordatorios y banner de prueba)
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertTestRecipientPolicy.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertSimulationService.cs`
- `src/Ibr.Infrastructure/DependencyInjection.cs`

### Web

- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesGestionAlertas.razor`
- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesGestionAlertas.razor.css`
- `src/Ibr.Web/Components/Portals/Remuneraciones/Components/AlertasSimuladorPanel.razor`
- `src/Ibr.Web/Components/Portals/Remuneraciones/Components/AlertasSimuladorPanel.razor.css`
- `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesAlertasSimulador.razor` (redirección)

### Base de datos

- `db/migrations/95_2026-12-12_alertas_calendario_simulador.sql` (revisada y ajustada)

### Pruebas

- `tests/Ibr.Tests/VacationAlertRiskCalculatorEquivalenceTests.cs`
- `tests/Ibr.Tests/VacationAlertOrchestratorServiceTests.cs`
- `tests/Ibr.Tests/VacationAlertRiskCalculatorTests.cs`
- `tests/Ibr.Tests/VacationAlertGenerationServiceTests.cs`
- `tests/Ibr.Tests/VacationAlertCalendarTests.cs`

---

## 8. Validación ejecutada

```powershell
dotnet build Ibr.Management.slnx --no-restore
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-build --filter "FullyQualifiedName~VacationAlert"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-build --filter "FullyQualifiedName~VacationAlert|FullyQualifiedName~PlanningCoveragePolicyTests|FullyQualifiedName~VacationDashboardClassificationTests|FullyQualifiedName~OfficialV2PlanningLedgerReaderTests|FullyQualifiedName~PlanificacionCommunicationTests|FullyQualifiedName~PortalDependencyArchitectureTests|FullyQualifiedName~IndicatorFunnelTests"
```

Resultado: **136 pruebas superadas, 0 fallidas** en el conjunto focalizado. El build completo queda en **0 errores y 0 advertencias**.

No se enviaron correos reales. Las pruebas de notificación usan `IMailService` falso.

---

## 9. Límites de esta fase

No implementado todavía:

- escalamiento automático a gerentes;
- prórrogas automáticas;
- reasignación de alertas;
- cierre definitivo;
- envío real automático de recordatorios;
- edición de la configuración desde la UI (se muestra en solo lectura).

Los recordatorios manuales quedan en cola `Pendiente` y el despacho automático sigue apagado. La necesidad original de la alerta no se modifica en ninguna vista de la Fase 2.
