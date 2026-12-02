# Optimización del planificador para Azure SQL Serverless

> Cambios necesarios para dejar de consultar SQL cada minuto sin perder las protecciones del motor.
> No se ejecutaron migraciones, no se modificó Azure, no se enviaron correos, no se ejecutaron
> integraciones reales y no se desplegó.

## 1. Solución implementada

`IntegrationSchedulerService` ya no usa un `PeriodicTimer` de 1 minuto ni consulta SQL en cada ciclo.

1. **Snapshot en memoria** de endpoints programados (`_schedule`): cron, zona, política, `LastFiredAt`
   y próxima ocurrencia.
2. **Carga inicial desde SQL** al arrancar. Es la única lectura periódica garantizada.
3. **Espera cancelable** hasta la próxima ocurrencia con `SemaphoreSlim.WaitAsync(delay, token)`.
   Si no hay ocurrencias próximas, espera indefinidamente.
4. **Señal de invalidación** en memoria (`IntegrationSchedulerRuntime.NotifyConfigurationChanged`)
   cada vez que la aplicación crea, edita, pausa, reactiva o recarga un endpoint.
5. **Recarga al reiniciar**: el proceso web vuelve a leer el snapshot desde SQL.
6. **Revalidación antes de ejecutar**: al vencer una ocurrencia se leen de SQL las filas vencidas,
   se verifica que sigan habilitadas y con el mismo cron, y recién entonces se aplica el claim.
7. **Detección de cambios externos**: por defecto no hay sondeo. La página **Actualizar** envía una
   señal de recarga; también se puede configurar `RevalidationMinutes` (0 = desactivado) para una
   revalidación de baja frecuencia. Reiniciar el proceso también recarga.
8. **Heartbeat**: el estado operativo actual se lee en memoria. En SQL se persiste solo al arrancar
   y después de un lote de jobs. No se escribe cada minuto.
9. **Tope de espera**: la espera se acota a 1 día para no exceder los límites de `SemaphoreSlim`.
   Si vence ese tope sin jobs, el bucle recalcula en memoria y **no consulta SQL**.

Se conservan:

- `LastFiredAt` persistente y claim atómico `UPDATE ... WHERE LastFiredAt <= referencia`.
- `RecoveryPolicy` (Latest/None) y recuperación de una sola ocurrencia perdida.
- Índice único de corridas `Running` y prevención de duplicados.
- `AutoRunEnabled`, `PartialSuccess`, `Failed` y los bloqueos de comunicaciones.
- `IntegrationRuns` como bitácora real de cada ejecución.

## 2. Cuantificación SQL antes / después

### Antes

| Concepto | Por minuto | Por hora | Por día |
|---|---:|---:|---:|
| SELECT endpoints | 1 | 60 | 1.440 |
| UPDATE heartbeat | 1 | 60 | 1.440 |
| **Total en inactividad** | **2** | **120** | **2.880** |

### Después

| Momento | Operaciones SQL |
|---|---|
| Espera sin jobs próximos | **0 por minuto / 0 por hora** |
| Arranque | 1 SELECT de endpoints + 1 heartbeat + escrituras de siembra si hay `LastFiredAt` nulo |
| Guardar/crear/pausar/reactivar desde la UI | Las escrituras propias del guardado + 1 SELECT de recarga del planificador |
| Ocurrencia vencida | 1 SELECT (batch de vencidos) + 1 UPDATE de claim por endpoint + escrituras del job + 1 heartbeat por lote |
| Cambio externo en SQL | No se detecta solo; requiere **Actualizar**, reinicio o `RevalidationMinutes > 0` |

En inactividad prolongada el planificador no toca SQL. Esa es la diferencia que permite que el
cómputo Serverless pueda pausarse, sujeto a las limitaciones de la sección 4.

## 3. Estado y heartbeat

- `IntegrationSchedulerRuntime` guarda en memoria: `IsRunning`, `Loaded`, instancia, inicio, última
  verificación, último job, próxima ocurrencia, cantidad programada y último error.
- La UI considera **operativo** al planificador solo si el estado en memoria de la misma instancia
  dice `IsRunning && Loaded`. Si no se puede verificar, muestra una advertencia aunque el heartbeat
  persistido sea reciente.
- El heartbeat persistido representa **última actividad**, no liveness actual. Se muestra como dato
  secundario.
- `AutomationAdminService.GetOverviewAsync` prioriza el estado en memoria y usa la fila persistida
  solo como referencia histórica.

## 4. Limitaciones para la pausa automática de Azure SQL

La reducción de consultas es necesaria, pero no suficiente por sí sola:

1. **`Database:MinPoolSize = 5`**. El pool mantiene conexiones abiertas aunque no haya consultas.
   Azure SQL puede considerar esa actividad y no pausar. Para producción se recomienda
   `Database__MinPoolSize=0`. `deploy.ps1` ahora avisa si el valor es mayor que 0.
2. **Health Check de App Service contra `/health`**. `HealthController.Ready` ejecuta `SELECT 1`.
   Si App Service lo sondea cada minuto, la base nunca se pausa. Usar una ruta de liveness que no
   consulte SQL o desactivar ese sondeo. `deploy.ps1` avisa si `healthCheckPath` está configurado.
3. **Actividad de usuarios**. Abrir portales, consultar grids o ejecutar acciones genera consultas
   legítimas; durante horario laboral la base permanecerá activa. La optimización aplica a la
   inactividad real.
4. **Otros BackgroundServices**. `DatabaseWarmupService` y `StaleIntegrationRunsCleanup` solo
   trabajan al arrancar. No hay sondeos periódicos adicionales en el código actual.
5. **Conexiones recién usadas**. Aun con `MinPoolSize=0`, una conexión puede quedar inactiva un
   tiempo antes de cerrarse; la pausa automática es best-effort y depende de la configuración de
   Azure SQL.
6. **Cambios externos**. Ediciones directas en SQL no se detectan sin una recarga. Se prioriza no
   consultar SQL en inactividad. Alternativas: botón **Actualizar** (señal), reinicio o
   `RevalidationMinutes` mayor que 0, asumiendo el costo de despertar la base con esa frecuencia.
7. **Una instancia**. La señal de invalidación es local al proceso. Con varias instancias, la señal
   de una no recarga a las demás; el claim atómico y el índice único siguen evitando duplicados, pero
   las demás instancias podrían seguir con un snapshot viejo hasta su próxima recarga. Producción
   usa una sola instancia B1.

## 5. Configuración recomendada

| Variable | Valor | Motivo |
|---|---|---|
| `BackgroundServices__IntegrationScheduler__Enabled` | `true` | Planificador activo. |
| `BackgroundServices__IntegrationScheduler__RevalidationMinutes` | `0` | Sin sondeo; se recarga por señal o reinicio. |
| `Database__MinPoolSize` | `0` | Evita conexiones ociosas que impidan la pausa. |
| Health Check | Ruta sin SQL o desactivado | Evita `SELECT 1` periódico. |
| App Service Always On | Activado | Mantiene el proceso y el planificador. |

No se cambió ninguna configuración de Azure en esta entrega.

## 6. Pruebas

```powershell
dotnet build Ibr.Management.slnx -c Release
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj -c Release --no-build
```

Pruebas añadidas:

- Revalidación antes del job: una pausa hecha directamente en SQL impide la ejecución.
- Heartbeat no se escribe si no hay jobs vencidos.
- La invalidación administrativa despierta al planificador.
- La recarga manual (`RequestSchedulerReload`) despierta al planificador.
- Se mantienen las pruebas de recuperación, pausa/reactivación, concurrencia, `PartialSuccess`,
  creación/edición y bloqueo de comunicaciones.

Resultado final: **692 pruebas superadas, 6 omitidas, 0 fallidas** (698 total), build Release sin
errores ni advertencias.

## 7. Archivos modificados

- `src/Ibr.Web/Services/IntegrationSchedulerService.cs`
- `src/Ibr.Web/Services/IntegrationSchedulerRuntime.cs` *(nuevo)*
- `src/Ibr.Web/Services/AutomationAdminService.cs`
- `src/Ibr.Web/Components/Portals/GestionMaestros/AutomationCenter.razor`
- `src/Ibr.Web/Program.cs`
- `src/Ibr.Web/appsettings.json`
- `src/Ibr.Application/Integrations/AutomationContracts.cs`
- `scripts/deploy.ps1`
- `tests/Ibr.Tests/AutomationEngineTests.cs`

## 8. Validación manual sugerida

1. Iniciar la app y confirmar que el planificador muestra estado verificado y próxima ocurrencia.
2. Dejar la app sin actividad: no debe haber consultas SQL del planificador.
3. Cambiar un horario desde Configurar: debe recargarse sin reiniciar.
4. Crear un proceso, pausarlo y reactivarlo: la señal debe recargar el snapshot.
5. Reiniciar el proceso web: debe releer la configuración y respetar `LastFiredAt`.
6. Forzar una ocurrencia perdida con un endpoint de prueba: debe ejecutar como máximo una vez.
7. Ejecutar manualmente un proceso: debe seguir funcionando aunque la automatización esté pausada.
8. Verificar que un job de comunicación siga bloqueado con `VacationAlerts:EnvioHabilitado=false`.
9. Medir en Azure Monitor vCore-seconds y auto-pausas antes/después, revisando primero `MinPoolSize`
   y el Health Check.
