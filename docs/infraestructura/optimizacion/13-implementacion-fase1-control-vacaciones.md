# 13 · Implementación Fase 1 — lecturas de Control de Vacaciones

> Seguimiento: la fase focalizada posterior sobre conexiones, recálculo mensual de snapshots y medición de memoria está documentada en [14](14-fase-final-conexiones-snapshots-memoria.md). Ese seguimiento amplía la decisión histórica de esta fase sobre QueryID 3150/3151.

> Cambios locales: 2026-12-11. Se implementaron optimizaciones de lectura y pruebas focalizadas. No se modificaron esquema, Azure, Alertas, Indicadores, Ledger V2, FIFO, reglas 7/8/15 ni capacidades. La validación concurrente agregó el orden previo de locks de elegibilidad (sin cambiar reglas) y benchmarks de lectura/escritura. El checkout ya contenía otros cambios sin commit; no se atribuyen a esta fase.

## 1. Evidencia de producción y consultas 3150/3151

Los datos de Azure aportados para esta fase son 1.275 empleados, 2.718 filas en LedgerFinal, 9.680 movimientos, 5.272 solicitudes, 311 planes y ~26 MB reservados. Los QueryID son contadores acumulados; no permiten atribuir por sí solos una operación ni decir cuántas sentencias genera el código de hoy.

| QueryID | Evidencia reportada | Lectura de esta fase |
|---|---|---|
| 3150 | 49.061 ejecuciones, planes por empleado, última ejecución 11/12 | Coincide con la carga de planes por empleado en el recálculo de snapshot descrito abajo; no se cambia Indicadores. |
| 3151 / plan 186 | 35.849 ejecuciones, solicitudes por empleado, última ejecución 11/12 | Coincide con la carga de solicitudes por empleado en `RecalcularEmpleadoAsync`; queda fuera de alcance de código. |
| 2980 | 46.650 lecturas individuales de Ledger, última ejecución 04/12 | Posible forma anterior a la lectura agrupada; confirmar texto/plan y releases en Query Store. |
| 8929 | 21 ejecuciones agrupadas, duración media reportada 231 ms | Indicio pequeño de lectura agrupada; no demuestra que sustituyó por completo a 2980. |

En el código actual, las formas de planes y solicitudes por empleado corresponden a `IndicatorSnapshotService.RecalcularEmpleadoAsync`: lectura de planes por empleado y lectura de solicitudes por empleado (líneas cercanas a 552 y 557). Ese método se llama desde el refresco de snapshots operativos; históricamente el fan-out se multiplicó por empleado/mes, según `08` y la captura de Fase 3.1 en `10`. La ruta no se modificó porque esta fase excluye Indicadores. Antes de optimizarla en una fase futura, confirmar Query Store posterior y respetar ese límite funcional.

QueryID 2980 tuvo última ejecución reportada el 04/12, por lo que podría pertenecer a la implementación anterior de lectura individual del ledger. QueryID 8929 reporta 21 ejecuciones agrupadas, media 231 ms. No se declara que 2980 esté eliminado ni que 8929 sea una operación de la matriz sin texto SQL/planes y ventana de retención. La mejora de detalle que sigue reutiliza la carga de saldo por target en la ruta actual; no cambia Ledger V2.

## 2. Cambios implementados

| Archivo | Cambio | Semántica preservada |
|---|---|---|
| `VacationTeamService.cs` | `GetDashboardFiltersAsync` deriva managers desde un `HashSet`; `FilterTeam` construye hijos por jefe y recorre BFS con un `HashSet` de visitados. | Opera solo sobre el equipo ya autorizado y mantiene al manager seleccionado y sus descendientes transitivos, luego aplica área/cargo. |
| `VacationTeamService.cs` | Dashboard filtrado determina primero los IDs del universo autorizado y calcula saldos solo para esa selección. Los KPIs, ranking, miembros y sumas se construyen en un único recorrido de balances. | El dashboard sin filtros sigue usando la caché por equipo. Matriz diferida no se adelanta. |
| `VacationTeamService.cs` | El detalle calcula el balance del colaborador target, no todos los balances del jefe. Pasa el balance y snapshot Ledger ya leído a la construcción del contexto de planificación. | La autorización del target se valida en `GetTeamEmployeesAsync`; el target fuera de ámbito produce resultado vacío/null. Lecturas usadas para escritura no se cachean ni sustituyen validación final. |
| `VacationFractionationService.cs` | `SimulatePlansAsync` carga diagnósticos de disponibilidad/fraccionamiento una vez y simula rangos y agrupación por período en memoria. | Se reutiliza el mismo motor y diagnóstico; la validación al guardar vuelve a leer/validar disponibilidad bajo transacción y application lock. |
| `VacationTeamService.cs`, `FunctionalCacheRefreshSignal.cs` | Caché fría de balances usa single-flight por universo de jefe. La invalidación local y cache-refresh avanzan generación; una carga anterior no publica resultado después de invalidación. | TTL 20 s, misma clave y ámbito, misma invalidación selectiva. Sin Redis/caché distribuida. |
| `VacationDashboardClassificationTests.cs` | Equivalencia de grupo anidado, una sola carga para 10 lecturas frías y carrera invalidación/carga. | No se omiten filtros ni permisos. |
| `VacationFractionationServiceTests.cs` | Compara la simulación agregada de dos alternativas con el recorrido anterior repetido. | Compara días solicitados y piernas/distribuciones; conserva resultado funcional. |
| `VacationTeamConcurrencySqlServerTests.cs`, `VacationPlanningGateSqlServerTests.cs` | Pruebas aisladas para matriz/conciliación concurrente con planificación, escrituras de empleados distintos, doble planificación, 50 lecturas frías y exclusión contra sync Buk. | Cada prueba SQL crea y elimina una BD temporal; requiere `IBR_SQLSERVER_TEST_CONNECTION`. |
| `VacationReadBenchmarkSqlServerTests.cs` | Benchmark sintético de saldos para equipos de 15, 150, 843 y 3.500, concurrencia de 1, 10, 20 y 50, caché fría/caliente, 20 oleadas. | Usa solo la instancia configurada para pruebas y una base temporal única. No lee ni modifica datos reales. |
| `VacationWriteBenchmarkSqlServerTests.cs` | Benchmark de escritura concurrente: colaboradores distintos y mismo colaborador con 1, 10, 20 y 50 operaciones; mide transacción, conflictos, deadlocks y verifica plan/atribución. | Base temporal única; mismos servicios y locks que producción. No toca datos reales. |
| `VacationTeamService.cs` | Antes de insertar el plan se adquieren las locks de elegibilidad del fraccionamiento en el mismo orden que `SaveAsync`. | Corrige inversión de orden `Planificacion_Vacaciones` ↔ `EmpleadoPeriodos` que producía deadlock 1205 entre planes de empleados distintos. No cambia reglas ni capacidades. |

### Complejidad estructural

- Lista de managers: de búsquedas anidadas O(E²) a una construcción HashSet O(E).
- Descendencia por grupo: de escanear repetidamente todos los empleados O(E·d), hasta O(E²) en cadena, a índice de hijos O(E) más recorrido O(subárbol).
- KPI/ranking dashboard: varias pasadas de balances reducidas a un recorrido O(E), más el ordenamiento del top de riesgo.
- Simulación de M rangos repartidos en G períodos: antes hasta M+G construcciones de diagnóstico/lecturas; ahora una construcción y M+G simulaciones en memoria. Prueba de dos rangos del mismo período compara 3 cargas con 1.
- Detalle individual: la fase de saldo pasa de calcular/materializar E balances a un target (1), más las lecturas específicas de la vista. El contexto reusa el snapshot ya cargado para no pedir Ledger otra vez.
- Cache cold de la misma clave: hasta U cálculos concurrentes pasan a 1; operaciones de claves distintas siguen ejecutándose en paralelo. Invalidation nunca bloquea el cálculo esperando el semaphore: solo avanza generación y quita entrada.

Las cotas describen el algoritmo. No son una promesa de aceleración en milisegundos ni cambian complejidad SQL de los orígenes.

## 3. Mediciones antes/después disponibles

| Caso | Antes | Después | Medición y alcance |
|---|---:|---:|---|
| Simular 2 alternativas dentro de un período | 3 construcciones del diagnóstico (una por rango y otra para el agregado) | 1 construcción | Prueba SQLite con interceptor EF: comandos del método nuevo = un tercio del recorrido previo simulado. Días solicitados 15 y piernas agregadas comparadas. |
| 10 lecturas frías de balances con mismo equipo/cache | hasta 10 cálculos concurrentes por patrón | 1 cálculo | Prueba SQLite: total de comandos interceptados concurrentemente igual al de una lectura fría con el mismo estado de caché de equipo. |
| Invalidar durante carga en curso | podía dejar la entrada calculada después de invalidación | la generación impide publicar esa entrada | Interceptor bloqueante: después de resolver la lectura en vuelo, la siguiente llamada emite consultas y recalcula. |
| Grupo gerencial anidado | algoritmos con pasadas/búsquedas repetidas | recorrido BFS | Prueba de equivalencia observable: manager 2, subordinado 8, colaborador 9; IDs de grupo y resultados del dashboard conservan el universo permitido. |

El contador EF intercepta comandos ejecutados mediante EF Core; no intercepta el CTE de `TeamHierarchy`, que usa `DbConnection.CreateCommand()` directamente. Los conteos de estas pruebas son comparaciones focalizadas, no el total SQL del portal.

Las cifras de latencia, SQL, memoria y CPU de SQL Server están en la sección 4. Se obtuvieron en una instancia local aislada, no en producción. La línea base se ejecutó desde el commit `cc9697f` en un worktree temporal, con 5 oleadas para acotar el costo; no es una medición de producción ni mide render Blazor.

## 4. Pruebas SQL Server aisladas y benchmark reproducible (ejecutados)

Las cuatro pruebas que antes se omitían se ejecutaron el 2026-12-11 contra una instancia local aislada de SQL Server (Enterprise Evaluation 17.0, `localhost`, autenticación Windows), no contra Azure ni producción. Se usó una base de conexión existente solo como origen; cada prueba crea y elimina su propia base `ibr_*`.

### 4.1 Instrucciones mínimas para una base Developer aislada

1. Usar una instancia SQL Server 2019/2022/2025 Developer o Express local o de QA, dedicada a pruebas. No usar el servidor de producción.
2. Crear un login con permiso `dbcreator` (o `CREATE DATABASE`) únicamente en esa instancia.
3. Verificar la instancia antes de configurar:

```sql
SELECT @@SERVERNAME, SERVERPROPERTY('Edition'), SERVERPROPERTY('ProductVersion');
```

4. Exportar la conexión en el terminal de pruebas. `Database` puede apuntar a una base existente o a `master`; el benchmark crea su propia base temporal:

```powershell
$env:IBR_SQLSERVER_TEST_CONNECTION = "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;Encrypt=True;Connect Timeout=30;Max Pool Size=300"
```

5. Ejecutar solo los filtros necesarios:

```powershell
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationTeamConcurrencySqlServerTests|FullyQualifiedName~VacationPlanningGateSqlServerTests"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationReadBenchmarkSqlServerTests"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationWriteBenchmarkSqlServerTests"
dotnet test tests/Ibr.Tests/Ibr.Tests.csproj --no-restore --filter "FullyQualifiedName~VacationFractionationSqlServerTests"
```

6. Si una ejecución se interrumpe, eliminar solo las bases temporales `ibr_read_benchmark_*`, `ibr_write_benchmark_*`, `ibr_team_concurrency_*`, `ibr_gate_*` e `ibr_fractionation_*`. Las pruebas normales las eliminan en `finally`.

`Max Pool Size=300` solo es necesario para la celda de escritura de 50 operaciones; con el pool por defecto (100) la propia presión de conexiones produce timeouts de pool (medido: 40/50 fallos), no errores SQL de negocio.

### 4.2 Fixtures sintéticos reproducibles

- Lectura: un jefe raíz y equipos de 15, 150, 843 y 3.500 colaboradores. Cada colaborador recibe 2 filas de `Vacaciones_LedgerFinal` y 4 solicitudes. 20 oleadas por celda, caché fría y caliente, concurrencia 1/10/20/50.
- Escritura: 50 + 20 + 10 + 1 + 8 colaboradores sintéticos; cada uno con 30 días de ledger, `EmpleadoPeriodos`, política `FixedFlexible7815` y plan `Fixed7` de 7 días. Reloj fijo 2026-12-11 y fechas de plan 2026-12-15.
- Todas las bases se crean con la migración real 89 y el esquema de soporte EF, se llenan por código y se eliminan al terminar. Son reproducibles en cualquier instancia aislada.

### 4.3 Resultados medidos — lectura de saldos

Después de Fase 1, caché fría. `Comandos` es el total de comandos EF de la celda (20 oleadas); equivale a 18 comandos por carga fría. P95/P99 se informan cuando hay muestras suficientes.

| Equipo | Conc. | P50 ms | P95 ms | P99 ms | Comandos | SQL ms | ops/s | .NET MB |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 15 | 1 | 65,46 | 116,81 | — | 360 | 494,91 | 8,96 | 30,34 |
| 15 | 10 | 72,52 | 86,48 | 87,98 | 360 | 282,75 | 138,72 | 24,91 |
| 15 | 20 | 61,88 | 71,11 | 73,72 | 360 | 230,47 | 321,95 | 24,94 |
| 15 | 50 | 58,48 | 65,73 | 70,38 | 360 | 217,44 | 836,96 | 25,18 |
| 150 | 1 | 312,60 | 334,79 | — | 360 | 1.150,13 | 3,01 | 109,60 |
| 150 | 10 | 312,14 | 382,81 | 1.859,89 | 360 | 1.173,75 | 25,48 | 109,69 |
| 150 | 20 | 312,62 | 323,18 | 344,45 | 360 | 758,94 | 63,98 | 109,82 |
| 150 | 50 | 309,28 | 322,24 | 333,08 | 360 | 786,02 | 160,94 | 110,19 |
| 843 | 1 | 1.892,97 | 1.907,34 | — | 360 | 13.874,34 | 0,49 | 552,68 |
| 843 | 10 | 1.897,24 | 2.984,07 | 4.705,88 | 360 | 14.557,20 | 4,78 | 552,80 |
| 843 | 20 | 1.888,04 | 2.219,35 | 5.237,99 | 360 | 14.352,40 | 9,66 | 552,91 |
| 843 | 50 | 1.906,94 | 1.936,35 | 1.951,57 | 360 | 10.691,56 | 26,23 | 553,29 |
| 3.500 | 1 | 5.779,67 | 5.889,04 | — | 360 | 3.015,41 | 0,17 | 1.119,31 |
| 3.500 | 10 | 5.810,68 | 5.948,33 | 6.204,77 | 360 | 3.137,44 | 1,71 | 1.119,40 |
| 3.500 | 20 | 5.769,80 | 6.062,22 | 6.250,11 | 360 | 3.178,57 | 3,45 | 1.119,49 |
| 3.500 | 50 | 5.780,17 | 5.899,15 | 9.060,89 | 360 | 2.815,78 | 8,41 | 1.119,88 |

Caché caliente: P50/P95/P99 = 0 ms y 0 comandos en todas las celdas. El single-flight mantiene 18 comandos por oleada fría sin importar la concurrencia (360 totales en 20 oleadas).

Antes/después de Fase 1 con la misma instancia. La línea base se ejecutó en el commit `cc9697f` con 5 oleadas y concurrencia 1/10 para acotar el costo; no se reconstruyó un binario distinto.

| Equipo | Conc. | Antes P50 ms | Después P50 ms | Antes comandos | Después comandos | Antes ops/s | Después ops/s |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 15 | 1 | 65,69 | 65,46 | 90 | 360 (20 oleadas) | 4,90 | 8,96 |
| 15 | 10 | 73,07 | 72,52 | 900 | 360 | 84,24 | 138,72 |
| 150 | 1 | 354,82 | 312,60 | 90 | 360 | 2,41 | 3,01 |
| 150 | 10 | 609,73 | 312,14 | 900 | 360 | 10,39 | 25,48 |
| 843 | 1 | 1.910,49 | 1.892,97 | 90 | 360 | 0,39 | 0,49 |
| 843 | 10 | 3.706,63 | 1.897,24 | 900 | 360 | 1,55 | 4,78 |
| 3.500 | 1 | 5.718,63 | 5.779,67 | 90 | 360 | 0,17 | 0,17 |
| 3.500 | 10 | 13.028,79 | 5.810,68 | 900 | 360 | 0,54 | 1,71 |

La diferencia en concurrencia es el single-flight: antes 10 lecturas frías simultáneas ejecutaban 10 cálculos (900 comandos en 5 oleadas); después ejecutan 1 (18 comandos por oleada). En concurrencia 1 el costo por cálculo es equivalente.

### 4.4 Resultados medidos — escritura concurrente

Después del ajuste de orden de locks, con `Max Pool Size=300`. Cada operación guarda un plan `Fixed7` de 7 días y su atribución.

| Escenario | Conc. | Éxitos | Conflictos | Deadlocks | P50 ms | P95 ms | Tx P50 ms | Tx P95 ms | SQL cmds | ops/s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Colaboradores distintos | 1 | 1 | 0 | 0 | 1.571,24 | — | 1.158,29 | — | 187 | 0,64 |
| Colaboradores distintos | 10 | 10 | 0 | 0 | 726,99 | — | 641,66 | — | 1.870 | 10,10 |
| Colaboradores distintos | 20 | 20 | 0 | 0 | 1.147,92 | 1.631,42 | 1.115,79 | 1.527,21 | 3.740 | 11,82 |
| Colaboradores distintos | 50 | 50 | 0 | 0 | 2.697,94 | 3.928,22 | 2.628,31 | 3.832,37 | 9.350 | 12,35 |
| Mismo colaborador | 1 | 1 | 0 | 0 | 177,95 | — | 163,64 | — | 187 | 5,61 |
| Mismo colaborador | 10 | 1 | 9 | 0 | 358,76 | — | 206,26 | — | 484 | 19,73 |
| Mismo colaborador | 20 | 1 | 19 | 0 | 449,72 | 721,70 | 176,85 | — | 814 | 26,46 |
| Mismo colaborador | 50 | 1 | 49 | 0 | 981,06 | 1.648,68 | 224,97 | — | 1.804 | 29,03 |

Verificación posterior: el número de planes persistidos coincide con los éxitos; cada plan tiene atribuciones por exactamente sus días; no hay planes duplicados para el mismo colaborador/fecha; el mismo colaborador solo admite 1 plan y el resto se rechaza sin sobreplanificar. Los conflictos del mismo colaborador son rechazos controlados por disponibilidad, no pérdida de actualizaciones.

Antes del ajuste se reprodujo deadlock 1205 dos veces: una transacción insertaba `Planificacion_Vacaciones` y esperaba `EmpleadoPeriodos`, mientras la otra tomaba `EmpleadoPeriodos` y esperaba el plan. El grafo de SQL Server confirmó la inversión. Tras adquirir las locks de elegibilidad antes del insert, 0 deadlocks en todas las celdas.

### 4.5 QueryID 3150 y 3151

Se confirma que **mantienen fan-out por empleado y por mes**. `IndicatorSnapshotService.RecalcularEmpleadoAsync` ejecuta una lectura de planes y una de solicitudes por colaborador (líneas cercanas a 552 y 557). `VacationTeamService.RefrescarSnapshotAsync` lo invoca para el mes actual, cada mes del rango planificado y cada mes de vencimiento del ledger. Fase 1 no modificó Indicadores ni esa ruta; los QueryID siguen siendo contadores acumulados de esa forma. Para atribuir frecuencia post-Fase 3.1 hay que correlacionar texto/plan en Query Store durante una ventana de QA.

## 5. Límites y siguiente paso

- Mediciones obtenidas en SQL Server local aislado, no en producción ni Azure. No sustituyen una prueba de carga con la topología real.
- La comparación antes/después de lectura usa 5 oleadas en la línea base y 20 en la versión optimizada para acotar tiempo; P50 y comandos/oleada son comparables.
- La celda de escritura de 50 operaciones requiere pool ampliado; con pool 100 se midió saturación de pool (10/50 éxitos). Ajustar el pool es configuración de QA/hosting, no una regla de negocio.
- La invalidación de caché sigue siendo por instancia. No hay caché distribuida y no se altera la arquitectura multiinstancia.
- Los QueryID 3150/3151 quedan identificados en Indicadores y fuera de este cambio. Confirmar texto/plan y frecuencia post-Fase 3.1 antes de decidir si requieren otra optimización autorizada.
- No se modifican Indicadores, Alertas, sincronización Buk ni cálculos ledger. La prueba de coordinación cubre el lock compartido/exclusivo, pero el sync no se ejecutó en Azure/Buk.
- No se midió render Blazor/navegador; estas cifras son servicio + SQL Server. Para el portal completo, capturar trazas de una página autenticada en QA.
