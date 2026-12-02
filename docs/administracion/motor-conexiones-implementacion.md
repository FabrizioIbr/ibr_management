# Motor de Conexiones y Centro de Automatizaciones — Implementación

> Complementa `motor-conexiones-diagnostico-y-propuesta.md`. Se implementó por fases reutilizando
> el planificador y el runner existentes. **No** se ejecutaron migraciones en Azure SQL, **no** se
> modificó Azure, **no** se enviaron correos reales, **no** se ejecutaron sincronizaciones reales y
> **no** se desplegó.

## 1. Qué se implementó

### 1.1 Robustez del planificador

- Se mantiene `IntegrationSchedulerService` como **único** planificador.
- La última ocurrencia reclamada se guarda en `IntegrationEndpoints.LastFiredAt` (persistente), no en
  memoria. Sobrevive reinicios.
- Recuperación **como máximo de una ocurrencia pendiente por endpoint** y por ciclo: se ejecuta una
  vez y `LastFiredAt` avanza a "ahora"; no hay tormenta de ocurrencias históricas.
- `RecoveryPolicy` por proceso:
  - `Latest`: recupera la ocurrencia atrasada más reciente.
  - `None`: descarta el atraso (usado por el envío de correos).
- Claim atómico por `UPDATE ... WHERE LastFiredAt <= referencia`; dos instancias no ejecutan la misma
  ocurrencia.
- Prevención adicional de duplicados con índice único filtrado
  `UX_IntegrationRuns_Running (EndpointID) WHERE Status = 'Running'` y manejo del conflicto en el
  runner.
- Heartbeat en `IntegrationSchedulerHeartbeat` (fila única) con instancia y último tick.
- `CronService.NextRuns` ahora convierte siempre a `America/Lima`; antes usaba `.LocalDateTime` y en
  Azure (UTC) mostraba 5 horas corrida.
- `scripts/deploy.ps1` verifica Always On, número de instancias y el flag global del planificador.

### 1.2 Control administrativo

`IntegrationEndpoint` ahora distingue:

| Campo | Significado |
|---|---|
| `IsEnabled` | Proceso habilitado (ni automático ni manual si está apagado). |
| `AutoRunEnabled` | Ejecución automática habilitada; pausar **conserva** el cron. |
| `AllowManualRun` | Ejecución manual permitida. |
| `CronExpression` | Programación (fuente de verdad del cron). |
| `EffectiveState` (calculado) | Disponibilidad real: activo, en ejecución, solo manual, con error, con observaciones, global detenido, proceso/conexión deshabilitados. |

- Reanudar un proceso pausado mueve `LastFiredAt` a "ahora": no recupera el periodo en pausa.
- El flag global `BackgroundServices:IntegrationScheduler:Enabled` sigue siendo el interruptor
  técnico de emergencia y se muestra como advertencia visible si está apagado.

### 1.3 Resultados de ejecución

- Nuevo estado `PartialSuccess` y contador `Failed` en `IntegrationRuns` (columna y CHECK).
- El runner decide:
  - sin fallos → `Success`;
  - fallos con registros aplicados → `PartialSuccess`;
  - fallos sin registros aplicados → `Failed`.
- `Missing` queda reservado para ausencias del origen, no para errores de procesamiento.
- RunID 57 no se modifica retroactivamente.

### 1.4 Rediseño de `/admin/endpoints`

- La ruta literal `/admin/endpoints` ahora renderiza `AutomationCenter.razor` (CardGrid), con
  prioridad sobre `/admin/{Slug}` (mismo patrón que `/admin/conexiones`).
- Título visible: **Procesos y automatizaciones** (también actualizado en `PortalSections` por el
  script).
- Tarjetas agrupadas/filtradas por: Integraciones externas, Procesos internos y Comunicaciones
  automáticas.
- Cada tarjeta muestra icono, nombre funcional, código técnico, descripción, interruptor automático,
  estado efectivo, frecuencia en lenguaje natural, próxima ejecución en hora Lima, última ejecución
  y resultado, y acciones Configurar / Ejecutar / Historial.
- El historial conserva un `RadzenDataGrid`.

### 1.5 Programación amigable

- Sin programación, cada X minutos, cada X horas, diariamente, varias horas al día, semanalmente,
  mensualmente y cron personalizado.
- Se sigue guardando `CronExpression`; no se agregó un segundo planificador.
- Validación con Cronos y vista de próximas ocurrencias reales.
- La opción "cada X horas" advierte que es "en punto" y no un intervalo exacto desde la última
  ejecución.

### 1.6 Nuevos procesos (desactivados por defecto)

| Código | Tipo | AutoRun | Manual | Recovery | Qué hace |
|---|---|---|---|---|---|
| `vacation-alerts-generate` | Interno | 0 | 1 | `Latest` | Genera alertas y outbox; **no envía**. |
| `vacation-alerts-send` | Comunicación | 0 | 0 | `None` | Despacha el outbox vigente; bloqueado por `VacationAlerts:EnvioHabilitado=false`. |
| `ceses-autosync` | Interno | 0 | 1 | `Latest` | Reutiliza `CesesAutoSyncService`. |

- El despachador de `Vacaciones_Notificaciones` reclama filas de forma atómica, reintenta, evita
  duplicados y no envía alertas cerradas, antiguas ni ya enviadas.
- La ejecución manual de envíos exige vista previa y confirmación explícita.

## 2. Archivos modificados y creados

### Dominio
- `src/Ibr.Domain/Entities/IntegrationEndpoint.cs`
- `src/Ibr.Domain/Entities/IntegrationRun.cs`
- `src/Ibr.Domain/Entities/IntegrationSchedulerHeartbeat.cs` *(nuevo)*

### Aplicación
- `src/Ibr.Application/Integrations/IIntegrationJob.cs`
- `src/Ibr.Application/Integrations/AutomationContracts.cs` *(nuevo)*
- `src/Ibr.Application/Vacations/Alerts/IVacationAlertNotificationDispatcher.cs` *(nuevo)*
- `src/Ibr.Application/Vacations/Alerts/VacationAlertsOptions.cs` *(nuevo)*

### Infraestructura
- `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs`
- `src/Ibr.Infrastructure/Persistence/Configurations/IntegrationEndpointConfiguration.cs`
- `src/Ibr.Infrastructure/Persistence/Configurations/IntegrationRunConfiguration.cs`
- `src/Ibr.Infrastructure/Persistence/Configurations/IntegrationSchedulerHeartbeatConfiguration.cs` *(nuevo)*
- `src/Ibr.Infrastructure/Integrations/IntegrationRunner.cs`
- `src/Ibr.Infrastructure/Integrations/VacationAlertJobs.cs` *(nuevo)*
- `src/Ibr.Infrastructure/Buk/BukJobs.cs`
- `src/Ibr.Infrastructure/Vacations/Alerts/VacationAlertNotificationDispatcher.cs` *(nuevo)*
- `src/Ibr.Infrastructure/DependencyInjection.cs`

### Web
- `src/Ibr.Web/Services/IntegrationSchedulerService.cs`
- `src/Ibr.Web/Services/AutomationAdminService.cs` *(nuevo)*
- `src/Ibr.Web/Services/CronService.cs`
- `src/Ibr.Web/Program.cs`
- `src/Ibr.Web/appsettings.json`
- `src/Ibr.Web/Components/App.razor`
- `src/Ibr.Web/Components/Shared/IntegrationRunInfo.cs`
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationCenter.razor` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationProcessCatalog.cs` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationUi.cs` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/EndpointConfigDialog.razor` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/EndpointRunDialog.razor` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/EndpointHistoryDialog.razor` *(nuevo)*
- `src/Ibr.Web/Components/Portals/GestionMaestros/ScheduleEditor.razor` *(nuevo)*
- `src/Ibr.Web/wwwroot/css/automation.css` *(nuevo)*

### Scripts, migración y pruebas
- `scripts/deploy.ps1`
- `db/migrations/80_2026-12-02_motor_conexiones_automatizaciones.sql` *(nuevo)*
- `tests/Ibr.Tests/AutomationEngineTests.cs` *(nuevo)*
- `tests/Ibr.Tests/VacationAlertGenerationServiceTests.cs`
- `tests/Ibr.Tests/ImpersonationWriteArchitectureTests.cs`

## 3. Script SQL

`db/migrations/80_2026-12-02_motor_conexiones_automatizaciones.sql` (idempotente):

1. Agrega `AutoRunEnabled`, `RecoveryPolicy` y `LastFiredAt` a `IntegrationEndpoints`.
2. Inicializa `AutoRunEnabled = 1` si hay cron y `0` si no, solo la primera vez que agrega la columna.
3. Agrega `Failed` a `IntegrationRuns` y actualiza el CHECK con `PartialSuccess`.
4. Cierra duplicados `Running` y crea el índice único filtrado.
5. Crea `IntegrationSchedulerHeartbeat`.
6. Renombra la sección del portal a "Procesos y automatizaciones".
7. Inserta los tres procesos nuevos con `AutoRunEnabled = 0`; el envío además con `AllowManualRun = 0`.

**No ejecutar en Azure SQL sin autorización.**

## 4. Pruebas

Comandos ejecutados:

```powershell
dotnet build Ibr.Management.slnx -c Release
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj -c Release --no-build
```

Resultado Release:

- **0 errores**, **0 advertencias**.
- **679 pruebas superadas**, **6 omitidas**, **0 fallidas** (685 en total).

Cobertura nueva relevante (`AutomationEngineTests` y `VacationAlertGenerationServiceTests`):

- Recuperación de una ocurrencia perdida y no repetición en el siguiente ciclo.
- Reinicio tras una ejecución exitosa sin duplicar.
- Política `None` descarta atrasos sin ejecutar.
- `AutoRunEnabled=false` no ejecuta ni recupera.
- Ejecución manual disponible con automatización pausada.
- Pausa conserva el cron y reactivación no recupera el periodo en pausa.
- Estado global detenido expuesto en el resumen.
- `PartialSuccess` con éxitos y fallos; `Failed` sin éxitos.
- Índice único: dos corridas `Running` del mismo endpoint no se aceptan.
- Cron mostrado en hora de Perú.
- Despachador: vista previa sin envío, bloqueo con envío apagado, envío único, no reenvío y
  exclusión de alertas cerradas/antiguas.

## 5. Evidencia de interfaz

No se adjuntan capturas porque la aplicación real requiere SQL Server/Azure y autenticación. La
evidencia en código es:

- `AutomationCenter.razor`: CardGrid, filtros, KPIs, banner del planificador, acciones.
- `ScheduleEditor.razor`: programación amigable y próximas ocurrencias en Lima.
- `EndpointRunDialog.razor`: lenguaje empresarial, vista previa de alertas, confirmación de envíos.
- `EndpointHistoryDialog.razor`: DataGrid de historial con estado, conteos y fallidos.
- `automation.css`: estilos del centro y diálogos.

Validación visual sugerida (con datos de prueba):
1. Abrir `/admin/endpoints` y verificar las tres categorías y los KPIs.
2. Pausar una tarjeta: el cron debe permanecer y la próxima ejecución debe mostrarse como "Pausado".
3. Reactivar: `LastFiredAt` debe quedar en la hora de reactivación.
4. Abrir Historial y comprobar `PartialSuccess` y la columna de fallidos.
5. Abrir Ejecutar en `vacation-alerts-send`: debe mostrar la vista previa y exigir confirmación.

## 6. Configuración recomendada de producción

| Variable | Valor | Motivo |
|---|---|---|
| `BackgroundServices__IntegrationScheduler__Enabled` | `true` | Planificador activo. |
| `BackgroundServices__StaleIntegrationRunsCleanup__Enabled` | `true` | Cierra corridas huérfanas al arrancar. |
| `VacationAlerts__EnvioHabilitado` | `false` hasta validar | Evita envíos reales. |
| `VacationAlerts__MaxIntentos` | `3` | Reintentos del outbox. |
| `VacationAlerts__MaxAgeDias` | `7` | No despacha notificaciones antiguas. |
| `CesesAutoSync__Enabled` | `false` hasta activar | El servicio respeta este flag. |
| `CesesNotificaciones__EnvioAutomaticoHabilitado` | `false` | Sin despachador de ceses todavía. |
| App Service **Always On** | Activado | El cron vive en el proceso web. |
| Instancias | 1 recomendada | El claim atómico protege, pero una instancia simplifica. |

`deploy.ps1` ahora marca BLOCK si Always On está apagado y WARN si hay más de una instancia o si el
planificador global está detenido.

## 7. Procedimiento de validación y activación

### 7.1 Antes de desplegar
1. Revisar y aprobar el script 80.
2. Ejecutarlo manualmente en el entorno objetivo (no lo hace la app).
3. Verificar que los endpoints existentes conservaron cron e `IsEnabled`.
4. Confirmar que `AutoRunEnabled` quedó en 1 para los programados y 0 para los solo manuales.

### 7.2 Despliegue
1. Publicar el artefacto Release.
2. Confirmar `BackgroundServices__IntegrationScheduler__Enabled=true` y Always On.
3. Abrir `/admin/endpoints`: debe verse "Procesos y automatizaciones" y el latido activo.

### 7.3 Validación funcional
1. Ejecutar manualmente un proceso seguro (p. ej. `companies`) y verificar la corrida.
2. Confirmar que los procesos de sincronización actuales siguen funcionando.
3. Probar pausa/reactivación y verificar que no se recupera el periodo de pausa.
4. Reiniciar la app después de una ocurrencia perdida de prueba y confirmar una sola recuperación.
5. Verificar `PartialSuccess` con un job de prueba con fallos.

### 7.4 Activación de comunicaciones
1. Generar alertas manualmente con `vacation-alerts-generate` (no envía correos).
2. Revisar destinatarios y contenido en la vista previa.
3. Validar reglas de negocio y autorización empresarial.
4. Recién entonces definir `VacationAlerts__EnvioHabilitado=true`.
5. Habilitar `AllowManualRun` y/o `AutoRunEnabled` del endpoint `vacation-alerts-send`.
6. Ejecutar una prueba controlada y revisar `Vacaciones_Notificaciones`.

### 7.5 Activación de ceses
1. Definir `CesesAutoSync__Enabled=true`.
2. Habilitar `AutoRunEnabled` del endpoint `ceses-autosync`.
3. Validar el primer lote y el historial.

## 8. Limitaciones y notas

- La recuperación consume la ocurrencia antes de ejecutar: si el job falla, se reintenta en la
  siguiente ocurrencia programada, no en el mismo ciclo. Es intencional para evitar tormentas.
- `LastFiredAt` de endpoints existentes queda `NULL` tras la migración; el primer ciclo lo ancla en
  "ahora" y no dispara el histórico.
- El planificador sigue dentro del proceso web; con varias instancias el claim y el índice único
  evitan duplicados, pero se recomienda una instancia o un lock distribuido si se escala.
- No se implementaron procesos compuestos ni Zoho Inventory.
- No se modificaron fórmulas vacacionales ni la política Carry/Freeze.
