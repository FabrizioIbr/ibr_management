# 15 · Resultados de validación final SQL Server local

Fecha: 2026-12-11. Se ejecutó la validación solicitada contra la instancia local aislada, nunca Azure ni producción. Connection string temporal: `Server=localhost;Database=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=15;Max Pool Size=300`. Antes se verificó `PEAR-ETR3000058`, Enterprise Evaluation `17.0.1000.7`, base `master`. La variable se fijó únicamente en los procesos de prueba.

## Ejecución

Las cinco pruebas omitidas pasaron (5/5): `VacationWriteBenchmarkSqlServerTests`, `VacationTeamConcurrencySqlServerTests`, `VacationReadBenchmarkSqlServerTests` y las dos pruebas `VacationPlanningGateSqlServerTests`. El test de lectura tardó 14m43s y la repetición con salida detallada 15m20s. La prueba de escritura detallada tomó 1m03s. Los tests eliminan las bases sintéticas en `finally`; al terminar se verificó que no quedaran bases `ibr_*_benchmark_*`, `ibr_team_concurrency_*` ni `ibr_gate_*`.

## Capacidad de escritura y pool

50 escrituras sobre colaboradores diferentes, fixture sintético, una oleada por celda:

| Pool | Éxitos | Timeouts del pool | P50 | P95 | P99 | Pico de aperturas lógicas EF | Throughput |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 100 | 32/50 | 18 | 31,09 s | 31,55 s | N/D (50 muestras) | 101 | 1,58 ops/s |
| 200 | 50/50 | 0 | 1,18 s | 1,64 s | N/D (50 muestras) | 133 | 29,75 ops/s |
| 300 | 50/50 | 0 | 1,27 s | 1,74 s | N/D (50 muestras) | 136 | 28,14 ops/s |

En pool 100, concurrencias 1/10/20 completaron 1/1, 10/10 y 20/20. El mismo target a concurrencia 50 persiste un plan, rechaza 49 intentos, con un timeout adicional del pool. Pools 200/300 completaron todos los distintos. Para el mismo target, 10/20/50 intentos siempre persistieron exactamente un plan; el resto fueron rechazos funcionales controlados salvo ese timeout con pool 100. **Conclusión: pool 100 aún no soporta 50 escrituras simultáneas**: mejoró del resultado previo reportado 10/50 a 32/50, pero dejó 18 fallos y latencia P95 de 31,55 s. Esta evidencia no justifica por sí sola cambiar el pool de producción. En la instancia local, 200 y 300 sí completaron el fixture.

No hubo deadlocks. Las comprobaciones de persistencia confirmaron un plan aceptado por colaborador/fechas, atribución completa por los días del plan y cero planes sobrepuestos/duplicados.

### Comparación con el benchmark anterior

Benchmark previo documentado para pool 300: 50/50, P50 2,698 s, P95 3,928 s y 12,35 ops/s. Esta corrida: 50/50, P50 1,268 s, P95 1,742 s y 28,14 ops/s (P50 −53%, P95 −56%, throughput 2,28×). La ruta de validación final ahora reutiliza el `DbContext` transaccional y evita un contexto adicional. La comparación es indicativa: ambos corrieron contra la misma instancia local y misma forma de operación, pero la corrida nueva sembró 267 empleados para separar los tres pools y la anterior tenía un cohorte de 89; no es un control byte a byte.

El contador de aperturas lógicas midió 4 para una escritura aislada; con 10 distintas, 31; con 20, 55–60; y con 50, 133–136 (pool 200/300). El dato pool100=101 supera en uno la cota nominal y es un contador de callbacks EF, no de conexiones físicas; correlacionar en el servidor. El agotamiento de pool sí quedó confirmado directamente por la excepción SQLClient.

El benchmark anterior no tenía interceptor de conexiones activas; por tanto, no existe una lectura empírica comparable “antes” del número máximo de conexiones. El cambio elimina estructuralmente un contexto hijo de disponibilidad durante la transacción. Los valores de esta corrida son el máximo “después”; no se estima el “antes” sumando una conexión por escritura.

## Lectura, dashboard y snapshots

Lecturas frías de balances de 843 colaboradores: 20 oleadas, 17 comandos EF por carga fría (340/20), single-flight efectivo. Resultados:

| Concurrencia | Muestras | P50 | P95 | P99 | Asignaciones .NET del lote |
|---:|---:|---:|---:|---:|---:|
| 1 | 20 | 1,962 s | 2,029 s | N/D | 550,95 MB |
| 10 | 200 | 1,969 s | 2,021 s | 2,024 s | 551,04 MB |
| 20 | 400 | 1,974 s | 2,027 s | 2,028 s | 551,19 MB |
| 50 | 1.000 | 1,962 s | 2,023 s | 2,024 s | 551,57 MB |

Dashboard 843, caché fría, 20 muestras: P50 1,989 s, P95 2,037 s, 340 comandos totales (17 por carga), 559,10 MB asignados. El P50 reportado anteriormente para balances era 1,897 s; esta medición resulta +3,4%, por lo que no se demuestra una mejora de latencia fría a 843. Cache caliente produjo 0 comandos y latencias inferiores a 0,01 ms observables por el cronómetro. El servicio sí limita las 50 llamadas de la misma clave a una carga en frío.

En la ruta SQL Server de recálculo multi-mes, diciembre 2026 y enero/febrero 2027 devolvieron `[true,true,true]` en 182,86 ms. Fueron 22 comandos totales: **1 consulta de `Planificacion_Vacaciones` y 1 de `Solicitudes_Vacaciones`** para los tres meses.

## Caché fría con universos parcialmente solapados

Se ejecutaron 20 oleadas por celda; el universo de IDs de cada una de las 50 jerarquías se comparó con su subárbol autorizado y todas las comprobaciones pasaron. Todos los casos fríos generaron 17 comandos por operación; los calientes generaron cero.

| Claves simultáneas | Operaciones | P50 | P95 | P99 | Heap base | Heap incremental pre-GC | Heap retenido post-GC | Working set base → delta |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 10 | 200 | 752 ms | 1,377 ms | 1,416 ms | 27,82 MB | +34,14 MB | +22,22 MB | 215,50 → +29,12 MB |
| 20 | 400 | 1,536 s | 2,142 s | 2,428 s | 31,45 MB | +44,28 MB | +33,17 MB | 200,75 → +51,58 MB |
| 50 | 1.000 | 2,152 s | 3,417 s | 3,949 s | 30,59 MB | +81,34 MB | +62,53 MB | 222,57 → +74,11 MB |

Asignaciones acumuladas: 2.009/3.635/5.954 MB. El heap retenido representa aproximadamente 2,22/1,66/1,25 MB por clave para esos universos concretos, que no son iguales en tamaño. En las celdas calientes el GC liberó objetos de etapas anteriores, por eso los deltas de heap/working set resultan negativos; no son memoria negativa. El working set externo del proceso llegó aproximadamente a 316 MB durante la carga de 50 claves, incluyendo runtime y fases anteriores.

## Concurrencia e integridad

- 0 deadlocks en pools medidos y suites SQL de concurrencia.
- 0 sobreplanificación y 0 doble atribución: un plan válido por operación aceptada y atribución igual a sus días; duplicados sobre el mismo target rechazados.
- Planificación y conciliación concurrentes y coordinación con lock exclusivo de sync pasaron.
- Cero exposición entre universos autorizados en claves de caché solapadas.
- No se ejecutó Buk real; se probó el application lock local compartido/exclusivo.

## Conclusión técnica y límites

El pool 100 no soporta 50 escrituras en este patrón, aun con la conexión adicional de disponibilidad eliminada. Aumentar a 200 resolvió el fixture en esta instancia y 300 también; no se debe extrapolar a Azure sin sumar pools de todas las operaciones/instancias y medir conexiones físicas.

La caché caliente escala bien a 50 claves, aunque retener universos solapados elevó el heap ~62,5 MB sobre baseline. La lectura fría de 843 sigue en ~2 s; el dashboard frío también. El escenario futuro 3.500 tarda P50 ~6,2 s y asigna ~1,19 GB en 20 cargas frías del benchmark, evidenciando un límite de cálculo/materialización. No se modificaron índices ni consultas del CTE durante la validación.

Estas medidas son de SQL Server local Enterprise Evaluation y servicio .NET, no de Azure SQL Serverless/App Service. No cubren latencia de red, pausas/reanudaciones de Azure SQL, límites de CPU del SKU, circuitos Blazor ni renderizado navegador. El contador de conexiones EF es aproximado y P99 de escritura no se informa con solo 50 muestras.
