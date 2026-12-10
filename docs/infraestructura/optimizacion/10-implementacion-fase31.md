# 10 · Implementación Fase 3.1 — Optimizaciones A, B y C

> Implementación independiente de las tres optimizaciones autorizadas. **No** se modificó Azure,
> índices, migraciones ni despliegue. Se preservaron los cambios locales preexistentes del árbol.
> No se cambió el fan-out de meses, la semántica de `ActualizadoEn`, el motor FIFO ni la autorización.

---

## 1. Resumen

| Optimización | Archivos principales | Resultado |
|---|---|---|
| **A. Salida temprana de snapshots** | `IndicatorSnapshotService.cs` | Un mes cerrado ya no carga ledger, reservas, FIFO, definiciones, planes ni solicitudes. Solo 2 sentencias: empleado + snapshot. |
| **B. Revisión FIFO agrupada** | `VacationOpeningReviewPolicy.cs`, `VacationFifoProposalService.cs` | Las revisiones concretas se leen **una vez por empleado** y se reutilizan por período; se mantiene el alcance por período/vínculo y la exclusión de revisiones heredadas. |
| **C. Caché de definiciones** | `IVacationDefinitionCache`, `VacationDefinitionCache`, `DependencyInjection.cs`, `IndicatorSnapshotService.cs`, `VacationTeamService.cs`, `VacationSyncService.cs` | Catálogo de 7 filas cacheado con TTL, invalidación tras escritura, carga concurrente única y protección contra publicar datos anteriores a una invalidación. |

Además se corrigieron los tres defectos del script `09-verificacion-query-store-fase2.sql`:
columna inexistente en wait stats, promedio de duración no ponderado y conversión de memoria desde
páginas de 8 KB.

---

## 2. A · Salida temprana de snapshots

### 2.1 Cambio

En `IndicatorSnapshotService.RecalcularEmpleadoAsync` el snapshot se consulta y evalúa **antes** de
cargar ledger, reservas, FIFO, definiciones, planes, solicitudes y cutoff:

- `IndicatorSnapshotService.cs:214-223`: lectura temprana del snapshot y guarda
  `if (snapshot is { Cerrado: true } && !overwriteClosed) return false;`.
- Se retiró la consulta/chequeo duplicado que estaba después de cargar las dependencias.

### 2.2 Semántica preservada

- Empleado inexistente/inactivo → `false` (se mantiene la consulta de empleado).
- Mes cerrado + `overwriteClosed = false` → `false`, sin escrituras.
- Mes cerrado + `overwriteClosed = true` → continúa el recálculo histórico.
- Empleado bloqueado por revisión/confianza → `false` (se sigue evaluando al cargar el ledger cuando
  el mes no está cerrado).
- Ausencia de datos → se conserva la lógica `isNew && SinDatos && SaldoElegible <= 0 → false`.
- `ActualizadoEn`, `Cerrado`, `FechaCierre` y `OrigenCalculo` no cambian de significado.

### 2.3 Medición (SQLite, interceptor EF)

Test `IndicatorSnapshotRefreshTests.Mes_cerrado_no_carga_ledger_ni_dependencias`:

- 0 sentencias contra `Vacaciones_LedgerFinal`, `Vacaciones_Definitions`,
  `Planificacion_Vacaciones` y `Solicitudes_Vacaciones`.
- Total de sentencias del caso cerrado: **2** (empleado + snapshot), dentro del rango afirmado 1–3.
- Antes, el mismo caso recorría toda la cadena de ledger/reservas/FIFO y luego descartaba el mes:
  ~20–30 sentencias [estimación estructural, no medida en producción].

### 2.4 Limitación

- **No se acotó el fan-out de meses** (instrucción expresa). Los 22.956 recálculos siguen ocurriendo;
  ahora los meses cerrados son baratos.
- La medición es en SQLite; el número exacto en producción debe confirmarse con Query Store/App Insights.

### 2.5 Rollback

Revertir el bloque de lectura temprana de `IndicatorSnapshotService.cs`. No hay DDL ni configuración.

---

## 3. B · Revisión FIFO agrupada

### 3.1 Cambio

- `VacationOpeningReviewPolicy.cs:75-121`: nuevos `PendingReviewScope`,
  `GetPendingReviewScopesAsync` y `MatchesPendingReviewScope`.
  - La consulta conserva: `EmployeeId`, `State = Vigente`, `ReviewState = Revision` y la exclusión
    `SourceSystem = Opening && Confidence = Baja` (revisión heredada).
  - `MatchesPendingReviewScope` reproduce la condición por período (`Periodo` o `EarningPeriodId`) y,
    opcionalmente, por `VinculoLaboralId` (vínculo nulo en el movimiento no restringe).
- `VacationFifoProposalService.cs:96-101`: carga las revisiones **una vez por empleado**.
- `VacationFifoProposalService.cs:137-140`: sustituye la llamada por solicitud por la evaluación en
  memoria contra el conjunto cargado.

### 3.2 Semántica preservada

- Sigue siendo una validación **por período**, no un bloqueo general del empleado.
- Se mantiene la exclusión de revisiones heredadas de apertura por confianza Baja.
- Se mantiene el alcance por `Periodo`/`EarningPeriodId` y la regla de vínculo.
- No se altera el orden FIFO, la asignación de bolsas, las reservas, la idempotencia ni las
  validaciones de confianza del ledger (`HasPendingReviewAsync` sigue existiendo para los demás usos).

### 3.3 Medición (SQLite, interceptor EF)

Test `VacationFifoProposalServiceTests.Revision_concreta_bloquea_solo_su_periodo_y_reutiliza_una_sola_consulta`:

- Empleado con **2 solicitudes** en períodos distintos y una revisión concreta en uno de ellos.
- La solicitud del período revisado queda bloqueada (`ConfianzaBaja`) y la del otro período se
  propone normalmente.
- Consultas de revisión: **1** (antes: 1 por solicitud con período; con N=2, 2 consultas).

Test `Revision_agrupada_respeta_el_alcance_por_vinculo`:

- La evaluación agrupada coincide con `HasPendingReviewAsync` para un vínculo coincidente y otro
  distinto (misma respuesta booleana).

### 3.4 Limitación

- La carga es por empleado, no por lote multiempleado. El siguiente paso (Fase 2 §B) puede llevar la
  propuesta FIFO a lote, pero queda fuera de este alcance.
- La comparación en memoria usa `Trim` + `OrdinalIgnoreCase`, equivalente a la colación por defecto de
  SQL Server para estos períodos; si se cambiara la colación, revisar la equivalencia.
- No se probó con volúmenes de producción; la equivalencia funcional se validó con SQLite y la suite.

### 3.5 Rollback

Revertir `VacationOpeningReviewPolicy.cs` y `VacationFifoProposalService.cs`. `HasPendingReviewAsync`
se mantiene intacto, por lo que el comportamiento anterior está disponible sin DDL.

---

## 4. C · Caché de definiciones vacacionales

### 4.1 Implementación

- `src/Ibr.Application/Vacations/IVacationDefinitionCache.cs`: contrato `GetAsync` / `Invalidate`.
- `src/Ibr.Infrastructure/Vacations/VacationDefinitionCache.cs`:
  - Usa el `IMemoryCache` existente (`AddMemoryCache`).
  - Guarda una **fotografía inmutable** (`ReadOnlyDictionary` de `DefinitionSnapshot`).
  - Devuelve **copias desacopladas** de `VacationDefinition` para que un consumidor no contamine la
    caché.
  - `SemaphoreSlim` + doble comprobación: evita cargas simultáneas redundantes.
  - Contador de versión (`Interlocked`): si una invalidación ocurre durante la lectura, el resultado
    en vuelo **no se publica**; la siguiente llamada recarga.
  - TTL de respaldo configurable: `Vacations:DefinitionsCache:Minutes` (por defecto 30, rango 1–1440).
  - Interruptor de fallback: `Vacations:DefinitionsCache:Enabled = false` lee siempre de la base.
- `DependencyInjection.cs:75`: registro singleton.
- Lecturas calientes sustituidas:
  - `IndicatorSnapshotService.cs:69-73` (captura) y `:230-234` (recálculo).
  - `VacationTeamService.cs:303` y `:2801` (saldos/listados).
  - Si la caché no está inyectada (tests/manual), se usa la lectura directa como fallback.
- Escritura/invalidación:
  - Único punto de escritura verificado en el repositorio:
    `VacationSyncService.UpsertDefinitionsAsync` (`VacationSyncService.cs:1527-1558`).
  - `definitionCache?.Invalidate()` se ejecuta **después** de `SaveChangesAsync`
    (`VacationSyncService.cs:1559`).

### 4.2 Concurrencia e invalidación

- 20 lecturas concurrentes → **1** carga de base (test con fábrica contadora).
- Con caché deshabilitada, 2 lecturas → 2 cargas (fallback verificado).
- Invalidación durante una lectura en vuelo: el valor leído no se publica; una lectura posterior
  devuelve el dato nuevo (test con fábrica bloqueante).
- Mutar el objeto devuelto no contamina la caché (se devuelven copias).

### 4.3 Limitaciones

- La invalidación es **por proceso**. En varias instancias, el TTL (30 min por defecto) acota la
  obsolescencia. La documentación de operación declara producción con una sola instancia.
- La caché usa un `DbContext` propio vía fábrica; no ve cambios de definiciones **no confirmados**
  dentro de la transacción de otro contexto. El único escritor actual confirma antes de que los
  consumidores lean.
- Cualquier escritura nueva de definiciones debe llamar a `Invalidate()`; hoy solo existe la del sync.
- El TTL y el flag se leen al construir el singleton; un cambio requiere reinicio (o reconfiguración
  del proceso), igual que otras cachés de la aplicación.

### 4.4 Rollback

- Sin tocar código: `Vacations:DefinitionsCache:Enabled=false` (vuelve a lectura directa) y reinicio.
- Con código: revertir el commit; los llamadores tienen fallback directo cuando la caché es `null`.

---

## 5. Correcciones al script de verificación (09)

| Defecto | Corrección |
|---|---|
| `sys.query_store_wait_stats` no tiene `count_executions` | Se reemplazó por `COUNT(*)` (intervalos), `SUM(total_query_wait_time_ms)`, `AVG(avg_query_wait_time_ms)` y `MAX(last_query_wait_time_ms)`. |
| Duración promedio no ponderada | Ahora `SUM(avg_duration * count_executions) / NULLIF(SUM(count_executions),0) / 1000.0`, con cast decimal para no perder precisión. |
| Memoria tratada como KB | `avg_query_max_used_memory` está en páginas de 8 KB: se convierte con `* 8.0 / 1024.0` a MB (secciones 1, 2 y 4). |

El script sigue siendo **100 % lectura** (0 sentencias de escritura).

---

## 6. Archivos modificados / creados

| Archivo | Tipo |
|---|---|
| `src/Ibr.Application/Vacations/IVacationDefinitionCache.cs` | Nuevo |
| `src/Ibr.Infrastructure/Vacations/VacationDefinitionCache.cs` | Nuevo |
| `src/Ibr.Infrastructure/Vacations/Indicators/IndicatorSnapshotService.cs` | Modificado |
| `src/Ibr.Infrastructure/Vacations/VacationTeamService.cs` | Modificado |
| `src/Ibr.Infrastructure/Vacations/VacationOpeningReviewPolicy.cs` | Modificado |
| `src/Ibr.Infrastructure/Vacations/VacationFifoProposalService.cs` | Modificado |
| `src/Ibr.Infrastructure/Buk/VacationSyncService.cs` | Modificado |
| `src/Ibr.Infrastructure/DependencyInjection.cs` | Modificado |
| `tests/Ibr.Tests/IndicatorSnapshotRefreshTests.cs` | Modificado |
| `tests/Ibr.Tests/VacationFifoProposalServiceTests.cs` | Modificado |
| `tests/Ibr.Tests/VacationDefinitionCacheTests.cs` | Nuevo |
| `docs/infraestructura/optimizacion/09-verificacion-query-store-fase2.sql` | Modificado |
| `docs/infraestructura/optimizacion/10-implementacion-fase31.md` | Nuevo |

No se tocaron migraciones, índices, Azure ni el despliegue. Los cambios locales preexistentes se
preservaron (las ediciones se hicieron sobre ellos, sin revertirlos).

---

## 7. Compilación y pruebas

| Validación | Resultado |
|---|---|
| `dotnet build src/Ibr.Infrastructure/Ibr.Infrastructure.csproj -c Debug` | **0 errores, 0 advertencias** |
| `dotnet build tests/Ibr.Tests/Ibr.Tests.csproj -c Debug` | **0 errores, 0 advertencias** |
| Focus A/B/C: `IndicatorSnapshotRefreshTests`, `VacationFifoProposalServiceTests`, `VacationDefinitionCacheTests` | **29 superadas, 0 fallidas** |
| Regresión amplia: `FullyQualifiedName~Vacation & !~SqlServer` + `DbContextConcurrencyTests` + `MaestrosServiceTests` | **682 superadas, 16 omitidas, 0 fallidas** (698) |

Las 16 omitidas son pruebas que requieren SQL Server/Azure real (fixtures no disponibles), no
regresiones.

---

## 8. Mediciones comparativas (entorno de prueba)

| Caso | Antes | Después | Evidencia |
|---|---:|---:|---|
| Mes cerrado: consultas a ledger/definiciones/planes/solicitudes | ~20–30 sentencias [estructural] | **0** en esas tablas; **2** totales (empleado + snapshot) | `Mes_cerrado_no_carga_ledger_ni_dependencias` |
| Revisión FIFO: 2 solicitudes con período | **2** consultas de revisión | **1** | `Revision_concreta_bloquea_solo_su_periodo_y_reutiliza_una_sola_consulta` |
| Definiciones: 20 lecturas concurrentes | 20 cargas potenciales | **1** carga | `Cargas_simultaneas_comparten_una_sola_lectura` |
| Definiciones: caché deshabilitada, 2 lecturas | 2 | **2** (fallback directo) | `Deshabilitada_lee_siempre_de_la_base` |
| Invalidación durante lectura | podía publicar dato anterior | no publica; siguiente lectura recarga | `Invalidacion_durante_la_carga_no_publica_el_dato_anterior` |

> Estas cifras son **mediciones de prueba** (SQLite + interceptores), no Query Store de producción.
> El script `09` sigue siendo el instrumento para confirmar el impacto real.

---

## 9. Riesgos pendientes

1. **Medición productiva pendiente:** sin acceso a Query Store/Azure no se puede afirmar la reducción
   real de CPU/ejecuciones. Ejecutar `09` antes/después en la misma ventana.
2. **Fan-out de meses intacto:** el 22.956 de `RecalcularEmpleadoAsync` sigue; ahora los meses
   cerrados son baratos. Acotar el conjunto de meses es una optimización posterior (Fase 2 §A.2).
3. **Caché multi-instancia:** invalidación local; TTL 30 min por defecto. Producción declarada de una
   instancia, pero si se escala, revisar.
4. **Visibilidad transaccional de la caché:** no ve definiciones no confirmadas en otro contexto. El
   único escritor actual confirma antes de leer; documentar para futuros escritores.
5. **Prueba preexistente engañosa:** `Recalculo_operativo_preserva_el_mes_cerrado` usa octubre 2026
   (anterior a `PrimerMes = diciembre 2026`), por lo que retorna antes de evaluar la regla de cierre.
   La nueva prueba `Mes_cerrado_no_carga_ledger_ni_dependencias` cubre realmente el caso; se dejó la
   prueba antigua sin cambios para no ampliar el alcance.
6. **OpenJSON (6623/6290)** no se abordó en esta fase; sigue pendiente.
7. **Sin cambios de índices/CTE** (QueryID 872) en esta fase.

---

## 10. Qué NO se hizo

- No se cambió el conjunto/fan-out de meses recalculados.
- No se modificó `ActualizadoEn` ni la semántica de cierre/auditoría.
- No se tocaron Azure, Always On, scheduler, cron, índices ni migraciones.
- No se desplegó a producción.
- No se introdujeron servicios externos ni refactorizaciones ajenas.
- No se alteró `EnsureCanWriteAsync`, suplantación read-only, ledger V2 ni idempotencia.
