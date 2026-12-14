# 14 · Fase final focalizada: conexiones, snapshots y memoria

> Resultados de la validación final local, incluyendo pools 100/200/300, dashboard 843, memoria y snapshots SQL Server, se añadieron en [15 · Resultados de validación final SQL Server local](15-resultados-validacion-final-sqlserver.md). La sección de validación inicial debajo refleja el corte anterior a esa ejecución.

## Alcance y restricciones

Implementación focalizada sobre el recálculo operativo de snapshots y la disponibilidad final de una escritura de planificación. No se tocaron infraestructura Azure, esquema, migraciones, Ledger V2, FIFO ni reglas de negocio. La actualización de indicadores sigue ejecutándose después del commit y no revierte la planificación si el recálculo falla.

Se leyeron `AGENTS.md`, la documentación previa de `docs/infraestructura/optimizacion/` y los estándares/operación/deuda requeridos por el repositorio.

## Cambios sustentados en código

### Reutilización de planes y solicitudes por meses

`VacationTeamService.RefrescarSnapshotAsync` ahora envía el conjunto de meses afectados a `IIndicatorSnapshotService.RecalcularEmpleadoMesesAsync`. `IndicatorSnapshotService` conserva una sola instancia de `DbContext` para el lote, lee planes y solicitudes del empleado una vez, y comparte las solicitudes precargadas con `OfficialV2PlanningLedgerReader` y `VacationReservationBuilder`. Las dos consultas de solicitudes que hacía el constructor de reservas ahora filtran esas filas en memoria. Por tanto, la lectura de planes/solicitudes fuente no se repite por cada mes.

Cada mes conserva su propio control de snapshot cerrado, política, fórmulas, `AplicarEntrada` y `SaveChangesAsync`. Cada `SaveChanges` mantiene su transacción EF corta; no se abre una transacción de base de datos que cubra todo el lote. Ante error en un mes, el recálculo secundario registra el fallo, limpia el tracker y continúa con el resto. La llamada quirúrgica de un solo mes conserva el comportamiento de propagar errores.

Prueba `Recalculo_de_varios_meses_reutiliza_planes_y_solicitudes`: para tres meses se observan **1 comando** que menciona planes y **1 comando** que menciona solicitudes; verifica los snapshots creados. Antes, esa misma ruta consultaba planes una vez por mes, solicitudes una vez en el recálculo y dos veces más durante la construcción de reservas: hasta **3 lecturas de planes y 9 de solicitudes** para tres meses. Este recuento es la prueba focalizada con interceptor SQLite; confirmar el SQL final en el benchmark aislado al ejecutarlo.

### Conexiones en la planificación

El lock de `VacationPlanningGate` usa un contexto y una conexión dedicada mientras vive el `sp_getapplock` con dueño `Session`; esa conexión debe permanecer abierta hasta liberar el lock. La escritura usa su propio contexto/transacción. No se comparte un `DbContext` entre operaciones ni se acorta el lock de sesión.

La validación final de disponibilidad creaba otro `DbContext` a través de `VacationFractionationService.BuildAsync`. Ahora acepta el contexto de la operación y lee dentro de la transacción de escritura existente. Esto elimina una conexión/contexto simultáneo por validación final y mantiene la comprobación dentro del límite transaccional. Una prueba compara cobertura, días, rechazo y alternativas entre las rutas con contexto independiente y compartido.

El benchmark de escritura registra el pico de conexiones EF lógicas abiertas y repite los escenarios para `Max Pool Size` 100, 200 y 300. Ese valor es variable experimental; la implementación no cambia el pool ni depende de ampliarlo. El interceptor cuenta conexiones lógicas abiertas por EF, no conexiones físicas del servidor ni sesiones de otras aplicaciones.

### Cachés con claves distintas y equipos solapados

El benchmark de lectura ahora genera 50 jefaturas anidadas con equipos parcialmente solapados y mide 10, 20 y 50 claves en frío y caliente. Emite P50/P95/P99 con 200/400/1.000 operaciones por celda, comandos/tiempo SQL, asignación .NET, memoria administrada base/incremental/retenida, working set y CPU. Antes de medir, compara los IDs retornados por cada clave con su subárbol autorizado para detectar contaminación entre universos.

## Evidencia y resultados

### Resultados reportados por el solicitante (línea de base previa)

- Equipo de 843: P50 1.897 s, 18 comandos por carga y single-flight funcional.
- Escrituras distintas: 50/50 exitosas con pool 300 y 10/50 con pool 100.
- Cero deadlocks tras ordenar la adquisición de locks; cero sobreplanificación y doble atribución.
- QueryID 3150/3151 identificadas en `IndicatorSnapshotService.RecalcularEmpleadoAsync`.

Estos datos se registran como evidencia aportada y no se reinterpretan como medición de esta fase.

### Validación inicial (histórica, antes de conectar SQL Server local)

- `dotnet build tests/Ibr.Tests/Ibr.Tests.csproj --no-restore`: compilación correcta; se mantiene una advertencia CS9124 preexistente en `VacationAlertOrchestratorServiceTests.cs:475`.
- Pruebas focalizadas: **60 correctas, 3 omitidas**. Las omitidas son los benchmarks y pruebas SQL Server.
- SQLite verificó equivalencia de disponibilidad, reutilización de consultas por tres meses y regresiones de fraccionamiento/snapshots.
- `IBR_SQLSERVER_TEST_CONNECTION` no está configurada en esta sesión. No se ejecutó carga, se crearon bases temporales ni se consultó Azure. No hay medición nueva de pools, conexiones simultáneas, tiempos SQL, percentiles o memoria de proceso.

No se reportan estimaciones de P50/P95/P99 ni de conexiones máximas como si fueran resultados observados. Los resultados antes/después de SQL Server quedan pendientes de correr ambas versiones bajo la misma instancia local o QA aislada.

## Benchmark aislado

La prueba `VacationWriteBenchmarkSqlServerTests` recorre pools 100/200/300 con equipos sintéticos separados y reporta éxitos, conflictos, timeouts, deadlocks, P50/P95/P99, tiempos de transacción, comandos SQL y pico de conexiones lógicas abiertas. `VacationReadBenchmarkSqlServerTests` mide equipos 15/150/843/3.500 y los equipos solapados de 10/20/50 claves, en frío/caliente.

Para correrlos, configurar `IBR_SQLSERVER_TEST_CONNECTION` únicamente en un host SQL Server local o QA aislado con permiso para crear/eliminar bases temporales; comprobar `@@SERVERNAME`, edición y producto antes de ejecutar. El test solo persiste dentro de bases `ibr_*_benchmark_<guid>` y las elimina en `finally`.

```powershell
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationTeamConcurrencySqlServerTests|FullyQualifiedName~VacationPlanningGateSqlServerTests|FullyQualifiedName~VacationFractionationSqlServerTests"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationWriteBenchmarkSqlServerTests"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationReadBenchmarkSqlServerTests"
```

No apuntar esa variable a producción. Para comparación, ejecutar el mismo commit base y este commit con la misma instancia, configuración, caché y número de muestras. Registrar JSON de cada corrida y medir además el proceso App Service/Blazor en QA; estas pruebas solo cubren servicios y SQL, no renderizado, circuitos SignalR ni latencias de red Azure.

## Límites de interpretación

- Eliminar consultas por mes no demuestra por sí solo un cambio en las fórmulas o valores históricos: la prueba debe comparar el snapshot de cada mes contra la ruta base en el benchmark de equivalencia antes/después.
- El promedio local no permite inferir capacidad de Azure SQL Serverless ni de App Service. La topología, límites de CPU/IO, latencia de red y reanudación SQL alteran la cola.
- El pico del interceptor es conexiones lógicas instrumentadas por EF; consultar métricas SQL Server para conexiones físicas y otras cargas.
- La caché continúa siendo local por instancia. Los escenarios solapados verifican límites de autorización de las claves locales, no sincronización de caché entre instancias.
- No se modificaron permisos, guard de escritura, coordinación de sync Buk, ni application locks. No se reemplaza la validación transaccional por datos cacheados.
