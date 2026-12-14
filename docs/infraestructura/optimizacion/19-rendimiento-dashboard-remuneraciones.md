# 19 · Rendimiento de conciliación de Remuneraciones

Fecha de validación: 2026-12-12. Alcance exclusivo de lectura, diagnóstico y reutilización del resultado de conciliación. Los benchmarks crean y eliminan una base SQL Server local sintética; no conectan a Azure ni a producción. No se cambian tablas, migraciones, reglas contables, Ledger, clasificación, FIFO, fraccionamiento ni Indicadores.

## Auditoría del flujo anterior

`VacationManagementService.GetDashboardAsync` cargaba las fuentes en lotes, construía todos los hallazgos de cada colaborador operativo y luego aplicaba búsqueda, categoría y página en memoria. No era un N+1 SQL por empleado: la primera carga hacía 22 comandos SQL y una llamada agrupada a `OfficialV2PlanningLedgerReader`. Sin embargo, cada cambio de página, búsqueda o categoría repetía los 22 comandos, la lectura oficial y el diagnóstico del universo entero.

El expediente individual ejecutaba 21 comandos y una lectura oficial para un colaborador. La actualización tras una regularización requería 22 comandos para el dashboard más los 21 del expediente. `OperationalIssueList` solicitaba un nuevo dashboard al cambiar parámetros; no retenía un snapshot entre interacciones.

Se encontraron recorridos repetidos en memoria: evidencia Buk filtrada por empleado dentro del bucle de colaboradores, búsquedas repetidas de empleados para bloqueos/excepciones, comparación de compras contra todos los movimientos y recorrido del Ledger completo al generar evidencia para empleados sin movimientos. Se sustituyeron por diccionarios, conjuntos y lookups. La carga del lector oficial sigue siendo una llamada por dashboard.

Las consultas cargan por fuente en lotes y no por fila. En fixtures de 150 y 843 colaboradores, el máximo observado fue 150 y 900 parámetros SQL, respectivamente, por debajo del límite de SQL Server de 2.100. Para 3.500, EF Core usó `OPENJSON` (95 sentencias observadas con ese patrón en la carga fría), con máximo de 1 parámetro. El interceptor contabiliza filas materializadas por tablas; la carga de dashboard de 3.500 retornó por cinco muestras 52.500 filas de Movimientos, 17.500 de evidencia Buk, 35.000 de Ledger y 52.500 de Empleados. Cada cifra es el total de cinco ejecuciones; equivale a 10/5/7/10 filas, respectivamente, por colaborador y llamada.

El fixture sintético no contiene solicitudes, asignaciones, compras ni acumulaciones; por ello no mide el costo de reservas con una planificación futura densa. Sí prueba la ruta real del lector oficial y los volúmenes requeridos de colaboradores. Las cifras de filas/materialización no deben extrapolarse a un histórico con muchos movimientos por persona.

## Cambio aplicado

- El dashboard comparte un snapshot de fuentes y hallazgos durante 10 segundos en `IMemoryCache`. Filtros, búsqueda, KPIs y paginación reutilizan ese snapshot.
- Un `SemaphoreSlim` coordina la carga fría concurrente: ocho solicitudes simultáneas de la misma instancia producen una sola carga de 22 comandos.
- La caché se invalida por `FunctionalCacheRefreshSignal` tras una regularización y al completar una sincronización Buk que cambia proyecciones, solicitudes, Ledger o saldos; también cuando se actualizan definiciones Buk.
- El snapshot se asocia al tag `source:vacation-management`. Un contador de generación impide publicar una lectura que haya quedado obsoleta por una invalidación concurrente.
- El expediente individual conserva su lectura focalizada y no depende del snapshot del dashboard.

La caché es local a cada proceso. La notificación Buk y la invalidación por regularización alcanzan la instancia que ejecuta el cambio; no se añadió coordinación distribuida. En varias instancias, una instancia distinta puede servir su snapshot anterior hasta su TTL máximo de 10 segundos. Esto no cambia validaciones contables ni escrituras, que siguen leyendo la base en sus flujos transaccionales.

## Mediciones SQL Server local

Cada celda usa cinco muestras y un fixture sintético de 150, 843 o 3.500 colaboradores elegibles. P95 con cinco muestras es el máximo observado, no un percentil estable de producción. P50/P95 se expresan en ms. La línea base corresponde a la versión sin snapshot; las muestras optimizadas usan el mismo diseño de fixture, con el snapshot habilitado. El host SQL local y los procesos de prueba comparten variabilidad de carga; las cifras son orientativas para comparar el número de consultas y la diferencia caliente/fría.

| Colaboradores | Interacción | Antes P50/P95 | Después P50/P95 | SQL antes → después | Diagnósticos/lector después |
|---:|---|---:|---:|---:|---:|
| 150 | Primera carga | 81,27 / 929,17 | 72,32 / 12.279,55 | 22 → 22 | 150 / 1 |
| 150 | Repetición | 81,55 / 87,20 | 0,08 / 0,67 | 22 → 0 | 0 / 0 |
| 150 | Página | 80,40 / 89,89 | 0,09 / 0,71 | 22 → 0 | 0 / 0 |
| 150 | Categoría | 75,98 / 81,58 | 0,10 / 0,93 | 22 → 0 | 0 / 0 |
| 150 | Búsqueda | 79,50 / 80,65 | 0,02 / 0,84 | 22 → 0 | 0 / 0 |
| 150 | Expediente | 13,65 / 111,93 | 10,31 / 115,21 | 21 → 21 | 1 / 1 |
| 150 | Invalidar y recalcular dashboard + expediente | 95,13 / 99,64 | 88,84 / 101,67 | 43 → 43 | 151 / 2 |
| 843 | Primera carga | 814,85 / 4.315,02 | 821,69 / 4.359,22 | 22 → 22 | 843 / 1 |
| 843 | Repetición | 1.080,19 / 5.554,83 | 0,44 / 0,55 | 22 → 0 | 0 / 0 |
| 843 | Página | 817,43 / 838,25 | 0,38 / 0,48 | 22 → 0 | 0 / 0 |
| 843 | Categoría | 820,13 / 853,13 | 0,39 / 0,80 | 22 → 0 | 0 / 0 |
| 843 | Búsqueda | 807,20 / 855,65 | 0,09 / 0,22 | 22 → 0 | 0 / 0 |
| 843 | Expediente | 9,74 / 64,63 | 7,67 / 12,80 | 21 → 21 | 1 / 1 |
| 843 | Invalidar y recalcular dashboard + expediente | 806,38 / 852,15 | 819,27 / 866,08 | 43 → 43 | 844 / 2 |
| 3.500 | Primera carga | 446,95 / 562,38 | 351,43 / 494,10 | 22 → 22 | 3.500 / 1 |
| 3.500 | Repetición | 464,15 / 491,25 | 2,34 / 3,51 | 22 → 0 | 0 / 0 |
| 3.500 | Página | 434,25 / 454,65 | 2,31 / 2,38 | 22 → 0 | 0 / 0 |
| 3.500 | Categoría | 452,54 / 466,42 | 1,50 / 2,79 | 22 → 0 | 0 / 0 |
| 3.500 | Búsqueda | 449,07 / 484,35 | 0,21 / 0,29 | 22 → 0 | 0 / 0 |
| 3.500 | Expediente | 7,66 / 10,03 | 8,50 / 15,14 | 21 → 21 | 1 / 1 |
| 3.500 | Invalidar y recalcular dashboard + expediente | 442,70 / 471,42 | 377,22 / 394,88 | 43 → 43 | 3.501 / 2 |

La corrida optimizada más reciente tuvo un outlier aislado de 12,28 s en una de cinco primeras cargas a 150 colaboradores; su P50 fue 72 ms. Una ejecución anterior había registrado P95 929 ms. No se descarta el outlier: indica variabilidad local que impide certificar percentiles de cola con solo cinco muestras. No se afirma una mejora de latencia fría uniforme: a 150/843 los P50 fríos quedaron esencialmente iguales; a 3.500 la mediana fría bajó en esta ejecución. El beneficio medible y consistente es evitar carga y diagnóstico global en interacciones calientes.

La asignación acumulada del escenario de repetición a 3.500 bajó de 508,59 MB/5 operaciones a 2,05 MB/5. A 843: 213,59 a 0,52 MB; a 150: 42,30 a 0,16 MB. El heap retenido por el snapshot tras GC fue ~9,93 MB a 3.500, ~2,41 MB a 843 y ~1,70 MB a 150 en las muestras frías. El dato de memoria retenida es diferencia de heap administrado antes/después de GC en el proceso de prueba, no working set ni memoria de Azure.

Ocho llamadas simultáneas de dashboard frío dieron 22 comandos totales en el caso optimizado, con un lector oficial y un diagnóstico por colaborador, en lugar de multiplicar la carga por ocho. En la apertura individual no se observa N+1 de empleados: se mide una ruta focalizada de 21 comandos, no 21 por colaborador.

## Equivalencia e invalidación

La prueba `Dashboard_reusa_snapshot_y_lo_invalida_con_cambios_de_colaborador_o_fuente` compara el fingerprint del dashboard sin caché y con snapshot para el primer resultado, página 2 y filtro de categoría: KPIs, áreas, hallazgos, recomendaciones, evidencia, trazabilidad y resultados resueltos. Luego notifica cambio del colaborador y cambio global de fuente y verifica que nombre y evidencia Buk se actualizan. Las pruebas focalizadas de `VacationManagementServiceTests` pasan 18/18.

El benchmark SQL mide invalidación posterior a cambio y posterior a sync Buk: ambas causan nueva lectura global cuando se solicita dashboard. El test valida el callback de invalidación; no ejecuta una sincronización real con Buk. No se sincroniza con Buk durante pruebas y no se accede a producción.

## Validación ejecutada

- `VacationManagementServiceTests`: 18/18 correctas.
- `OfficialV2PlanningLedgerReaderTests` y `VacationSyncServiceTests`: 79/79 correctas.
- `VacationManagementPerformanceSqlServerTests`: 1/1 correcta en `PEAR-ETR3000058`, base desechable con nombre aleatorio, población 150/843/3.500 y eliminación en `finally`. Se fijó `CommandTimeout(120)` solo en las opciones del fixture de rendimiento para SQL Server local. Una corrida inicial alcanzó el timeout predeterminado durante la lectura de scopes de revisión; la repetición ampliada terminó y produjo el reporte.
- `dotnet build src/Ibr.Web/Ibr.Web.csproj --no-restore --verbosity quiet`: correcto, cero advertencias y cero errores.
- `git diff --check` sobre los archivos de esta tarea: correcto.

El test de rendimiento verifica además caché fría, repetición, cambio de página/categoría, búsqueda, lectura individual, invalidación de regularización, invalidación tras sync Buk y ocho llamadas frías concurrentes. Las bases `ibr_remuneraciones_perf_*` se eliminan en `finally`.

## Veredicto

**APTO para reducir el costo de filtros, búsquedas y paginación en una instancia.** La ruta fría y la actualización posterior siguen teniendo 22 comandos de dashboard y el expediente 21; no se optimizó esa carga para evitar cambiar el alcance. La equivalencia está cubierta por prueba focalizada y la invalidación por eventos de regularización/sync y TTL está implementada.

La evidencia no certifica latencia de producción, reservas densas, comportamiento de varias instancias ni invalidación remota inmediata. La caché compartida entre instancias requeriría mecanismo distribuido, expresamente fuera del alcance. No se cambia esquema, no se ejecutan escrituras productivas ni se altera el trabajo de Indicadores.
