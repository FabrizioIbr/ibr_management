# Rendimiento de Planificación de Vacaciones

## Causa raíz

1. `VacationBalances.LoadAsync` cargaba saldos y, en seguida, llamaba a `GetMatrizAsync` independientemente de la pestaña activa. Por eso “Estado actual” pagaba el costo de reconciliar planes, cargar agenda, ledger, devengo y adelantos. La llamada estaba en `VacationBalances.razor`; se reemplazó por `LoadMatrixAsync`, disparada al abrir Planificación.
2. `VacationReservationBuilder.BuildAsync` precargaba datos del equipo, pero luego pedía `ProposeCoreAsync` para cada colaborador con reservas. Cada propuesta volvía a consultar empleado, períodos, movimientos, solicitudes aprobadas, revisiones y política Carry/Freeze. Esto causaba seis consultas por colaborador elegible, además de las consultas de equipo.
3. `GetMatrizCoreAsync` cargaba solicitudes, planes y Ledger V2 en lotes, pero dentro del ciclo de filas filtraba repetidamente las listas completas por EmployeeID. Esa parte era trabajo cuadrático en memoria, no N+1 SQL. También materializaba planes de solo lectura con tracking.

El Query Store documentado previamente registra consultas por empleado en la cadena Ledger V2; la línea base histórica más amplia está en [08-optimizacion-fase2-query-store.md](../infraestructura/optimizacion/08-optimizacion-fase2-query-store.md). El promedio de 45 ms por consulta proviene de los logs entregados para esta tarea. No representa una medición de una sesión actual de esta página.

## Cambios

- “Estado actual” solicita solo `GetBalancesAsync`. Planificación se calcula en el primer acceso a la pestaña y se conserva mientras siga abierta. Las solicitudes pendientes se crean al acceder a su pestaña; Planificación Detalle sigue cargándose solo al abrir el colaborador.
- Las propuestas FIFO de las reservas reciben empleado, períodos, movimientos, solicitudes, revisiones y política previamente cargados. Los insumos siguen usando la misma función FIFO, orden, corte, exclusiones y reglas Carry/Freeze.
- La política vencidos se resuelve una vez por cálculo de saldos. El constructor de reservas carga la política y las revisiones una vez por equipo.
- Solicitudes, planes y ledger de la matriz se indexan en `ILookup` por EmployeeID. Las consultas de planes usan `AsNoTracking`.
- Los guardados de planes invalidan la caché de saldos del equipo. La finalización de la sincronización Buk invalida saldos y vuelve a solicitar las vistas que ya estaban abiertas. Un cambio comunicado desde el detalle invalida y actualiza el estado actual.
- Se agregaron mediciones de duración para saldos, matriz y la carga inicial. La prueba sintética mide cantidad de comandos SQL, duración acumulada de ejecución SQL y duración total.

Archivos principales: [VacationBalances.razor](../../src/Ibr.Web/Components/Portals/ControlVacaciones/VacationBalances.razor), [VacationTeamService.cs](../../src/Ibr.Infrastructure/Vacations/VacationTeamService.cs), [VacationReservationBuilder.cs](../../src/Ibr.Infrastructure/Vacations/VacationReservationBuilder.cs), [VacationFifoProposalService.cs](../../src/Ibr.Infrastructure/Vacations/VacationFifoProposalService.cs), [OfficialV2PlanningLedgerReader.cs](../../src/Ibr.Infrastructure/Vacations/OpeningPlanning/OfficialV2PlanningLedgerReader.cs).

## Benchmark sintético

Ejecutado localmente con EF Core y SQLite en memoria; datos sintéticos, sin Buk, Azure ni base real. Se comparó el comportamiento individual anterior (propuesta FIFO por colaborador) con el constructor nuevo por lote. Se calentó el modelo antes de medir. El tiempo SQL es la suma del tiempo dentro del proveedor SQLite; el total incluye SQL y cálculo de aplicación.

| Colaboradores | Individual: comandos SQL | Batch: comandos SQL | Individual: SQL / total | Batch: SQL / total | Menos comandos |
|---:|---:|---:|---:|---:|---:|
| 14 | 89 | 8 | 8.39 / 77 ms | 1.26 / 10 ms | 91.0% |
| 68 | 413 | 8 | 36.25 / 242 ms | 2.08 / 17 ms | 98.1% |
| 150 | 905 | 8 | 85.69 / 477 ms | 4.50 / 30 ms | 99.1% |
| 300 | 1,805 | 8 | 139.78 / 728 ms | 8.79 / 44 ms | 99.6% |

El escenario anterior simula las cinco lecturas de equipo del constructor de reservas y seis comandos por cada colaborador con solicitudes aprobadas. El lote usa ocho comandos para todo el equipo, independientemente de la cantidad de colaboradores de estas pruebas. Estos resultados prueban que esa ruta escala por lote; no predicen la latencia de SQL Server ni el costo de reconciliar la matriz.

La carga inicial anterior siempre ejecutaba `GetMatrizAsync`; ahora ejecuta cero llamadas de matriz hasta abrir la pestaña. No había trazas autorizadas que permitieran medir el número y tiempo total de comandos de esa matriz antes del cambio. El renderizado del navegador tampoco se midió en una sesión autenticada, por lo que no se activó virtualización.

## Pruebas y equivalencia

La prueba del benchmark comprueba reservas para 14, 68, 150 y 300 colaboradores. Otra prueba verifica que dos empleados generan una sola consulta de revisiones y no más de 12 comandos para el lote. Las pruebas existentes de propuesta FIFO, Carry/Freeze, consistencia de planificación, riesgos de matriz, consumidor Ledger V2 y navegación UI siguen pasando: 47 pruebas focalizadas.

No se modificaron las reglas FIFO, Ledger V2, Carry/Freeze, bloques 7/8/15, conciliación Buk, indicadores ni fechas de vencimiento. No se añadieron índices, migraciones o cambios de esquema.

## Validación pendiente en QA autenticado

El benchmark sintético no sustituye la medición de una sesión real con SQL Server. En QA se deben comparar una ventana equivalente antes/después con duración inicial, cantidad y duración acumulada SQL, tiempos de cálculo y renderizado para Estado actual, primer acceso a Planificación, solicitudes pendientes y detalle individual; usar equipos de 14, 68, 150 y 300 cuando existan. Los logs nuevos registran duración total de saldos y matriz; Query Store debe proporcionar los comandos y tiempo acumulado SQL.
