# Procesos y automatizaciones — Correcciones de validación

> Complementa `motor-conexiones-implementacion.md`. No se ejecutaron migraciones en Azure SQL,
> no se ejecutaron integraciones reales, no se enviaron correos y no se desplegó.

## 1. Causa exacta del NullReferenceException

`CronService.NextRuns` hacía:

```csharp
if (!Validate(expression).IsValid) return [];
...
parsed = Parse(expression!.Trim());
```

`Validate(null)` devuelve **válido** porque `null`/vacío significa "solo manual". Por eso el método
seguía de largo y `expression!.Trim()` lanzaba `NullReferenceException`. `ScheduleEditor` lo invoca
para cualquier endpoint, incluidos los manuales, al abrir Configurar. El `ObjectDisposedException`
posterior era la consecuencia del cierre del circuito Blazor, no la causa.

### Corrección

`NextRuns` ahora normaliza y corta antes de parsear:

```csharp
var trimmed = expression?.Trim();
if (string.IsNullOrEmpty(trimmed)) return [];
if (!Validate(trimmed).IsValid) return [];
```

No se agregó un `catch` genérico. Los casos quedan así:

| Entrada | Resultado |
|---|---|
| `null` | Lista vacía; el editor muestra "Sin programación". |
| `""` / espacios | Lista vacía. |
| Expresión inválida | `Validate` la rechaza y no se parsea. |
| Expresión sin ocurrencias futuras | El bucle termina por `next is null`. |
| Expresión válida | Ocurrencias reales en hora Lima. |
| Endpoint manual | Modal abre normalmente. |

Pruebas nuevas: `Cron_nulo_vacio_invalido_y_valido_no_rompe_la_vista_previa` y
`Los_crons_conocidos_de_los_procesos_existentes_no_rompen_la_vista_previa`.

## 2. Metadatos administrativos persistidos

Se agregaron a `IntegrationEndpoints`:

| Campo | Tipo | Uso |
|---|---|---|
| `Category` | `NVARCHAR(40)` NOT NULL | `ExternalIntegration`, `InternalProcess`, `AutomaticCommunication`. |
| `DisplayOrder` | `INT` NOT NULL | Orden dentro de la categoría. |
| `DisplayName` | `NVARCHAR(150)` NULL | Nombre funcional editable. |
| `Description` | `NVARCHAR(500)` NULL | Descripción empresarial editable. |

- La CardGrid agrupa y filtra por `Category` persistida y ordena por `DisplayOrder`.
- El registro estático `AutomationProcessCatalog` quedó solo con metadatos técnicos/presentación
  (icono, fuente, impacto, duración y banderas de capacidad); ya no define categorías.
- Las capacidades que no deben ser falsificables desde la UI viven en el contrato del job:
  `IIntegrationJob.SendsEmail` y `IIntegrationJob.GeneratesAlerts`. El job de envío las declara;
  no se guardan en la fila administrativa.

### Migración

`db/migrations/81_2026-12-02_clasificacion_procesos_persistida.sql` (idempotente):

- Agrega las cuatro columnas si faltan.
- Clasifica los diez procesos existentes con nombre, descripción, categoría y orden.
- Solo completa filas con `DisplayName` vacío, para no pisar ediciones administrativas.
- Asigna respaldo a filas futuras no contempladas según su proveedor.

**La migración 80 no se modificó.**

## 3. Creación de endpoints desde la interfaz

Se recuperó la creación con la acción **Nuevo proceso** en `/admin/endpoints`.
Componente: `EndpointCreateDialog.razor`.

- Los procesos disponibles salen de `IEnumerable<IIntegrationJob>` (registro real del motor).
- Solo se listan conexiones cuyo `Provider` coincide con el job seleccionado.
- Se valida en servidor:
  - que exista un job para `Provider + Code`;
  - que la conexión exista y sea compatible;
  - que no exista ya el mismo `Code` en esa conexión (además del UNIQUE de la tabla);
  - nombre, descripción, categoría, orden, cron y JSON.
- El nuevo proceso se crea **siempre con `AutoRunEnabled = false`**.
- `Path` se toma del código del job; `TimeZoneId` se fija en `America/Lima`.
- `RecoveryPolicy` es `None` para jobs que envían correo y `Latest` para el resto.
- Un job que envía correos no puede quedar con ejecución manual ni automática si
  `VacationAlerts:EnvioHabilitado=false`. La misma regla se aplica al editar.
- `IsEnabled` se respeta; el proceso puede existir deshabilitado.
- Auditoría con `CreatedAt`/`UpdatedAt` existentes.

La edición (`EndpointConfigDialog`) ahora permite cambiar nombre, descripción, categoría y orden,
además de programación, flags y parámetros.

## 4. Correcciones del CardGrid

- Se mantiene CardGrid como vista principal.
- Densidad reducida, mayor contraste en textos secundarios y tarjetas alineadas con
  `grid-auto-rows: 1fr`.
- Acciones Configurar / Ejecutar / Historial en una grilla de tres columnas; en móvil pasan a una.
- Estados efectivos: **Automático**, **Solo manual**, **Pausado**, **Deshabilitado**, más
  **En ejecución** y **Conexión deshabilitada**. El resultado de la última corrida se muestra aparte.
- El interruptor automático se deshabilita si no hay cron. El servidor también rechaza activarlo sin
  programación y fuerza `AutoRunEnabled=false` al quitar el cron.
- La advertencia de planificador detenido es **única y global**; las tarjetas ya no repiten
  "Automatización global detenida".
- Si el planificador global está detenido o sin heartbeat, la tarjeta muestra
  **"Programado: fecha"** en lugar de "Próxima", para distinguir el horario configurado de la
  ejecución efectiva.

## 5. Consumo de Azure SQL Serverless

### Comportamiento real del código

Por cada ciclo del planificador (1 minuto):

1. `WriteHeartbeatAsync`: **1 sentencia UPDATE** sobre `IntegrationSchedulerHeartbeat`.
   La primera vez puede ser un INSERT; luego siempre es un UPDATE.
2. Consulta de endpoints programados: **1 SELECT** sobre `IntegrationEndpoints`.
3. Por endpoint: evaluación en memoria. Solo los que están vencidos ejecutan un UPDATE de claim
   (`LastFiredAt`) y el job.

Sin jobs vencidos:

| Operación | Por minuto | Por hora | Por día |
|---|---:|---:|---:|
| UPDATE heartbeat | 1 | 60 | 1.440 |
| SELECT endpoints | 1 | 60 | 1.440 |
| **Total** | **2** | **120** | **2.880** |

### ¿Mantiene despierta la base?

Sí. Azure SQL Serverless reinicia su temporizador de auto-pausa con **cualquier** actividad, no solo
escrituras. Aun sin el heartbeat, el SELECT cada minuto ya impedía la auto-pausa. El heartbeat agrega
1.440 escrituras diarias y consumo de log, pero no cambia el hecho de que el sondeo minute a minute
mantiene el cómputo activo.

### Recomendación (sin implementar todavía)

No introducir Redis ni otro planificador. La vía de menor costo es dejar de consultar SQL cada
minuto:

1. **Mantener un snapshot de endpoints en memoria** cargado al arrancar.
2. **Invalidarlo desde la propia aplicación** cuando el administrador guarda un proceso. La UI y el
   planificador viven en el mismo proceso; una señal en memoria (evento/semáforo) es suficiente.
3. **Calcular la próxima ocurrencia en memoria** y esperar con un timer hasta ese instante, en vez
   de despertar cada minuto.
4. **Heartbeat**: si se necesita para la UI, escribirlo solo cuando haya actividad real o con una
   cadencia mucho mayor. Si el objetivo es permitir auto-pausa, no debe escribirse durante periodos
   inactivos; la liveness puede exponerse en memoria/health mientras haya una sola instancia.
5. Si se requiere multi-instancia, recién ahí evaluar una fila de versión/lock en SQL, aceptando que
   ese acceso periódico también despertará la base.

Mientras no se cambie esa estrategia, el costo esperado es el de una base Serverless que no
auto-pausa. Se recomienda medir vCore-seconds y cantidad de auto-pausas en Azure Monitor antes y
después de cualquier ajuste.

**No se modificó la persistencia del heartbeat en esta entrega.**

## 6. Validación ejecutada

```powershell
dotnet build Ibr.Management.slnx -c Release
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj -c Release --no-build
```

Resultado: **0 errores, 0 advertencias; 688 pruebas superadas, 6 omitidas, 0 fallidas** (694).

Pruebas añadidas o ajustadas:

- Cron nulo, vacío, inválido y válido; los crons conocidos de los procesos existentes.
- Creación válida: job registrado, conexión compatible, sin automatización inicial.
- Rechazo de job inexistente, proveedor incompatible y duplicado por conexión+código.
- Comunicación: creación forzada sin manual/automático mientras el envío está bloqueado.
- Edición de nombre, descripción, categoría, orden y apagado automático al quitar el cron.
- Rechazo de activación automática sin cron.
- Resumen ordenado por `DisplayOrder` y categoría persistida.
- Estado global detenido sin repetir el badge por tarjeta.

## 7. Evidencia de interfaz

No se adjuntan capturas porque la app real requiere SQL Server y autenticación. La evidencia en
código es:

- `AutomationCenter.razor`: botón **Nuevo proceso**, filtros por categoría persistida, KPIs, banner
  único del planificador, estados y próxima ejecución diferenciada.
- `EndpointCreateDialog.razor`: selección de job registrado + conexión compatible, metadatos,
  programación y creación sin automatización.
- `EndpointConfigDialog.razor`: edición de metadatos administrativos.
- `ScheduleEditor.razor`: abre correctamente con cron nulo/vacío.
- `automation.css`: densidad, contraste, alineación y acciones en fila.

Validación manual sugerida:

1. Aplicar la migración 81 en el entorno local autorizado.
2. Abrir Configurar en los diez procesos, incluidos los manuales.
3. Crear un proceso existente en una conexión compatible y confirmar que nace sin automatización.
4. Intentar crear un duplicado y un job inexistente: deben rechazarse.
5. Pausar/reactivar y comprobar que el cron se conserva.
6. Con el planificador global apagado, verificar que solo aparece una advertencia global.

## 8. Archivos tocados en esta corrección

- `src/Ibr.Web/Services/CronService.cs`
- `src/Ibr.Domain/Entities/IntegrationEndpoint.cs`
- `src/Ibr.Infrastructure/Persistence/Configurations/IntegrationEndpointConfiguration.cs`
- `src/Ibr.Application/Integrations/IIntegrationJob.cs`
- `src/Ibr.Application/Integrations/AutomationContracts.cs`
- `src/Ibr.Infrastructure/Integrations/VacationAlertJobs.cs`
- `src/Ibr.Web/Services/AutomationAdminService.cs`
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationCenter.razor`
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationProcessCatalog.cs`
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationUi.cs`
- `src/Ibr.Web/Components/Portals/GestionMaestros/EndpointConfigDialog.razor`
- `src/Ibr.Web/Components/Portals/GestionMaestros/EndpointCreateDialog.razor` *(nuevo)*
- `src/Ibr.Web/wwwroot/css/automation.css`
- `db/migrations/81_2026-12-02_clasificacion_procesos_persistida.sql` *(nuevo)*
- `db/migrations/LEEME.md`
- `tests/Ibr.Tests/AutomationEngineTests.cs`

## 9. Activación

1. Revisar y aprobar el script 81.
2. Ejecutarlo manualmente en el entorno local/objetivo (la app no migra).
3. Recompilar/publicar.
4. Verificar que cada tarjeta muestra el nombre/categoría persistidos.
5. Confirmar que los procesos de comunicaciones siguen bloqueados hasta
   `VacationAlerts:EnvioHabilitado=true`.
6. Revisar con FinOps/Infra el consumo Serverless antes de decidir el rediseño del heartbeat.
