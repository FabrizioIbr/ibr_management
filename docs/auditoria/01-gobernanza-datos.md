# Fase 1 — Gobernanza de datos y dependencias históricas

> **Estado:** cambios limitados a `.gitignore` y a este informe. No se eliminó, movió ni renombró
> ningún dato. No se modificó historial Git. No se tocó lógica de negocio, MPAV, migraciones ni
> hashes contractuales. No se ejecutaron importaciones, reconstrucciones ni operaciones contra BD.
>
> **Fecha:** 2026-12-09
> **Base:** `docs/auditoria/inventario-estructural.md` (Fase 1, auditoría estructural).

---

## 1. Resumen ejecutivo

Tras la estabilización de Ledger V2, ninguna de las dependencias históricas analizadas es necesaria
para el **funcionamiento habitual de la aplicación**:

- `data_cese.xlsx` **no lo lee ningún código**; solo lo citan documentos y los scripts de despliegue
  para **bloquearlo** del paquete.
- `data_master.xlsx` alimenta una **funcionalidad retirada** (importación C1 / Base Maestra). La UI
  redirige y la API responde `410 Gone`. Solo lo usa **una prueba automatizada** que lee el archivo real.
- `macro_indemnizable.xlsm` y `vacaciones_acumuladas_compensadas.xlsx` alimentan la **reconstrucción
  histórica de una sola ejecución** (`Ibr.HistoricalIncorporationRunner`). La ruta de inventario
  basada en Excel existe en código pero **no está expuesta** en UI ni API.
- `db/db_queries/` alimenta la **simulación de apertura** (`tools/Ibr.OpeningSimulation`) y el
  importador de escenario B. Ninguno se invoca desde la aplicación en ejecución.
- `artifacts/` es **evidencia de salida** de herramientas; la aplicación no lo lee.

Por tanto, la aplicación puede operar sin esos archivos **una vez cerrada la adopción definitiva**,
salvo que se requiera reproducir auditorías o simulaciones históricas. El riesgo real no es funcional
sino de **custodia, reproducibilidad y privacidad**.

Se implementaron reglas **explícitas y portables** en `.gitignore` (antes dependían de
`.git/info/exclude`, que no viaja con el repositorio) y se ancló `/artifacts/` a la raíz para no ocultar
carpetas legítimas homónimas. **No se retiró del índice** ningún archivo versionado ni se reescribió
historial: eso requiere aprobación (§8).

---

## 2. Método y alcance

Se revisaron referencias en `src/`, `tests/`, `tools/`, `scripts/`, `.csproj`, configuración y
documentación, y se contrastó con el historial Git (`git log --all -- <ruta>`, `git cat-file -e HEAD:<ruta>`)
y con las reglas de exclusión (`.gitignore` y `.git/info/exclude`). Para cada dependencia se determinó
si es alcanzable desde:

- arranque/DI y peticiones normales (runtime),
- endpoints o páginas (UI/API),
- trabajos programados,
- herramientas CLI (`tools/`),
- pruebas automatizadas,
- o solo documentación/evidencia.

No se expone información personal: los archivos sensibles se describen por propósito y agregados.

---

## 3. Dependencias reales de datos

### 3.1 `data_cese.xlsx` (raíz)

| Aspecto | Resultado |
|---|---|
| Referencias en código | **Ninguna** en `src/`, `tests/` ni `tools/`. |
| Referencias en scripts | `scripts/publish.ps1:526` y `scripts/deploy.ps1:567` lo **bloquean** del paquete (regex de datos de prueba/sensibles). |
| Referencias en docs | `docs/historico/ceses-liquidaciones/diagnostico-fase1.md:66,221,284`, `descubrimiento-zoho.md:234`. Declarado dato personal y "no versionar". |
| Categoría de dependencia | **Ninguna dependencia de ejecución.** Es un Excel operativo externo al software. |
| Runtime | No aplica: no se lee. |
| Tras adopción | La aplicación funciona sin él. |

### 3.2 `docs/arquitectura/data_master.xlsx`

| Aspecto | Resultado |
|---|---|
| Referencias en código | `ReporteExcelImportService.DefaultRelativePath` y resolución de ruta (`ReporteExcelImportService.cs:22,372,376`). |
| Registro DI | `DependencyInjection.cs:280` registra `IReporteExcelImportService`. |
| Consumidores en UI/API | **Ninguno.** `BaseMaestra.razor` es una sección retirada que redirige; `MasterDataController` devuelve `410 Gone` en todos sus endpoints. |
| Pruebas | `ReporteExcelImportServiceTests.Real_repository_workbook_loads_into_c1` lee **el archivo real** resolviéndolo desde el árbol del repositorio (sube hasta 8 niveles desde `AppContext.BaseDirectory`). Es la única dependencia automatizada real. |
| Consumidores internos de la tabla | `VacationLedgerConsolidatorService` lee `Vacaciones_ReporteExcel` (la **tabla**), no el Excel. |
| Categoría | **Importación manual retirada** + **Pruebas automatizadas** (1 prueba). |
| Runtime | No: la funcionalidad está retirada. |
| Tras adopción | La app funciona sin él; la **suite completa** no (esa prueba falla si el archivo no está). |

### 3.3 `docs/arquitectura/macro_indemnizable.xlsm` y `vacaciones_acumuladas_compensadas.xlsx`

| Aspecto | Resultado |
|---|---|
| Referencias en código | `VacationHistoricalSourceReader.cs:38-41`; `VacationOpeningScenarioBImporter.cs:27-28` (hashes); `VacationOpeningSimulationService.cs:24-25` (lista de archivos exigidos). |
| Servicio que los lee | `VacationHistoricalConciliationService.BuildAsync` → `VacationHistoricalSourceReader.Read`. |
| Alcanzabilidad en la app | **No expuesta**: `GetInventarioHistoricoAsync` / `SimularIncorporacionHistoricaAsync` / `SimularConciliacionHistoricaAsync(ct)` no tienen consumidor en `Ibr.Web` ni `Ibr.Api`. La UI solo usa el overload `SimularConciliacionHistoricaAsync(ConciliacionHistoricaInput)` (`VacacionesConveniosPanel.razor:464`), que **no** lee estos Excel. |
| Herramienta que los usa | `tools/Ibr.HistoricalIncorporationRunner` instancia `VacationHistoricalConciliationService` (`Program.cs:75,171`) y localiza la raíz por la presencia de `macro_indemnizable.xlsm` (`Program.cs:341`). |
| Pruebas | `VacationHistoricalConciliationTests` usa **fuentes sintéticas en memoria**; no lee los Excel reales. |
| Categoría | **Reconstrucción histórica de una sola ejecución** + insumo de simulación por herramienta. |
| Runtime | No. |
| Tras adopción | La app funciona sin ellos. Se conservan para trazabilidad/auditoría y por si se re-ejecuta una reconstrucción. |

### 3.4 `db/db_queries/`

| Aspecto | Resultado |
|---|---|
| Referencias en código | `VacationOpeningScenarioBImporter.cs:16-34,66,182` (manifiesto SHA-256 y lectura); `VacationOpeningSimulationService.cs:18-34` (lista de archivos exigidos). |
| Registro DI | `IVacationOpeningSimulationService` / `IVacationOpeningScenarioBImporter` (`DependencyInjection.cs:265-266`). |
| Consumidores en UI/API | **Ninguno.** |
| Herramientas | `tools/Ibr.OpeningSimulation` (`Program.cs:96,131`); `docs/modulos/vacaciones/motor-7-8-15.md:136,139` documenta herramientas asociadas. |
| Pruebas | `VacationOpeningSimulationServiceTests` usa `SourceRoot: "C:\\no-existe"` y valida la lista de faltantes; **no depende de los archivos reales**. |
| Categoría | **Simulación** + **Evidencia de auditoría**. |
| Runtime | No. |
| Tras adopción | La app funciona sin este directorio; solo se necesita para reproducir la simulación de apertura / escenario B. |

### 3.5 `artifacts/`

| Aspecto | Resultado |
|---|---|
| Escritura | `tools/Ibr.HistoricalIncorporationRunner/Program.cs:31` escribe `artifacts/historico_incorporacion`; `tools/Ibr.VacationFractionationSimulation/Program.cs:266` escribe `artifacts/fraccionamiento`. |
| Lectura | **Ninguna** en `src/`, `tests/`, `tools/` ni `scripts/`. |
| Categoría | **Evidencia de auditoría** (salida de herramientas). |
| Runtime | No. |
| Tras adopción | La aplicación funciona sin él. Es evidencia de una ejecución / dry-run. |

### 3.6 Resumen de categorías

| Dependencia | Runtime app | Importación manual | Reconstrucción 1 ejecución | Simulación | Pruebas | Evidencia |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| `data_cese.xlsx` | — | — | — | — | — | (operativa externa) |
| `data_master.xlsx` | — | (retirada) | — | — | ✅ | — |
| `macro_indemnizable.xlsm` | — | — | ✅ | ✅ (tool) | — | ✅ |
| `vacaciones_acumuladas_compensadas.xlsx` | — | — | ✅ | ✅ (tool) | — | ✅ |
| `db/db_queries/` | — | — | ✅ | ✅ (tool) | — | ✅ |
| `artifacts/` | — | — | — | — | — | ✅ |

---

## 4. Funcionalidades disponibles vs. efectivamente utilizadas

| Funcionalidad | ¿Disponible en código? | ¿Utilizada hoy? | Evidencia |
|---|---|---|---|
| Importación C1 / Base Maestra (`data_master.xlsx`) | Sí (servicio registrado) | **No**: UI redirige, API responde `410` | `BaseMaestra.razor:1`, `MasterDataController.cs` |
| Consolidación C4 / auditoría de descuadres | Sí | **Sí**, contra la tabla `Vacaciones_ReporteExcel` (no el Excel) | `RemuneracionesWorkbenchService.cs:514` |
| Inventario histórico desde Excel (macro/acumuladas) | Sí | **No**: sin consumidor en UI/API | `VacationHistoricalConciliationService.cs:26`; sin referencias Web/API |
| Incorporación histórica (apply) | Sí, vía herramienta | **Una vez** (runner manual) | `HistoricalIncorporationRunner/Program.cs:75,171` |
| Simulación de apertura / escenario B | Sí | **Solo por herramienta** | `Ibr.OpeningSimulation/Program.cs` |
| Fraccionamiento 7-8-15 (motor/servicio) | Sí | **Sí** (funcionalidad vigente) | `VacationFractionationService`, UI Remuneraciones |
| Adopción de fraccionamiento | Herramienta | **Una vez** (evidencia en `artifacts/fraccionamiento-adopcion`) | `Ibr.VacationFractionationAdoption` |
| Ledger V2 (operación) | Sí | **Sí** (estabilizado) | Servicios de vacaciones/movimientos/ledger |

**Conclusión:** las dependencias históricas soportan funciones **retiradas, manuales o de una sola
ejecución**. La aplicación vigente (Ledger V2 + fraccionamiento + auditoría C4 sobre BD) no las requiere
en ejecución normal.

---

## 5. Seguridad: estado del versionado

### 5.1 Archivos sensibles actualmente versionados

| Ruta | Estado | Sensibilidad | Evidencia |
|---|---|---|---|
| `data_cese.xlsx` | **Versionado** (HEAD, commit `869bfd8`) | Dato personal de ceses | La doc lo declara "no versionar"; los scripts lo bloquean del paquete |
| `docs/arquitectura/data_master.xlsx` | **Versionado** (2 commits históricos) | Datos maestros de personal (a confirmar) | Insumo de prueba/importador |

### 5.2 Versionados históricamente pero no en HEAD

No se detectaron archivos sensibles que hayan sido versionados y luego retirados. Los dos Excel de
reconstrucción, `db/db_queries/` y `artifacts/` **nunca** estuvieron en Git (0 commits en `--all`).

### 5.3 Excluidos localmente (no versionados)

| Ruta | Exclusión previa | Sensibilidad |
|---|---|---|
| `db/db_queries/` | `.git/info/exclude` (local, no portable) | CSV de empleados/saldos/solicitudes |
| `docs/arquitectura/macro_indemnizable.xlsm` | `.git/info/exclude` | Nómina histórica |
| `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | `.git/info/exclude` | Nómina histórica |
| `artifacts/**` | `.gitignore` genérico `artifacts/` | Evidencia con datos de empleados |

### 5.4 Cambios realizados en `.gitignore`

Se añadió una sección explícita **por ruta** (sin patrones genéricos `*.xlsx`/`*.csv`, que ocultarían
archivos legítimos):

- `/data_cese.xlsx`
- `/docs/arquitectura/macro_indemnizable.xlsm`
- `/docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx`
- `/db/db_queries/`
- `/artifacts/`

Además se **ancló a la raíz** la regla de build de .NET (`artifacts/` → `/artifacts/`), para que no
oculte carpetas legítimas llamadas `artifacts` en otras partes del árbol.

**Importante:** `.gitignore` **no retira** archivos ya versionados. `data_cese.xlsx` y
`data_master.xlsx` siguen en el índice. Su retiro requiere aprobación y no se ejecutó.

No se modificó `.git/info/exclude` (archivo local no versionado); las reglas portables ahora viven en
`.gitignore`.

---

## 6. Manifiesto de datos y evidencias

> Los hashes son de integridad, no información personal. Los marcados "contractual" están fijados en
> código y **no deben alterarse**. La "ubicación externa" es una recomendación; no se copió nada.

| Conjunto | Finalidad | Dependencias | Sensibilidad | Hash | Conservación | Condición de retiro | Ubicación externa recomendada |
|---|---|---|---|---|---|---|---|
| `data_cese.xlsx` | Excel operativo de ceses | Documentos de ceses; scripts lo bloquean | **Alta (PII)** | Sin hash contractual | Mientras el proceso de ceses lo use | Aprobación de negocio + sustitución formal | Almacenamiento seguro de RRHH con control de acceso |
| `docs/arquitectura/data_master.xlsx` | Insumo de importación C1 / prueba | `ReporteExcelImportService`; test real | Media-Alta (a confirmar) | Sin hash contractual | Hasta desacoplar la prueba o confirmar que no hay PII | Aprobación + refactor de prueba (fuera de alcance) | Almacenamiento seguro / fixture de pruebas |
| `macro_indemnizable.xlsm` | Reconstrucción histórica | `VacationHistoricalSourceReader`; runner | **Alta (nómina)** | `79A326B8…48C5E5F` (contractual) | Trazabilidad de la reconstrucción aplicada | Cierre formal de la reconstrucción + retención de auditoría cumplida | Repositorio de evidencias cifrado, fuera del workspace |
| `vacaciones_acumuladas_compensadas.xlsx` | Reconstrucción (compras/acumuladas) | Ídem | **Alta (nómina)** | `661A0202…5F889D` (contractual) | Ídem | Ídem | Ídem |
| `db/db_queries/` (6 CSV raíz) | Simulación de apertura / escenario B | `VacationOpeningScenarioBImporter` con manifiesto | **Alta (PII)** | 6 hashes contractuales (ver §6.1) | Evidencia y reproducción de apertura | Adopción definitiva cerrada + auditoría firmada | Repositorio de evidencias cifrado con manifiesto SHA-256 |
| `db/db_queries/auditoria_reconstruccion/**` | Evidencia de auditoría | Informes y scripts de reconstrucción | **Alta (PII)** | Parcial (script con hash contractual) | Trazabilidad de la auditoría | Retención legal cumplida | Ídem, por campaña/fecha |
| `artifacts/historico_incorporacion/**` | Evidencia de incorporación | `Ibr.HistoricalIncorporationRunner` | **Alta (PII)** | Sin hash contractual | Evidencia de la ejecución (simulate/apply) | Validación de la aplicación + retención | Ídem |
| `artifacts/fraccionamiento-v3/**` | Evidencia de simulación vigente | `Ibr.VacationFractionationSimulation` | Alta (PII) | Sin hash contractual | Referencia documental (`motor-7-8-15.md:172`) | Sustitución por nueva corrida oficial | Ídem |
| `artifacts/fraccionamiento`, `-v2`, `-adopcion`, `vacation-dry-run-*` | Evidencia de corridas previas | Herramientas | Alta (PII) | Sin hash contractual | Solo si aportan trazabilidad | Tras validar la corrida vigente | Archivo histórico de evidencias |

### 6.1 Hashes contractuales de `db/db_queries` (fijados en código — no modificar)

| Archivo | SHA-256 |
|---|---|
| `db/db_queries/empleados.csv` | `420B626414A2EDE34EF336448D9F2839DF37FD862CD114FC954DE347565974F5` |
| `db/db_queries/empleados_primer_periodo.csv` | `ED09945592A1BF53561831F4E66DC6E5C0FF82ADB5ADAD0F3B9700994144E056` |
| `db/db_queries/ledger_final_completo.csv` | `6A89D6AA5FB49641C6101666E31F352D307F02CEC0B0577E25F308847AA0EC5D` |
| `db/db_queries/reservas_aprobadas.csv` | `89158946A90F33DD343CC0FB61CEB2D1C0459E4D37BF5308FEAFEAF71175926A` |
| `db/db_queries/solicitudes.csv` | `E3CB81C3BC01DC4F6B88EB71E9A2444795C4761F9CA5BD6DFC0C2EF8C2517ADA` |
| `db/db_queries/truncas.csv` | `B13C1C9D9F0660BE18E7524D0FFC50B26CC16E4C24D50567142E2C002FED701A` |

> `src/Ibr.Infrastructure/Vacations/VacationOpeningScenarioBImporter.cs:21-29` fija también los hashes
> de los dos Excel y de `Generar-EscenarioB846.ps1`. Cualquier copia externa debe verificar esos valores.

---

## 7. Ledger V2: clasificación de componentes

> Solo clasificación. **No** se eliminan ni modifican componentes.

| Componente | Rol | Clasificación |
|---|---|---|
| `VacationOpeningSimulationService`, `VacationOpeningStagingWriter`, `VacationOpeningPromotionService` | Simulación/promoción de apertura | **Reutilizable bajo demanda**; promoción ya ejecutada → **Histórico** |
| `VacationOpeningScenarioBImporter` (+ dependencia `db/db_queries`) | Importador escenario B | **Reutilizable bajo demanda** (reproducir auditoría) |
| `VacationHistoricalConciliationService` + `VacationHistoricalSourceReader` / `Reconciler` / `IncorporationWriter` | Reconstrucción e incorporación histórica | **Histórico de una sola ejecución** (evidencia en `artifacts/historico_incorporacion`) |
| `IReporteExcelImportService` / `ReporteExcelImportService` | Importación C1 | **Candidato a retiro** (funcionalidad retirada; sin consumidor) — conservar hasta retirar la prueba asociada |
| `MasterDataController` (tombstone `410`) | Contrato de rutas retiradas | **Histórico** → **Candidato a retiro** en una fase posterior |
| `VacationLedgerConsolidatorService` (C4) | Auditoría contra tabla C1 | **Pendiente de validación** (solo uso de auditoría) |
| `VacationFractionationService` / motor / atribución / políticas | Fraccionamiento vigente | **Permanente** |
| `tools/Ibr.VacationFractionationSimulation` | Simulación de fraccionamiento | **Reutilizable bajo demanda** |
| `tools/Ibr.VacationFractionationAdoption` | Adopción de fraccionamiento | **Histórico de una sola ejecución** (evidencia existente) |
| `tools/Ibr.OpeningSimulation` | Dry-run de apertura | **Reutilizable bajo demanda / Histórico** |
| `tools/Ibr.HistoricalIncorporationRunner` | Reconstrucción histórica | **Histórico de una sola ejecución** |
| `tools/Ibr.SqlReadOnlyCheck` | Verificación read-only | **Permanente** (utilidad) |
| `tools/Ibr.Reproject` | Reproyección | **Pendiente de validación** (sin referencias documentales) |
| `tools/Ibr.VacationRegularization` | Regularización | **Pendiente de validación** (sin referencias documentales) |
| `tools/Ibr.RealDataDryRun` | Directorio vacío | **Candidato a retiro** |
| `db/queries/ledger-vacacional/*` | Verificación read-only | **Reutilizable bajo demanda** |
| `db/queries/{rebuild_,mapeo_,ajuste_,piloto_,remapeo_,limpieza_}*` | Correcciones one-off destructivas | **Candidato a retiro** (validar; no son migraciones) |
| `artifacts/**` | Evidencia de ejecuciones | **Histórico de una sola ejecución** |

---

## 8. Riesgos pendientes y decisiones que requieren aprobación

| ID | Riesgo / decisión | Impacto | Acción recomendada |
|---|---|---|---|
| G1 | `data_cese.xlsx` sigue en HEAD y en el historial | Alto (PII) | Aprobar retiro del índice y decidir si se reescribe historial (no hacerlo sin acuerdo) |
| G2 | `data_master.xlsx` versionado con posible PII | Medio-Alto | Confirmar sensibilidad; desacoplar la prueba del archivo real y decidir custodia |
| G3 | Datos históricos dependen de rutas locales no portables | Alto (reproducibilidad) | Aprovisionamiento documentado desde almacenamiento externo + verificación de hashes |
| G4 | Evidencia de negocio en `artifacts/` (ignorado) | Medio | Política de archivado externo antes de cualquier limpieza de build |
| G5 | Retiro de `db/queries` destructivos | Medio | Mover/renombrar en una fase posterior; no ejecutar |
| G6 | Componentes de reconstrucción/apertura sin consumidor | Medio | Decidir retiro o conservación conforme §7 |
| G7 | Retención legal de evidencia con PII | Alto | Definir plazo y responsable de retención con RRHH/Legal |
| G8 | MPAV en línea independiente | Medio | No tocar sus archivos; esta fase no lo modifica |

---

## 9. Recomendaciones concretas de conservación / retiro

**Conservar (con custodia externa):**
- `macro_indemnizable.xlsm`, `vacaciones_acumuladas_compensadas.xlsx` y los 6 CSV contractuales de
  `db/db_queries/`, con verificación de los hashes de §6.1.
- Evidencia `artifacts/historico_incorporacion` y `artifacts/fraccionamiento-v3` mientras se requiera
  trazabilidad.

**Conservar en el repositorio (por ahora):**
- `docs/arquitectura/data_master.xlsx` hasta desacoplar `Real_repository_workbook_loads_into_c1`.

**Retiro diferido (requiere aprobación):**
- `data_cese.xlsx` del índice (y decisión sobre historial).
- `artifacts/fraccionamiento`, `-v2`, `test.txt` y corridas supersedidas.
- `tools/Ibr.RealDataDryRun` (vacío) y, tras validación, `Ibr.Reproject` / `Ibr.VacationRegularization`.
- Scripts destructivos de `db/queries` (mover fuera del árbol de migraciones).

**No realizar en esta fase:** borrar/mover datos, reescribir historial, modificar hashes, tocar MPAV.

---

## 10. Cambios realizados

| Archivo | Cambio |
|---|---|
| `.gitignore` | Reglas explícitas por ruta para datos sensibles locales; regla de build `/artifacts/` anclada a la raíz. Sin patrones genéricos que oculten archivos legítimos. |
| `docs/auditoria/01-gobernanza-datos.md` | Este informe. |

**No se modificó** ningún archivo de datos, código, migración, configuración de aplicación ni historial Git.
**No se retiró del índice** ningún archivo versionado. Los cambios preexistentes del usuario se preservaron.
