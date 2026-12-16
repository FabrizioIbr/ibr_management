# Matriz de resultados de pruebas SQL (Fase 4)

## Resumen

- Pruebas omitidas originalmente por `[SqlServerFact]` (sin `IBR_SQLSERVER_TEST_CONNECTION`): **56**.
- Ya ejecutadas satisfactoriamente en Fase 3: **5 pruebas** (3 de las 56 omitidas + 2 pruebas `[Fact]` de migraciones 96/99 ejecutadas bajo conexión SQL local).
- Ejecutadas en Fase 4 sobre las restantes de las 56: **53**.
- Resultado final de las 56: **56 aprobadas, 0 fallidas, 0 omitidas** en ejecución con conexión local.
- Suite estándar sin variable SQL (Fase 3, no repetida en Fase 4): **1455 superadas, 56 omitidas, 0 errores**.
- Todas las ejecuciones SQL de Fase 4 usaron exclusivamente bases locales aisladas (`ibr_management_test` para la prueba que exige ese nombre de catálogo e `ibr_phase4_source` para el resto; cada prueba crea/elimina sus bases temporales). Cero conexiones a producción.

## Matriz por clase

| Archivo / clase | Categoría | Total | Ejecutadas en F4 | Aprobadas | Fallidas | Omitidas | Duración | Evidencia / nota |
|---|---|---:|---:|---:|---:|---:|---:|---|
| `VacationDecimalPrecisionSqlServerTests` (migración 90) | Migración / precisión | 2 | 0 (ya en Fase 3) | 2 | 0 | 0 | Grupo Fase 3 ~17 s (con Consolidation + 2 Indicator) | `Migration_90_preserves...` y `Migration_90_rolls_back...` |
| `VacationConsolidationSqlServerTests` (migración 91) | Migración / integración | 1 | 0 (ya en Fase 3) | 1 | 0 | 0 | Grupo Fase 3 ~17 s | `Migration_91_enforces_tracking...`; exige `Database=ibr_management_test` |
| `VacationLedgerV2SqlServerTests` (migraciones 90/96/99 y ledger v2) | Integración / migración | 17 | 17 | 17 | 0 | 0 | 49.89 s | Primera corrida F4 falló 17/17 por bloqueo de `msal_token_cache.bin` en inicializador estático; resuelto con `AZURE_CONFIG_DIR` aislado; reintento 17/17 OK |
| `VacationConsolidationRetryStrategyTests` | Integración / migración 91 | 14 | 14 | 14 | 0 | 0 | 42.77 s | Reintentos, transacciones externas, rollback y evidencia |
| `VacationLedgerPhase6105SqlServerTests` | Integración / reglas ledger | 7 | 7 | 7 | 0 | 0 | 33.07 s | Reproyección, congelamiento, reservas, identidad y rollback |
| `CesesSqlServerIntegrationTests` | Integración / Ceses | 3 | 3 | 3 | 0 | 0 | 7.89 s | Clona esquema desde `ibr_phase4_source` (baseline 101) |
| `CesesFlujoCompletoSqlServerTests` | Integración / Ceses | 3 | 3 | 3 | 0 | 0 | 10.28 s | Flujo completo y fallo de persistencia |
| `VacationPlanningGateSqlServerTests` | Integración / concurrencia de planificación | 2 | 2 | 2 | 0 | 0 | 22.63 s (grupo con Truncas) | Lock exclusivo entre pools y rechazo de escritura concurrente |
| `VacationTruncasPostingPrecisionSqlServerTests` | Integración / precisión Truncas | 1 | 1 | 1 | 0 | 0 | 22.63 s (grupo) | Delta de precisión y posting keys |
| `VacationLedgerSqlServerConcurrencyTests` | Concurrencia | 1 | 1 | 1 | 0 | 0 | 17.86 s (grupo) | Dos débitos concurrentes: solo uno permitido |
| `VacationTeamConcurrencySqlServerTests` | Concurrencia | 1 | 1 | 1 | 0 | 0 | 17.86 s (grupo) | Lecturas frías y planificaciones concurrentes |
| `VacationManagementSqlServerTests` (`VacationManagementServiceTests.cs`) | Integración / migración | 1 | 1 | 1 | 0 | 0 | 8.73 s | Confirmación de atribución reversa suspense sin duplicar descuento |
| `VacationManagementPerformanceSqlServerTests` | Benchmark / rendimiento | 1 | 1 | 1 | 0 | 0 | 1.6650 min (1 m 38 s prueba) | Afirmaciones funcionales OK; sin SLA de latencia; reporte JSONL en directorio temporal |
| `VacationReadBenchmarkSqlServerTests` | Benchmark / rendimiento | 1 | 1 | 1 | 0 | 0 | 23.9944 min | Afirmaciones funcionales OK; sin SLA; corrida previa de 15 min fue interrumpida por timeout del ejecutor (no fallo funcional) |
| `VacationWriteBenchmarkSqlServerTests` | Benchmark / rendimiento | 1 | 1 | 1 | 0 | 0 | 2.4397 min | Afirmaciones funcionales OK; sin SLA; deadlocks/timeouts controlados por diseño |
| **Total** |  | **56** | **53** | **56** | **0** | **0** |  | 51 integración/migración + 2 concurrencia + 3 benchmark |

## Detalle de las cinco pruebas ya ejecutadas en Fase 3

1. `VacationDecimalPrecisionSqlServerTests.Migration_90_preserves_values_constraints_supports_scale_four_and_is_idempotent` — aprobada.
2. `VacationDecimalPrecisionSqlServerTests.Migration_90_rolls_back_alterations_when_ddl_fails_after_first_column` — aprobada.
3. `VacationConsolidationSqlServerTests.Migration_91_enforces_tracking_evidence_decimal_and_employee_lock_across_contexts` — aprobada.
4. `IndicatorSnapshotRetryStrategySqlServerTests.Migration_96_primera_segunda_ejecucion_y_rollback_preservan_historico_V1` — aprobada (prueba `[Fact]` de la suite estándar, no forma parte de las 56 `[SqlServerFact]`; se ejecutó con conexión SQL local en Fase 3).
5. `IndicatorSnapshotRetryStrategySqlServerTests.Migration_99_rollback_reintento_idempotente_y_backfill_de_universo` — aprobada (misma observación).

Las 3 primeras cubren 3 de las 56 omitidas; las 2 restantes son pruebas de migración que se ejecutan en la suite estándar contra SQL local cuando se configura la variable. En Fase 4 se ejecutaron las 53 omitidas restantes; las 56 quedan certificadas.

## Investigación del cierre de nodos MSBuild

- Causa observada en Fase 3: `dotnet test` con la suite completa y variable SQL activa terminó con `MSB4166` (nodos secundarios MSBuild cerrados antes de tiempo) y timeout del comando; no fue un fallo de una prueba ni de la base.
- Mitigación aplicada en Fase 4: ejecutar el ensamblado de pruebas ya compilado directamente con `dotnet vstest` (sin nodos MSBuild), por grupos pequeños de una clase o dos clases afines, con `xunit.runner.json` temporal en la salida de compilación para serializar colecciones (`parallelizeTestCollections=false`, `maxParallelThreads=1`).
- Resultado: 53/53 restantes aprobadas sin cierres de nodos MSBuild ni timeouts de infraestructura.
- No se eliminaron pruebas ni se cambiaron expectativas para obtener resultados positivos.

## Incidentes registrados

| Incidente | Causa | Efecto | Resolución |
|---|---|---|---|
| `VacationLedgerV2SqlServerTests` 17/17 fallidas en primer intento F4 | Inicializador estático copiaba `%USERPROFILE%\.azure\msal_token_cache.bin` a `%TEMP%\ibr-azure-cli` con acceso denegado | `TypeInitializationException` / `UnauthorizedAccessException` antes de ejecutar pruebas | Se definió `AZURE_CONFIG_DIR` a un directorio temporal propio y aislado; reintento 17/17 aprobadas; sin cambio de código/pruebas |
| `VacationReadBenchmarkSqlServerTests` interrumpida a los 15 min | Timeout del comando ejecutor; la prueba es intensiva (4.809 empleados, 9.616 filas ledger, 19.232 solicitudes, múltiples oleadas de concurrencia) | Proceso cancelado; base temporal huérfana | Se limpió la base, se ejecutó de nuevo con ventana suficiente: 23 m 59 s, aprobada |

## Evaluación de benchmarks

Los 3 benchmarks contienen afirmaciones funcionales (coherencia, ausencia de deadlocks, unicidad, conteos) y generan métricas JSONL de latencia/memoria. No imponen umbrales de rendimiento/SLA; por tanto se consideran **aprobados funcionalmente** y sus tiempos son referencias locales (no comparable con producción). No se clasifican como fallos funcionales.
