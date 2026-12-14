# 11 · Auditoría integral de rendimiento, escalabilidad y concurrencia — Control de Vacaciones

> Corte: 2026-12-11 (hora de Lima). Auditoría estática del checkout disponible y recopilación de mediciones existentes. No se ejecutó carga, no se conectó a Azure/SQL/Buk, no se modificó comportamiento funcional ni esquema. El repositorio ya tenía numerosos cambios locales sin commit al iniciar; se preservaron y el código descrito es el árbol inspeccionado, no una atribución histórica.

> La implementación focalizada posterior está documentada en `13-implementacion-fase1-control-vacaciones.md`; leerla junto con este diagnóstico para el estado actualizado de filtros, detalle, simulación y caché.

## 1. Alcance, evidencia y límites

Se revisaron caminos en `VacationTeamService`, `VacationPlanningDataSource`, `VacationFractionationService`, `VacationPlanningAvailabilityService`, `VacationConciliationService`, `VacationPlanReconciler`, componentes Blazor de Control de Vacaciones, configuración EF/SQL, caché, locks e instrumentación. Para el contexto previo ver `01`–`10` de esta carpeta, en especial auditoría de queries, diagnóstico SQL, Query Store y Fase 3.1.

Etiquetas: **comprobado en código** describe una ruta/patrón, no su impacto medido; **medido en pruebas** indica un resultado documentado con SQLite/interceptores; **reportado** es contexto entregado por el solicitante; **pendiente** requiere telemetría, base aislada o configuración efectiva. Los 68.000 registros y equipos de 843 son reportados. No hay mediciones p50/p95/p99, CPU, memoria, throughput o tiempos SQL de Azure adjuntos a este diagnóstico.

## 2. Mapa del camino crítico

```text
Dashboard
  filtros del equipo ──> GetDashboardFiltersAsync
  saldos del equipo ───> GetBalancesAsync [caché 20 s] ─> ComputeBalancesAsync
  KPIs/ranking ─────────> proyecciones LINQ sobre saldos

Matriz (carga diferida)
  GetMatrizAsync ─> saldos/equipo + ledger + planes/solicitudes/cobertura
               └─> conciliación del universo solicitado; construir filas y meses

Detalle / modal
  GetColaboradorResumenAsync / GetPlanContextAsync
  disponibilidad / fraccionamiento / asignaciones / atribuciones
  simulación: diagnóstico → motor 7/8/15 → bloques sugeridos

Guardar / actualizar / borrar
  guard de suplantación → gate de sincronización → transacción SQL
  application lock por colaborador/vínculo/período → revalidación disponibilidad
  cambios de plan + atribuciones → SaveChanges/commit
  snapshot/indicadores secundarios (pueden diferirse) + invalidación balances

Conciliación
  Get: reconciliación opcional bajo gate + datos/cobertura/logs
  Resolver: validar decisión → transacción de mutación + log/auditoría
```

La matriz ya se carga bajo demanda (deuda/documentación previa); la instrumentación existente incluye tiempos para contexto, matriz, fraccionamiento, ritmo, simulación, bloqueos, validación, commit, snapshots y refresco visual según `docs/operaciones/deuda.md` y `10`.

## 3. Hallazgos ordenados por impacto probable

| Prioridad | Hallazgo comprobado en código | Efecto esperado / certeza | Medición necesaria |
|---|---|---|---|
| P1 | `GetDashboardAsync` llama `GetBalancesAsync`; al filtrar vuelve a cargar empleados del equipo (`GetTeamEmployeesAsync`) para aplicar filtros. La página carga filtros y dashboard por llamadas separadas. | Roundtrip y carga de universo repetidos al abrir dashboard filtrado; certeza estructural alta, costo real no medido. | Sentencias, duración SQL/C#, hits de caché y filas devueltas por navegación con/sin filtro. |
| P1 | `ComputeBalancesAsync` carga solicitudes aprobadas, jefes, definiciones, ledger, solicitudes que requieren auditoría y cutoff en consultas separadas; materializa colecciones por equipo. | Para equipo grande se transfieren/materializan históricos por empleado. El ledger puede dominar filas/bytes/CPU. Revisar `OfficialV2PlanningLedgerReader` y proyección `LedgerFinal`; no hay evidencia de que reconstruya Ledger, ni se propone hacerlo. | Query Store por query_id, filas lógicas/físicas, bytes, duración materialización y CPU C# por cardinalidad. |
| P1 | `GetMatrizAsync` arma filas desde balances y datos de ledger/cobertura; invoca conciliación por lote para el conjunto de empleados (código en torno a 2400+ de `VacationTeamService`). | Operación intensiva de CPU/allocations y potencial repetición de lecturas al cambiar entre matriz, detalle y dashboard. El costo escala con planes, requests y meses, no solo empleados. | Por subfase contar empleados, planes, solicitudes, movimientos y meses; separar SQL, materialización, reconciliación y render. |
| P1 | `VacationFractionationService.BuildAsync` carga snapshot, reservas/asignaciones efectivas, solicitudes, planes y atribuciones/políticas y agrupa en memoria. `SimulatePlansAsync` itera rangos y puede invocar `FindAsync`/diagnóstico por rango. | Repetir apertura del modal o simulación puede reconstruir el mismo diagnóstico; en lote potencial N× consultas/trabajo si no se reutiliza contexto de diagnóstico. Preservar el motor 7/8/15 y atribuciones existentes. | Conteo de consultas y llamadas a motor por operación y por rango; C# CPU/allocations al aumentar rangos. |
| P2 | `GetColaboradorResumenAsync` puede obtener balances de equipo y buscar con `FirstOrDefault`; el detalle puede además cargar snapshot/ledger oficial. `GetPlanContextAsync` y disponibilidad son caminos distintos. | Una operación individual puede inducir trabajo de universo de equipo además de consultas del empleado. No asumir que ocurre en todos los modos; seguir cada rama con trazas. | Operación individual con y sin caché; consultas/filas/materializaciones atribuidas por Activity. |
| P2 | `GetDashboardFiltersAsync` construye grupos con `team.Any(...)` dentro de `team.Where(...)`; `FilterTeam` expande jerarquía por pasadas completas hasta punto fijo. | O(n²) al formar lista de managers y O(n·d) (peor O(n²)) al expandir grupos en cadena profunda. Para 843 puede ser visible en CPU; no hay tiempo medido. Sustituible algorítmicamente por HashSet/diccionario de hijos y BFS una pasada. |
| P2 | Componentes grandes del portal (dashboard 593 líneas, detalle 339, y deuda lista otros componentes de planificación) contienen orquestación y diversos estados; acciones llaman `StateHasChanged`/`InvokeAsync`. | Riesgo de renders extensos o repetidos; no hay evidencia suficiente para afirmar render redundante dominante. Las listas y cards por colaborador/mes multiplican diffs. | Blazor render metrics/trace, conteo de componentes y bytes DOM por 15/150/843 filas; medir después de cada evento. |
| P2 | Caché de balances dura 20 s por ámbito de jefe/unrestricted/fecha y es `IMemoryCache` local. La invalidación es por ámbito del jefe que escribe. | Lecturas concurrentes frías pueden calcular simultáneamente (no se verifica single-flight para esta caché). Picos de aprobadores distintos no comparten clave; varias instancias pueden observar estados distintos. Invalidar por ámbito es selectivo y evita invalidación global. | Misses simultáneos por clave, factory executions, edad/invalidaciones y consistencia entre instancias. |
| P3 | Filtros sobre listas en C# y relecturas de datos pueden repetirse entre KPIs/ranking/matriz. En dashboard, varios KPIs recorren la misma lista varias veces. | Complejidad total permanece O(n) por cada pasada; probablemente secundaria frente a SQL/ledger a 843. Hacer proyecciones/indexados compartidos solo si perfil C# lo confirma. |

### N+1 y consultas repetidas

La auditoría Query Store `08` conserva evidencia reportada de una ventana histórica de 7 días (30 planes, 367.567 ejecuciones): identificó consultas repetidas por empleado/mes para snapshots (QueryID 3150/3151/3252, 22.956 ejecuciones cada una) y revisiones FIFO por solicitud (6065/5891, 34.149). La propia fase 3.1 documenta haber agrupado la lectura de revisión y evitado cargas para meses cerrados. Esos conteos no prueban que el checkout actual mantenga la misma frecuencia: verificar el SQL/planes posteriores en Query Store. En el árbol actual no se encontró evidencia concluyente de un N+1 SQL clásico dentro del loop principal de `ComputeBalancesAsync` o la construcción visible de matriz: las fuentes principales se cargan por conjuntos de `employeeIds` y se agrupan. Sí existen caminos individuales llamados de forma repetible desde UI/por rango que ameritan medir fan-out (detalle, disponibilidad, `SimulatePlansAsync`, conciliación y snapshots). En `VacationConciliationService.GetAsync` hay llamadas de reconciliación antes de leer vista/logs; revisar las guardas de concurrencia y cacheo para confirmar si ambas ramas pueden ejecutarse. No etiquetar la forma actual como N+1 sin Query Store/interceptor posterior a esas optimizaciones.

### Materialización, cálculo redundante y LedgerFinal

La estrategia natural es un snapshot por universo autorizado: cargar proyecciones necesarias una vez, agrupar por `EmployeeId`, `(EmployeeId, Period)`, origen y período de devengo; reutilizarlo en dashboard, KPI, ranking y matriz durante una operación. No cachear fuera de su ámbito de autorización ni usar resultados stale para validar escritura.

`LedgerFinal` es la proyección actual para lectura/planificación y el código ya tiene una salida temprana de snapshots cerrados (medición documentada en `10`). Antes de recalcular historia, medir si el lector consulta LedgerFinal con columnas filtradas/proyectadas y si cada consumer vuelve a pedir el mismo conjunto. Mantener Ledger y FIFO oficiales; no reconstruir ledger.

## 4. Complejidad: actual frente a propuesta

Sea E empleados, L filas de ledger, P planes, R solicitudes, M meses/rangos, A atribuciones y d profundidad jerárquica.

| Trabajo | Patrón visible/actual | Alternativa evaluable (misma semántica) |
|---|---|---|
| KPIs dashboard | k recorridos de saldos: O(kE), además de cargas separadas de filtros | Una agregación/proyección por empleado: O(E), acumuladores y ranking top-k. Beneficio solo C#; no arregla el costo de cargar balances. |
| Managers de equipo | `Any` anidado: O(E²) | Crear `HashSet` de BossIds y seleccionar en O(E). |
| Descendientes de grupo | Repetir scan del equipo hasta estabilizar: O(E·d), hasta O(E²) | `Dictionary<BossId,List<Employee>>` + BFS/stack y HashSet: O(E) para índice, O(subárbol) para consulta. |
| Unión a planes/requests/ledger por empleado | Agrupaciones existentes son O(L+P+R), pero varios loaders/operaciones pueden releer fuentes | Un snapshot autorizado y diccionarios/lookups por claves: O(L+P+R) una vez; compartir solo dentro de solicitud de lectura. |
| Simulación multiperíodo | Recorrer rangos y recalcular diagnósticos; posible consultas/trabajo O(M·(lectura+motor)) | Diagnóstico por empleado/periodo una vez, simular cada alternativa sobre estado inmutable reutilizado: O(datos+M·motor); guardar revalida siempre en SQL. |
| Conciliación | Carga de planes, solicitudes, logs/cobertura y clasificación C# | Índices de memoria por origen/fechas/vínculo para evitar búsquedas lineales repetidas: O(P+R+logs) en vez de O((P+R)·logs) si el perfil confirma esas búsquedas. |

Estas son cotas estructurales, no aceleraciones medidas. No comparar tiempo total sin separar espera SQL, transferencia/materialización, cálculo .NET y render Blazor.

## 5. Instrumentación y medición por capa

| Capa | Medición reproducible | Instrumento sugerido |
|---|---|---|
| SQL | cantidad de comandos, duración de cada dependencia, lecturas lógicas, CPU, spills, waits, filas devueltas y deadlocks | EF `DbCommandInterceptor`/Application Insights dependency telemetry en entorno aislado; Query Store y script SQL 06 en Azure QA. Etiquetar operación/correlation ID. |
| Materialización | tiempo desde inicio/fin de `ToList/ToDictionary`, cantidad de filas y tamaño aproximado; evitar logging de datos personales | spans alrededor de loaders; contadores por tipo/filas, `GC.GetAllocatedBytesForCurrentThread` solo en microbench local. |
| C# | subfases balance, cobertura, conciliación, fraccionamiento y serialización; p50/p95/p99 por operación | `ActivitySource`/Stopwatch existente; logs estructurados agregables. No sumar latencia SQL dentro de C# como si fuera CPU. |
| Blazor | duración de render, cantidad de renders, componentes/filas visibles, tamaño de DOM, circuito y GC/working set | trace de navegador + métricas del servidor; instrumentar eventos y evaluar virtualización/paginación solo con evidencia. |
| Sistema | CPU, working set, GC heap/LOH, threads, circuitos activos, pool SQL en uso/espera, conexiones y timeouts | App Insights/Monitor + `dotnet-counters` en QA. Registrar tamaño de payload/circuito y número de pestañas. |

La memoria de circuito no puede estimarse por conteo de registros solo: depende de estado DTO retenido, renders/listas, diálogos, historial de eventos y número de circuitos. La caché de balances retiene snapshots de DTO por 20 s por ámbito y agrega memoria proporcional a equipos/instancias. Medir bytes retenidos al abrir dashboard+matriz y luego cerrar/reconectar.

## 6. Índices: candidatos y evidencia necesaria

No se recomienda ni aplica DDL. Migraciones/configuración aportan evidencia de índices existentes: `VacationPlanConfiguration` declara índices por `SolicitudId` y `ConnectId`; `VacationFractionationAttributionConfiguration` declara unicidad de origen/bloque y un índice de período; `PlanificacionEnvioConfiguration` declara idempotencia única y claves de envío/detalle. Revisar sus claves/filtros reales en `06-diagnostico-produccion.sql`.

No se puede afirmar qué índice falta sin plan real. Candidatos a comprobar en Query Store: (1) planes por `EmployeeID`, estado/origen/fechas y borrado lógico; (2) solicitudes por `EmployeeID`, `Status`, fechas y auditoría; (3) atribuciones por `EmployeeID`, vínculo, earning period, origen y origen ID; (4) ledger vigente por `EmployeeID` y período; (5) conciliación por empleado/período/fecha. El orden de claves depende de igualdad/rango, selectividad y columnas incluidas. Contrastar consultas, índices reales y writes antes de proponer migración. Véase `02` y SQL `06`.

## 7. Escritura, transacciones y concurrencia

`PlanificarAsync`/`ActualizarPlanAsync` validan guardas y participan en `VacationPlanningGate`; la mutación usa transacción, toma `sp_getapplock` por empleado + vínculo + earning period en orden determinista, vuelve a validar disponibilidad dentro del lock y persiste plan/atribuciones. Esto serializa conflictos del mismo empleado-período y permite escrituras independientes en claves diferentes, sujeto a índices/recursos compartidos de SQL. El log actual registra esperas de locks, disponibilidad, simulación, validación y commit.

| Caso | Control visible | Riesgo / verificación |
|---|---|---|
| A: 10/20/50 aprobadores, equipos diferentes | cachés de balances por jefe; locks de escritura por empleado/período, no globales | CPU, SQL pool y consultas frías se multiplican por ámbitos distintos; medir colas/pool/conexiones. |
| B: 10/20/50 en colaboradores diferentes | application lock resource incluye empleado/vínculo/período | No deberían serializarse entre sí salvo mismo período/recurso, contención de tablas/índices o gate global del sync. Medir deadlocks/waits. |
| C: dos aprobadores mismo colaborador/período | lock exclusivo y revalidación final bajo transacción | Previene competir con disponibilidad obsoleta si todas las rutas de escritura usan el mismo lock. Comprobar integración de escritura manual, conciliación, sync y atribución. |
| D: doble clic/reintento | verificar idempotencia de comandos UI/servicio y detección de plan equivalente; envío usa clave única `ClaveIdempotencia` | Idempotencia de envío está respaldada por índice único. Para crear/actualizar planes el mecanismo no equivale necesariamente a idempotency key de solicitud; probar dos solicitudes idénticas y resultado observable. |
| E: sync Buk con planes activos | `VacationPlanningGate`: write usa lock `Shared`, endpoint 3 usa `Exclusive`; el sync de vacaciones no debería iniciar entre check y mutación | Revisar duración del gate y rutas de sync invocadas fuera del endpoint 3. La reconciliación puede usar try-gate. Lock de sesión depende de conexión retenida hasta dispose. |
| F: invalidación durante lectura/escritura | balances se remueven localmente después de éxito; definición cache usa versión/single-flight según `10`; invalidación multi-instancia local | El resultado de una lectura balance en vuelo puede publicarse tras invalidación salvo protección adicional (no verificada). Race de consistencia UI es posible; siguiente lectura debe confirmar. |
| G: carga fría simultánea tras cache-refresh | definiciones: single-flight probado; balances usan IMemoryCache y no se vio single-flight en `GetBalancesAsync` | Cache stampede probable por clave/ámbito al expirar o vaciar; distinto jefe implica claves distintas. Cache-refresh local, sin invalidación coordinada entre instancias según deuda conocida. |

`VacationPlanningGate` sí es un lock de coordinación transversal entre planificaciones y endpoint de sync, pero no un mutex global de todas las planificaciones: escrituras toman modo Shared; solo sync toma Exclusive. Evitar generalizar el hallazgo. La conciliación individual se debe inspeccionar por cada decisión y transacción (en `VacationConciliationService` existen transacciones explícitas en algunas ramas). Medir tiempo de lock, transacción abierta y `SaveChanges` por separado; no mantener trabajo de simulación costoso dentro de la transacción sin verificar, aunque el código actualmente revalida/simula bajo lock para integridad.

`IDbContextFactory<IbrDbContext>` crea contextos independientes y los servicios UI deben adquirir contexto por operación; el servicio de planificación no comparte un mismo contexto entre llamadas concurrentes. EF registra además contexto scoped para API. SQL retry (3) y timeout (60 s) aparecen en configuración; el pool máximo local reportado/configurado en appsettings es 200, pero el valor efectivo de Azure debe confirmarse. Con 50 usuarios, 200 no garantiza ausencia de espera si una operación abre varios contextos/conexiones y hay jobs concurrentes.

## 8. Benchmarks: evidencia disponible y protocolo

### Resultados disponibles

No se encontraron resultados reproducibles de carga para 15/150/843/3500 colaboradores ni concurrencias 1/5/10/20/50 en este checkout. Resultados existentes de pruebas instrumentadas en SQLite documentados en `10`:

| Caso | Resultado medido/documentado | Límite |
|---|---|---|
| Snapshot mensual cerrado | 2 sentencias totales; 0 lecturas de ledger/definiciones/planes/solicitudes | SQLite; no mide latencia productiva ni volumen. |
| Revisiones FIFO de 2 solicitudes | consulta de revisión agrupada bajó de 2 a 1 | Caso de prueba pequeño y específico. |
| 20 lecturas concurrentes de definiciones | 1 carga de base por single-flight | No representa cache-refresh ni carga de balances. |

También existe una referencia manual previa de ~23 s para guardar/actualizar vista y ~20 s para eliminar/actualizar (deuda `7.4.6`); falta traza QA autenticada y no debe tratarse como baseline validado. El contexto de 68k registros, B1 y capacidad SQL previamente reportados no se verificó en Azure.

La auditoría `08` registra como datos **reportados**, no extraídos desde esta sesión, 30 planes, 367.567 ejecuciones, 51.959,90 ms de CPU y 4.382.723 lecturas lógicas en Query Store durante 7 días; su correspondencia con código se hizo por texto/forma y conteo reportados. Los resultados de Fase 3.1 en `10` son mediciones de prueba y no deben sumarse a esa ventana como si fueran la misma carga.

### Protocolo reproducible para QA aislado

1. Clonar/anonymizar una base **aislada**, fijar commit/configuración, misma región/tier que QA representativa y dataset. Generar equipos y distribución de períodos, planes, solicitudes, ledger, reservas y atribuciones en proporción observada; 68k relacionados totales como referencia adicional. Sembrar 15, 150, 843 y 3.500 colaboradores. No usar PII ni producción.
2. Escenarios de endpoint/UI: dashboard frío/caliente; matriz primera carga y cambio de filtro/mes; detalle y modal; simular 1/3/12 rangos; guardar, actualizar, borrar; abrir conciliación y resolver. Separar lectura y escritura, tamaños de equipo y estados realistas.
3. Ejecutar 1, 5, 10, 20 y 50 usuarios virtuales, llegada constante (p. ej. 1 operación/usuario cada 10 s con jitter) y luego ráfaga (apertura simultánea); ciclos de 5 min calentamiento + 15 min captura, tres repeticiones por celda. Para conflicto C usar pares sincronizados sobre la misma clave. Registrar concurrencia real, no solo VUs.
4. Cache fría: reinicio controlado del proceso/evicción de claves en QA antes de la serie; probar expiración simultánea y cache-refresh de prueba. Cache caliente: precalentar una vez y repetir operaciones idénticas. No ejecutar carga sobre producción.
5. Recoger P50/P95/P99 por operación, SQL commands/operation, SQL duration/CPU/logical reads/dependencies, materialization rows/elapsed/allocations, CPU/working set/GC, throughput, pool wait, timeout/HTTP errors, deadlocks, conflictos esperados y resultados funcionales. Capturar trazas con correlation ID sin PII.
6. Comparar percentiles por celda y baseline del mismo commit/config; reportar intervalos entre repeticiones, errores por tipo y throughput exitoso. Incluir ejecución de warm-up/cold resume aparte. Definir SLO de aceptación antes de comparar.

La generación de fixtures y el ejecutor deben usar los contratos/servicios reales en un host de QA y un driver HTTP/browser, preservando autorización. No se incluye resultado de carga fabricado: preparar el protocolo y los contadores es el trabajo de esta etapa; la ejecución depende de aprovisionar base aislada y credenciales de QA.

## 9. Diagnósticos SQL de solo lectura

Usar `06-diagnostico-produccion.sql` por bloques con identidad autorizada, primero en QA. Este script ya consulta estado Query Store, índices reales/uso, planes/consultas, missing index y waits sin DDL. Antes de compartir, anonimizar texto SQL/planes. No ejecutar sentencias de cambio de Query Store.

El nuevo `12-diagnostico-vacaciones-readonly.sql` añade conteo/tamaño por tabla, esquema real de índices en tablas del flujo, métricas Query Store filtradas a nombres de consultas relevantes por texto y locks/sesiones activas. DMVs son instantáneas o volátiles; el bloque de sesiones solo describe el instante de ejecución. Requiere permisos de lectura de catálogo/DMV; omitir bloques no autorizados.

## 10. Plan de implementación por fases

| Fase | Trabajo | Criterio de salida |
|---|---|---|
| 0 · Baseline | confirmar configuración efectiva, Query Store, trazas por operación y benchmark QA con escenarios arriba | datos comparables, SQL/C#/render separados; sin cambios funcionales |
| 1 · Reutilización por operación | prototipar snapshot autorizado e índices en memoria para balance/KPI/matriz; medir recuento SQL, filas y equivalencia | menos lecturas/materializaciones, reglas idénticas, sin datos entre ámbitos |
| 2 · Queries dominantes | ajustar proyección/agrupación, solo luego proponer índices respaldados por planes | mejora reproducible en p95/costo con writes sin regresión; DDL solo con autorización explícita |
| 3 · Cache fría y refresco | evaluar single-flight por clave para balances, carrera invalidación/publicación y política de expiración; probar multi-instancia | cero stampede severo y consistencia acordada; sin caché distribuida nueva |
| 4 · Escrituras concurrentes | pruebas C/D/E, duración transacción, deadlocks y conflictos bajo locks existentes | no sobreplanificación/doble atribución, idempotencia definida, conflictos recuperables |
| 5 · UI | perfilar renders y circuitos; reducir estado/listas solo donde la traza pruebe el costo | p95 render/circuit memory mejora con matriz/detalle funcionalmente equivalentes |
| 6 · Decisión capacidad | evaluar App Service/SQL solo después de optimizar y medir; no usar aumento de plan como primera medida | evidencia sostenida de saturación y modelo de costo/SLO aprobado |

## 11. Decisiones de esta etapa

- No hay cambios funcionales, migraciones, índices, ni pruebas de carga ejecutadas.
- Se preservó la política de solo lectura en suplantación, guards, reglas FIFO/7/8/15, atribuciones, sync y actualización secundaria no bloqueante.
- No se verificó Azure, Query Store, datos reales, configuración efectiva, ni resultados de render/memoria/concurrencia.
- Siguiente paso técnico para cerrar diagnóstico: obtener configuración y telemetría de QA, y correr `12` en QA; después ejecutar el protocolo aislado y completar p95/p99/SQL/C#/render.
