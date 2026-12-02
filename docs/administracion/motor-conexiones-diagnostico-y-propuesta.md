# Motor de Conexiones — Diagnóstico y propuesta

> Documento de análisis. No se modificó código, no se ejecutaron endpoints, no se enviaron correos
> ni se tocó Azure. Fecha: 2026-12-02.

## 1. Diagnóstico del planificador y del Cron en Azure

### 1.1 Cómo funciona hoy

- `IntegrationSchedulerService` es un `BackgroundService` que vive **dentro del proceso web**
  (`src/Ibr.Web/Program.cs:76-86`). Cada minuto consulta endpoints con `IsEnabled`, cron no nulo y
  conexión habilitada, e invoca `IIntegrationRunner` (`IntegrationSchedulerService.cs:75-118`).
- El cron se interpreta con Cronos en `TimeZoneId` (por defecto `America/Lima`) y cae al id de
  Windows si el sistema no conoce el id IANA (`IntegrationSchedulerService.cs:157-168`).
- `IntegrationRunner` crea la corrida `Running`, resuelve el job por `Provider + Code`, ejecuta y
  cierra `Success`/`Failed` (`IntegrationRunner.cs:36-99`).

### 1.2 Por qué no se registran ejecuciones Cron en Azure

No hay evidencia en código de que el cron esté roto en sí. Las causas más probables, en orden:

1. **La app se descarga por inactividad (Always On desactivado).** Un `BackgroundService` solo corre
   mientras la instancia está viva. Si App Service descarga el proceso de noche, el tick de las
   03:00/05:00 nunca ocurre. Las ejecuciones manuales funcionan porque el request despierta la app.
   `scripts/deploy.ps1` **no verifica ni activa Always On**; solo informa el valor del flag del
   scheduler (`deploy.ps1:348-357`).
2. **No hay recuperación de ocurrencias perdidas.** `_lastFired` es un diccionario en memoria. En el
   primer ciclo solo guarda `now` y devuelve `false` (`IntegrationSchedulerService.cs:144-148`). Si
   la app arranca después de la hora programada, o se reinicia por despliegue/reciclaje, esa
   ocurrencia se pierde y **no se recupera**. Con reinicios frecuentes el cron puede no dispararse
   nunca aunque el endpoint esté "habilitado".
3. **Se asume una sola instancia.** `_lastFired` es local al proceso. Con scale-out cada instancia
   decide por su cuenta; el chequeo de `Running` evita el duplicado pero hace fallar la segunda
   corrida. No explica "cero ejecuciones", pero sí duplicados/fallos si hay más de una instancia.
4. **Visibilidad operativa insuficiente.** No existe "último tick del planificador" ni un estado
   global visible en `/admin/endpoints`; si el flag `BackgroundServices:IntegrationScheduler:Enabled`
   está en `false` (app setting o Key Vault), la UI no lo advierte.
5. **Zona horaria de la vista previa.** `CronService.NextRuns` rotula "hora de Perú" pero usa
   `.LocalDateTime` (`src/Ibr.Web/Services/CronService.cs:97-103`). En Azure (UTC por defecto) la
   vista previa se muestra 5 horas corrida. El planificador sí interpreta bien la zona; la UI no.

Conclusión: el fallo es **de host/configuración + ausencia de catch-up**, no del parser cron. Antes
de tocar código hay que confirmar en Azure: Always On, número de instancias, valor efectivo de
`BackgroundServices__IntegrationScheduler__Enabled`, hora del último reinicio y logs del planificador.

### 1.3 RunID 57: "Success" con 55 colaboradores fallidos

Es un comportamiento del contrato actual:

- `BukVacationsJob` resume los fallos en `Notes` y **retorna normalmente**
  (`src/Ibr.Infrastructure/Buk/BukJobs.cs:118-135`).
- `IntegrationRunner` marca `Success` salvo que el job lance excepción
  (`IntegrationRunner.cs:80-98`).
- `VacationSyncResult.Failed` no se mapea a ningún contador de la corrida
  (`src/Ibr.Application/Buk/VacationSyncResult.cs:9-15`); incluso `Failed` se pierde en la bitácora.

Recomendación: incorporar el concepto de **éxito parcial**. Opciones:
- Sin cambio de esquema: mapear `Failed` a `Missing` y dejar el detalle en `ErrorMessage`, pero el
  estado seguiría siendo `Success` (insuficiente).
- Recomendada: añadir `Failed` al resultado del job y un estado `PartialSuccess` al CHECK de
  `IntegrationRuns` (requiere script en `db/migrations/` y autorización).
- Alternativa conservadora: si `Failed > 0`, cerrar como `Failed` conservando los conteos parciales.
  Es menos informativo pero evita falsos positivos verdes.

## 2. Inventario real de procesos y endpoints

### 2.1 Integraciones externas / jobs registrados

| Job (`Provider + Code`) | Endpoint en BD | Programación | Manual | Qué modifica | Correos |
|---|---|---|---|---|---|
| `Buk/companies` | `companies` | La que tenga la fila | Sí | `Companies` | No |
| `Buk/employees` | `employees` | La que tenga la fila | Sí | `Areas`, `Cargos`, `Cargos_Areas`, `Empleados`, `Usuarios`; ceses confirmados | No |
| `Buk/employees-history` | `employees-history` | `NULL` (solo manual) | Sí, exige `documentNumbers` | Vínculos históricos de los documentos indicados | No |
| `Buk/vacations` | `vacations` | `0 3,12,17 * * *` (mig. 68) | Sí | `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, `Vacaciones_LedgerFinal`, `Vacaciones_Definitions`, planes, rollover de periodos, snapshots afectados | No |
| `Buk/vacation-definitions` | `vacation-definitions` | La que tenga la fila | Sí | `Vacaciones_Definitions` | No |
| `Buk/vacation-employee` | `vacation-employee` | Normalmente manual | Sí | Un solo colaborador (`SettingsJson.employeeId`) | No |
| `Internal/indicators-snapshot` | `indicators-snapshot` | `0 5 * * *` (mig. 12) | Sí | `IndicatorSnapshots` | No |

Son **7 jobs en código** (6 Buk + 1 interno). Los endpoints realmente existentes en cada BD deben
confirmarse en `/admin/endpoints`; las migraciones solo siembran algunos.

### 2.2 Procesos internos que hoy **no** son endpoints

| Proceso | Estado | Programado | Manual | Observación |
|---|---|---|---|---|
| `VacationPeriodRollover` | Implementado, embebido en el sync de vacaciones | No | Indirecto | No requiere endpoint propio. |
| `VacationPlanReconciler` | Implementado, se invoca desde sync/UI | No | Indirecto | Reconciliación de planes. |
| `VacationLedgerConsolidatorService` (`ConsolidarCaminoFeliz`, `ConsolidarFinal`) | Implementado | No | Sí, desde UI | Candidato a endpoint solo si se quiere cron. |
| `CesesAutoSyncService` | Implementado | **No**: su `Cron` de configuración no lo consume nadie | No | No hay `IHostedService`/job que lo llame (`CesesAutoSyncOptions.Cron` se ignora). |
| `StaleIntegrationRunsCleanup` | Implementado | Al arrancar | – | Infraestructura, no negocio. |
| `DatabaseWarmupService` | Implementado | Al arrancar | – | Infraestructura. |

### 2.3 Comunicaciones automáticas

| Proceso | Implementado | Endpoint | Programación | Envío real |
|---|---|---|---|---|
| `VacationAlertGenerationService` (alertas + detalle + outbox) | Sí | **No** | **No** | **No**: crea filas `Vacaciones_Notificaciones` en `Pendiente` y nadie las despacha. |
| Consulta de alertas (`VacationAlertQueryService` + `VacationAlerts.razor`) | Sí | – | – | Solo lectura. |
| `PlanificacionEnvioService` | Sí | **No** | **No** | Manual desde la UI del portal; usa `IMailService`. |
| `GraphMailService` | Sí | – | – | Transporte de correo. |
| Envío de invitación/OTP de ceses externos | Sí | – | Bajo demanda | Usa `IMailService`. |
| Notificaciones automáticas de ceses | Solo flags | **No** | **No** | No existe despachador. |

No existen en el repositorio `Portal_Notificaciones` ni `Notificaciones_Log`. No deben inventarse:
el outbox real de alertas es `Vacaciones_Notificaciones`.

## 3. Estado de las advertencias vacacionales

**No existe hoy un flujo periódico completo.** Hay piezas, pero faltan dos eslabones:

1. **Generación:** `VacationAlertGenerationService` está registrado en DI
   (`DependencyInjection.cs:254`) pero **no tiene invocador** (ni controlador, ni página, ni job, ni
   cron). Solo lo usan las pruebas.
2. **Envío:** no existe un despachador que tome `Vacaciones_Notificaciones` en estado `Pendiente`,
   llame a `IMailService` y actualice `Enviando`/`Enviada`/`Error`. `VacationAlertDetailDialog` solo
   muestra el estado del outbox.

Para conectarlo al motor **sin duplicar servicios**:

- Job `vacation-alerts-generate` (`Provider=Internal`) que llame a
  `IVacationAlertGenerationService.GenerateAsync` con `DryRun=false` para el período actual.
- Job `vacation-alerts-send` (separado) que despache el outbox pendiente con idempotencia por
  `ClaveIdempotencia`, reintentos y `ProximoIntentoEl`.
- Vista previa: `GenerateAsync` ya devuelve `Preview` con destinatarios/asunto/cuerpo; reutilizarla
  para el dry-run de la UI antes de habilitar el envío.

Separar generación de envío permite generar alertas aunque las comunicaciones estén pausadas.

## 4. Control administrativo propuesto

Diferenciar cuatro conceptos, hoy mezclados:

| Concepto | Dónde vive hoy | Propuesta |
|---|---|---|
| Proceso habilitado | `IntegrationEndpoint.IsEnabled` | Se mantiene. |
| Ejecución automática habilitada | Implícito en `CronExpression != null` | Añadir `AutoRunEnabled BIT` (migración) para pausar sin borrar el cron. |
| Ejecución manual permitida | `AllowManualRun` | Se mantiene. |
| Estado operativo efectivo | No existe | Calcularlo en servidor: `DetenidoGlobal`, `ConexiónDeshabilitada`, `ProcesoDeshabilitado`, `SoloManual`, `Activo`, `EnEjecución`, `ConError`, `ConObservaciones`. |

- Mantener `BackgroundServices__IntegrationScheduler__Enabled` como **interruptor global de
  emergencia**.
- Mostrar banner visible en `/admin/endpoints` si el planificador está apagado o si no hay heartbeat.
- El apagado de comunicaciones (alertas/envíos) debe ser independiente de colaboradores, vacaciones,
  truncos, solicitudes e indicadores: son endpoints/estados separados.

## 5. Rediseño visual — CardGrid

No usar el `DataGrid` como vista principal. Reutilizar `.ibr-card-grid` ya existente
(`wwwroot/css/ibr-theme.css:232`).

- Tres secciones: **Integraciones externas**, **Procesos internos**, **Comunicaciones automáticas**.
- Componente nuevo `IntegrationEndpointCard.razor` en `Portals/GestionMaestros` y una página
  `Endpoints.razor` (o vista alternativa de `/admin/endpoints`).
- Metadatos funcionales en un registro estático (similar a `MaestrosCatalogRegistry`/`IntegrationRunInfo`):
  nombre en español, código técnico, descripción, icono, categoría, fuente, impacto, si alerta, si
  envía correo y duración estimada.
- Cada tarjeta muestra: icono, nombre, código, descripción, interruptor automático, estado efectivo,
  frecuencia en lenguaje natural, próxima ejecución, última ejecución/resultado, **Configurar**,
  **Ejecutar** e **Historial**.
- El historial conserva `SchemaDataGrid`/`CatalogGrid` dentro de un diálogo o drawer, filtrado por
  `EndpointID` y ordenado por `StartedAt DESC`.
- Cálculo de próxima ejecución en servidor (Cronos + `PeruTime.Zone`); no en el navegador.

## 6. Programación amigable

Reutilizar `CronExpression` como fuente de verdad y el mismo planificador. **No introducir un segundo
planificador.**

Opciones en la UI: sin programación, cada X minutos, cada X horas, diariamente, semanalmente,
mensualmente y cron personalizado. Traducirlas a cron:

| Opción | Cron |
|---|---|
| Cada X minutos | `*/X * * * *` |
| Cada X horas | `0 */X * * *` |
| Diariamente a HH:mm | `mm HH * * *` |
| Semanal (día) a HH:mm | `mm HH * * D` |
| Mensual (día) a HH:mm | `mm HH D * *` |
| Personalizado | texto libre validado con Cronos |

Persistir además la descripción amigable en `SettingsJson.schedule` para repintar el editor. Los jobs
existentes toleran claves extra (solo `vacation-employee` lee `employeeId`).

## 7. Modales de ejecución

Reemplazar `IntegrationRunInfo.Describe` por metadatos por proceso con: qué ejecutará, qué
actualizará, fuente de información, impacto operativo, si genera alertas, si envía correos y si tarda
varios minutos. Prohibido usar nombres de tablas SQL como explicación principal.

- Mantener un `ConfirmOptions` con resumen funcional y advertencia de duración.
- Para comunicaciones: vista previa de destinatarios y contenido antes del envío (`GenerateAsync`
  dry-run para alertas; `PrepareAsync` para planificación).
- No permitir envío masivo accidental: confirmación explícita y clave de idempotencia.

## 8. Procesos compuestos

El motor actual ejecuta **un endpoint por fila**; no encadena. Un endpoint compuesto requeriría un
job nuevo que orqueste servicios y su propia bitácora de pasos, con manejo de fallos parciales,
reintentos y locks. **No se recomienda implementarlo ahora**: los endpoints independientes cubren
las etapas.

Alternativa simple y suficiente: **escalonar horarios** (p. ej. `employees` 02:30,
`vacations` 03:00, `indicators-snapshot` 05:00, alertas 06:00) y dejar el envío de correos como
endpoint separado y opcional. Si más adelante se necesita un "cierre integral de vacaciones", se
puede evaluar entonces con un job compuesto reutilizando los servicios actuales.

## 9. Preparación para Zoho (no implementar aún)

El diseño lo soporta sin cambiar el planificador:

- Registrar cada integración como `IIntegrationJob` con `Provider + Code` y su conexión.
- `IntegrationProvider` hoy no incluye Zoho: habrá que añadirlo cuando se implemente.
- Usar `SettingsJson` para parámetros (módulo, ventana incremental, etc.).
- Añadir entradas en el registro de metadatos de la CardGrid.
- Los futuros jobs: solicitudes CRM, órdenes de transferencia, detalles y conciliación
  Solicitud-OT. No desarrollar todavía.

## 10. Cambios mínimos recomendados y orden

### Fase 0 — Configuración (sin código)
- Verificar en Azure: **Always On = On**, una sola instancia, flag del scheduler en `true`, hora de
  reinicios y logs de `IntegrationSchedulerService`.
- Confirmar en `/admin/endpoints` conexión y cron reales.
- Corregir el RunID 57 solo después de decidir la semántica de fallo parcial.

### Fase 1 — Robustez del planificador
- Persistir/consultar la última ocurrencia ejecutada (tabla de heartbeat o derivarla de
  `IntegrationRuns`) y **recuperar ocurrencias perdidas** con ventana acotada al arrancar.
- Añadir lock de aplicación SQL o índice único filtrado para impedir dobles corridas; el chequeo
  actual `AnyAsync` + inserción no es atómico (`IntegrationRunner.cs:49-55`).
- Exponer estado/heartbeat del planificador y advertencia global en la UI.
- Corregir `CronService.NextRuns` para mostrar hora de Perú.

### Fase 2 — Control administrativo y UI
- Migración: `IntegrationEndpoint.AutoRunEnabled` (pausar automático sin borrar cron).
- DTO de estado efectivo, próxima y última ejecución.
- CardGrid + modales funcionales + programación amigable.

### Fase 3 — Comunicaciones
- Job `vacation-alerts-generate` y job `vacation-alerts-send` separados, reutilizando
  `VacationAlertGenerationService`, `Vacaciones_Notificaciones` e `IMailService`.
- Vista previa obligatoria antes de envíos manuales.
- Opcional: endpoint programable para `PlanificacionEnvioService.SendAsync`.

### Fase 4 — Pendientes que no bloquean
- Resultado `PartialSuccess` / conteo de fallidos en `IntegrationRuns` (con autorización de esquema).
- Conectar `CesesAutoSyncService` como endpoint si se desea cron.
- Evaluar procesos compuestos y Zoho solo cuando exista necesidad real.

### Configuración de producción recomendada
- `BackgroundServices__IntegrationScheduler__Enabled=true` y `StaleIntegrationRunsCleanup=true`.
- Always On activo y una instancia (o lock distribuido antes de escalar).
- Horarios escalonados y en `America/Lima`; evitar despliegues/swap cerca de las horas de cron.
- `CesesAutoSync__Enabled=false` hasta que exista un job que lo ejecute.
- Comunicaciones apagadas por defecto hasta tener los jobs de generación/despacho y su vista previa.
