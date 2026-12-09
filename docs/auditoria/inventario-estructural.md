> **Estado posterior (2026-12-09):** la estructura documental y las rutas citadas en este informe se actualizaron en la Fase 3; ver `docs/auditoria/03-reorganizacion-documental.md`. El diagnostico original se conserva fiel a su fecha.

# Auditoría estructural y deuda técnica — iBr Management (Fase 1)

> **Estado:** solo lectura. No se eliminó, movió, renombró ni modificó ningún archivo de código,
> migración, configuración o dato. No se ejecutaron migraciones ni consultas contra bases de datos.
> Este documento es el único artefacto generado por la auditoría.
>
> **Fecha de auditoría:** 2026-12-09
> **Rama analizada:** estado de trabajo actual (5 archivos de código ya modificados por el usuario antes de esta auditoría; no se tocaron).

---

## 1. Resumen ejecutivo

El repositorio está **funcionalmente vivo y bien gobernado a nivel de código de aplicación** (`src/`, `tests/`,
`db/migrations/`), pero arrastra cuatro focos de deuda estructural que hoy no rompen el build y sí complican
el mantenimiento, la reproducibilidad y la seguridad:

1. **Evidencia y datos sensibles fuera de control de versiones de forma frágil.** `db/db_queries/` (≈100 MB,
   348 CSV, datos de empleados), `artifacts/` (3,3 MB de evidencia de procesos) y dos Excel de nómina
   (`macro_indemnizable.xlsm`, `vacaciones_acumuladas_compensadas.xlsx`) son insumos **reales del código y
   de las pruebas**, pero están excluidos solo por reglas genéricas o por `.git/info/exclude` local (no portable).
   Además, `data_cese.xlsx` está **versionado en Git** pese a que la propia documentación lo señala como dato
   personal que no debe versionarse.
2. **Esquema sin baseline.** `db/baseline/` y `db/archive/` solo contienen `.gitkeep`; el esquema es la suma
   manual de **92 migraciones** aplicadas de forma selectiva. Es la causa raíz de *drift* ya documentada.
3. **Documentación divergente.** Conviven documentos vigentes con otros superados y con referencias a rutas
   que ya no existen (`sql/`, 74 migraciones, `docs/historico/diccionario-datos.md`). La documentación de auditoría de
   datos (`docs/database/`) está cerrada pero desactualizada en cifras.
4. **Utilidades y artefactos de proceso sin política de ciclo de vida.** 8 de 10 proyectos de `tools/` no
   están en la solución; hay versiones sucesivas de salidas (`fraccionamiento` v1/v2/v3, `resultado_corte_*`,
   `reconstruccion_consolidada_*`); existen scripts de un solo uso y un directorio vacío (`Ibr.RealDataDryRun`).

**Conclusión:** no se requiere una reescritura. Se requiere **gobernanza de artefactos y datos**, **un baseline
de esquema**, **consolidación documental con marcado de vigencia** y **higiene de herramientas**. Todo ello es
incremental y reversible; ninguna acción debe ejecutarse sin autorización (ver §9).

---

## 2. Estructura actual del repositorio

### 2.1 Nivel raíz (archivos versionados)

| Ruta | Tamaño | Rol aparente |
|---|---|---|
| `AGENTS.md` | 3,5 KB | Instrucciones y reglas innegociables para agentes/desarrollo. **Vigente.** |
| `CLAUDE.md` | 1,4 KB | Extiende `AGENTS.md` + `docs/estandares/ui-standards.md` con estado del planificador. **Vigente.** |
| `OPEN.md` | 0,7 KB | Índice de documentación (no duplica). **Vigente.** |
| `README.md` | 23,6 KB | Documento principal de proyecto. **Vigente** con referencias puntuales a `sql/` obsoleto. |
| `AGENTS.md` / `.editorconfig` / `Directory.Build.props` | — | Configuración de codificación UTF-8 y estilo. **Vigente.** |
| `.env.example` | 0,3 KB | Plantilla de variables (incluye un `CLIENT_ID` de Azure, no secreto). **Vigente.** |
| `.gitignore` | 8,7 KB | Ignora build, logs, `App_Data/`, `artifacts/`. **Vigente** con decisiones problemáticas (§5). |
| `Ibr.Management.slnx` | 0,6 KB | Solución; **solo incluye 2 de 10** proyectos de `tools/`. |
| `data_cese.xlsx` | 68 KB | Excel operativo de ceses; **dato personal versionado**. Ver §5. |
| `app-pw.out.log` / `app-pw.err.log` | 4 KB / 0 B | Logs de ejecución local (ignorados). **Generados.** |

### 2.2 Directorios de primer nivel

| Directorio | Tamaño (incl. bin/obj) | Contenido |
|---|---|---|
| `src/` | ≈781 MB | 5 proyectos .NET (Domain, Application, Infrastructure, Api, Web). Fuente de la aplicación. |
| `tests/` | ≈618 MB | Un proyecto xUnit (`Ibr.Tests`), ≈130 archivos de prueba. |
| `tools/` | ≈1.454 MB | 10 utilidades de operación/simulación (la mayor parte del peso es `bin/obj`). |
| `db/` | ≈101 MB | Migraciones, consultas, baseline/archivo (vacíos) y `db_queries/` (≈100 MB local). |
| `docs/` | ≈3,5 MB | 72 Markdown + diagramas C4 + diccionarios + auditorías + datos maestros. |
| `artifacts/` | ≈3,3 MB | Evidencia generada por herramientas (ignorada por `.gitignore`). |
| `scripts/` | ≈0,1 MB | `publish.ps1`, `deploy.ps1`, `README.md`. |
| `App_Data/` | — | Ignorado; solo logs de workload local, sin configuración real hoy. |
| `.github/` | — | `copilot-instructions.md` (delega en `AGENTS.md` y `ui-standards`). |
| `.vscode/` | — | `settings.json` (solución por defecto). |

### 2.3 Reglas de exclusión vigentes (clave para entender el riesgo)

| Ruta | Mecanismo | Portabilidad |
|---|---|---|
| `artifacts/` | `.gitignore` línea `artifacts/` (regla de build .NET) | Sí (repo) |
| `bin/`, `obj/`, `*.log`, `App_Data/` | `.gitignore` | Sí |
| `db/db_queries/` | **`.git/info/exclude`** | **No** (solo local) |
| `docs/arquitectura/macro_indemnizable.xlsm` | **`.git/info/exclude`** | **No** (solo local) |
| `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | **`.git/info/exclude`** | **No** (solo local) |

> El uso de `.git/info/exclude` para datos que **el código necesita** implica que un clon limpio del
> repositorio no puede reproducir importaciones, simulaciones ni auditorías.

---

## 3. Inventario clasificado

Clasificación usada: **OPERATIVO**, **DESARROLLO**, **DOCUMENTACIÓN VIGENTE**, **HISTÓRICO RELEVANTE**,
**GENERADO**, **DUPLICADO**, **OBSOLETO**, **INDETERMINADO**.
(Un mismo grupo puede tener doble etiqueta; se indica la principal.)

### 3.1 `db/migrations/` — OPERATIVO / DESARROLLO

| Elemento | Propósito | Evidencia / dependencias | Riesgo | Clase |
|---|---|---|---|---|
| `01…92_*.sql` (92 scripts) | Evolución manual del esquema | Ejecutados a mano antes del build; referenciados por `README.md`, `scripts/README.md`, `docs/database/*`; la app no migra sola | Medio: 92 scripts, aplicación selectiva, sin baseline | OPERATIVO |
| `_PLANTILLA.sql.template` | Plantilla idempotente | `db/LEEME.md` y `docs/estandares/convenciones.md` | Bajo | DESARROLLO |
| `LEEME.md` | Estrategia y estado de ejecución | Lista 01–82; **el directorio ya tiene 92** (83–92 no figuran en la tabla) | Medio: índice incompleto | DOCUMENTACIÓN VIGENTE (parcial) |
| `RETIRADOS.md` | Lista roja de scripts | Regla de no reescritura; `40` aborta con `THROW 51140` | Bajo | DOCUMENTACIÓN VIGENTE |

### 3.2 `db/archive/` y `db/baseline/` — INDETERMINADO (placeholders)

| Ruta | Contenido | Evidencia | Clase |
|---|---|---|---|
| `db/baseline/` | Solo `.gitkeep` | `db/LEEME.md` asume `00_baseline.sql`; `docs/database/README.md` confirma que no existe | **INDETERMINADO** (deuda crítica) |
| `db/archive/` | Solo `.gitkeep` | `db/LEEME.md` prevé mover 01–52 tras generar baseline; no se hizo | **INDETERMINADO** |

> No se consideran obsoletos: son **carpetas de un plan no ejecutado**, no residuos.

### 3.3 `db/queries/` — DESARROLLO / OPERATIVO manual

22 scripts SQL ad hoc (no migraciones). Subcarpeta `ledger-vacacional/` (5 scripts de verificación **read-only**).

| Grupo | Ejemplos | Dependencias | Riesgo | Clase |
|---|---|---|---|---|
| Verificación read-only | `ledger-vacacional/01…05`, `auditoria_3_tablas.sql` | Citados por `docs/modulos/vacaciones/precision-decimal-cuatro-decimales.md`, `docs/database/*` | Bajo | HISTÓRICO RELEVANTE |
| Backfill / corrección | `ceses_backfill_expediente_clave.sql` | Citado por `docs/modulos/ceses-liquidaciones/modelo-datos.md` | Medio (modifica datos) | OPERATIVO manual |
| Reconstrucción / piloto | `rebuild_movimientos_*`, `remapeo_6881.sql`, `ajuste_6935_*.sql`, `mapeo_*`, `piloto_*` | One-off de campañas de reconstrucción; **sin referencias en código** | **Alto: contienen `DELETE` físicos** (`eliminar_movimientos_truncas.sql`) | OBSOLETO / HISTÓRICO (validar) |

`RETIRADOS.md` advierte explícitamente que `db/queries/*.sql` **no son migraciones** y varias hacen `DELETE`.
`docs/database/06-riesgos.md` recomienda moverlos fuera del árbol de migraciones.

### 3.4 `db/db_queries/` — HISTÓRICO RELEVANTE / OPERATIVO de simulación (local, **no versionado**)

| Aspecto | Dato |
|---|---|
| Volumen | 547 archivos, ≈100,6 MB, **348 CSV**, más proyectos C# auxiliares y `.runtime-tmp` con logs |
| Contenido | Exportaciones de empleados/solicitudes/truncas/reservas, resultados de auditoría de reconstrucción, escenarios A/B, reportes Markdown |
| Dependencias **de código** | `VacationOpeningScenarioBImporter.cs` (manifiesto SHA-256 de 6 CSV + 2 XLSM), `VacationOpeningSimulationService.cs` (lista de archivos exigidos), `tools/Ibr.OpeningSimulation` |
| Exclusión | Solo `.git/info/exclude` (`.git/db_queries/`) — **no portable** |
| Riesgo | Alto: datos personales; 100 MB; no reproducible en clon limpio; `.runtime-tmp` ruido; versiones sucesivas duplicadas |

Subgrupos:
- **Raíz** (`empleados.csv`, `solicitudes.csv`, `ledger_final_completo.csv`, `reservas_aprobadas.csv`,
  `truncas.csv`, `empleados_primer_periodo.csv`): **insumo contractual** del importador de apertura → OPERATIVO
  para simulación, pero sensible.
- `auditoria_reconstruccion/`: campaña de auditoría (README propio), con **versiones sucesivas**:
  `resultado_corte_2026-11-30`, `resultado_corte_2026-12-03`, `resultado_derechos_macro_*`,
  `resultado_actualizado`, `resultado_sincronizacion_empleados`, `reconstruccion_consolidada_2026-12-03[_v2|_final|_pre_fix_manual]`,
  `auditoria_reservas` vs `auditoria_reservas_columnas_confirmadas`. → **HISTÓRICO RELEVANTE + DUPLICADO**.
- `auditoria_reconstruccion/*/*.csproj` + `Program.cs`: proyectos internos no listados en la solución → **GENERADO/DESARROLLO ad hoc**.
- `.runtime-tmp` y `temp/*.log`: **GENERADO** (deberían excluirse).

### 3.5 `artifacts/` — GENERADO / HISTÓRICO RELEVANTE (ignorado por regla de build)

| Subcarpeta | Contenido | Origen | Clase |
|---|---|---|---|
| `historico_incorporacion/` | baseline/candidatos/inventario/resultado/verificación | `tools/Ibr.HistoricalIncorporationRunner` (escribe en `artifacts/historico_incorporacion`) | GENERADO + HISTÓRICO |
| `fraccionamiento/`, `-v2/`, `-v3/` | inventario y resumen con fechas 2026-12-07 | `Ibr.VacationFractionationSimulation` (default `artifacts/fraccionamiento`); v3 citado en `docs/modulos/vacaciones/motor-7-8-15.md` | v3 HISTÓRICO; v1/v2 **DUPLICADO/OBSOLETO** |
| `fraccionamiento-adopcion/` | candidatos-final, adopcion-definitiva/idempotencia/simulación | Evidencia de adopción (la tool imprime JSON por consola; los archivos parecen capturados manualmente) | HISTÓRICO RELEVANTE |
| `vacation-dry-run-6s7b-20261207/` | inventario, resumen, `informe-consolidado.md`, reprojection | Dry-run de fraccionamiento | HISTÓRICO RELEVANTE |
| `fraccionamiento/test.txt` | 0 bytes | Temporal | **OBSOLETO** |

**Riesgo estructural:** `artifacts/` se ignora por la regla estándar de .NET para salidas de build; usarlo para
evidencia de negocio significa que cualquier limpieza de build o clon nuevo la pierde. Además colisiona
semánticamente con el directorio `artifacts/` que genera `dotnet publish`.

### 3.6 `docs/` — mezcla de vigente, histórico y obsoleto

| Documento / grupo | Propósito | Evidencia | Clase |
|---|---|---|---|
| `convenciones.md`, `portales.md`, `deuda.md`, `ui-standards.md`, `despliegue.md` | Reglas y operación | Citados por `AGENTS.md`/`README.md` | **DOCUMENTACIÓN VIGENTE** |
| `estructura.md` | Estructura objetivo | **Referencia `sql/`** (ya no existe) y `NavMenu`; describe árbol distinto al real (`Shell/Shared/Portals`) | VIGENTE con secciones obsoletas |
| `auditoria-estructura.md` | Auditoría de refactor de `Ibr.Web` (rama `refactor-estructura`) | Refleja un estado previo; el árbol objetivo ya se aplicó en parte | **HISTÓRICO RELEVANTE** |
| `database/` (14 md + `verificacion/`) | Auditoría integral de BD, cerrada 2026-11-30 | Dice "74 migraciones"; hoy hay 92; dice script 40 "debe marcarse" (ya marcado) | **DOCUMENTACIÓN VIGENTE (desactualizada en cifras)** |
| `diccionario-datos.md` | Diccionario previo | **La propia `docs/database/02` dice que lo sustituye** | **OBSOLETO** |
| `arquitectura/` (README, `.mmd`, `.html`, `especificacion-ledger-vacacional.md`) | C4 y especificación Ledger V2 | `especificacion` referenciada por `ledger-vacacional/`; los `.mmd` se mantienen a mano | **DOCUMENTACIÓN VIGENTE** |
| `arquitectura/ledger-vacacional/` (5 md) | Fase 1 exploración/ADR de Ledger V2 | Rama `feat/ledger-vacacional-v2`; Ledger V2 ya estabilizado según contexto | **HISTÓRICO RELEVANTE** |
| `decisiones/001…006` | ADR de seguridad/identidad | Citados por `AGENTS.md` implícitamente | **DOCUMENTACIÓN VIGENTE** |
| `ceses-liquidaciones/` (17 md) | Descubrimiento + fases 3–6 + modelo | Fases = bitácora de implementación | Mezcla: `modelo-datos.md`, `normalizacion-periodo.md` vigentes; `implementacion-fase*` **HISTÓRICO** |
| `vacaciones/` (6 md) | Motor 7-8-15, operación Buk/Ledger, precisión decimal | `motor-7-8-15.md` cita herramientas y `artifacts/` | **VIGENTE/HISTÓRICO** |
| `indicadores/` (2 md) | Política mensual | Referenciado por migración 79/51 | **DOCUMENTACIÓN VIGENTE** |
| `administracion/` (9 md) | Auditorías Zoho y motor de conexiones | Algunos de descubrimiento/diagnóstico | VIGENTE/HISTÓRICO |
| `presentacion/` | Presentación de arquitectura | — | DOCUMENTACIÓN VIGENTE |
| `arquitectura/data_master.xlsx` | Insumo real de importación | `ReporteExcelImportService.DefaultRelativePath = "docs/arquitectura/data_master.xlsx"`; incluido en publish | **OPERATIVO** (verificar contenido sensible) |

Duplicidades documentales detectadas: `diccionario-datos.md` ↔ `database/02-diccionario-datos.md`;
`despliegue.md` ↔ `scripts/README.md` (§ de despliegue); `auditoria-estructura.md` ↔ `estructura.md`.

### 3.7 `scripts/` — OPERATIVO

| Archivo | Propósito | Evidencia | Clase |
|---|---|---|---|
| `publish.ps1` | Verifica y empaqueta publicación | Bloquea datos de prueba/secretos (`data_cese`, `data_master`, `employees.json`) | **OPERATIVO** |
| `deploy.ps1` | Preflight y despliegue Azure | Verifica esquema de tablas vigentes, excluye retiradas | **OPERATIVO** |
| `README.md` | Manual de scripts | — | DOCUMENTACIÓN VIGENTE |

### 3.8 `tools/` — DESARROLLO (heterogéneo)

| Proyecto | En solución | Uso / referencia | Clase |
|---|---|---|---|
| `Ibr.MailTest` | Sí | Prueba de correo | DESARROLLO |
| `Ibr.ZohoDiscovery` | Sí | Descubrimiento Zoho | DESARROLLO |
| `Ibr.HistoricalIncorporationRunner` | No | Genera `artifacts/historico_incorporacion`; usa macro XLSM | HISTÓRICO RELEVANTE |
| `Ibr.OpeningSimulation` | No | Lee `db/db_queries` | DESARROLLO (operativo de simulación) |
| `Ibr.VacationFractionationAdoption` | No | Citado en `docs/modulos/vacaciones/motor-7-8-15.md` | DESARROLLO |
| `Ibr.VacationFractionationSimulation` | No | Citado en `docs/modulos/vacaciones/motor-7-8-15.md`; escribe `artifacts/fraccionamiento*` | DESARROLLO |
| `Ibr.VacationRegularization` | No | Sin referencias documentales detectadas | INDETERMINADO |
| `Ibr.Reproject` | No | Sin referencias documentales detectadas | INDETERMINADO |
| `Ibr.SqlReadOnlyCheck` | No | Utilidad de verificación read-only | DESARROLLO |
| `Ibr.RealDataDryRun` | No | **Directorio sin archivos** | **OBSOLETO (placeholder)** |
| `reorganizar.ps1` | — | Migración de estructura "una vez"; menciona `.env`, `ibr_logo.png`, `NavMenu` (ya resueltos) | **OBSOLETO (validar)** |
| `reparar-encoding.ps1` | — | Reparación de mojibake | HISTÓRICO/utilidad puntual |
| `sqldiag-1433.ps1` | — | Diagnóstico de bloqueo SQL pre-login | HISTÓRICO/utilidad puntual |

> 8 de 10 proyectos no están en `Ibr.Management.slnx`, por lo que `dotnet build`/`dotnet test` no los compilan
> ni validan. Riesgo de *bitrot*.

### 3.9 `tests/` — OPERATIVO / DESARROLLO

≈130 archivos xUnit. Sanos como suite principal. Observaciones:
- Varias pruebas son de integración SQL Server y se omiten sin cadena (`CesesSqlServerIntegrationTests`,
  `MpavSqlServerTests`, `VacationFractionationSqlServer*`, `VacationLedgerV2SqlServerTests`, etc.).
- Pruebas como `ReporteExcelImportServiceTests` dependen de `docs/arquitectura/data_master.xlsx`;
  el importador de apertura depende de `db/db_queries` y de los XLSM excluidos localmente.
- No se detectan pruebas que dependan de `artifacts/`.

### 3.10 Sensibles / versionado (resumen)

| Archivo | Versionado | Sensible | Evidencia |
|---|---|---|---|
| `data_cese.xlsx` | **Sí (commit `869bfd8`)** | **Sí** (dato personal de ceses) | `docs/historico/ceses-liquidaciones/diagnostico-fase1.md:284` lo declara riesgo y "no versionar"; `scripts/publish.ps1` y `deploy.ps1` lo bloquean |
| `docs/arquitectura/data_master.xlsx` | Sí | Posible (datos maestros de empleados) | Insumo real del importador; a validar contenido |
| `db/db_queries/**` | No (`.git/info/exclude`) | **Sí** (empleados, DNIs, saldos) | Código lee hashes; `README.md` del directorio lo declara |
| `docs/arquitectura/macro_indemnizable.xlsm` | No (`.git/info/exclude`) | **Sí** (nómina) | Requerido por `VacationHistoricalSourceReader` |
| `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | No (`.git/info/exclude`) | **Sí** | Requerido por `VacationHistoricalSourceReader` |
| `artifacts/**` | No (`.gitignore`) | **Sí** (IDs/datos de empleados) | Evidencia de procesos |
| `app-pw.*.log` | No (`*.log`) | Posible (SQL/params en trazas) | Log local |

---

## 4. Hallazgos y evidencias

### H1 — Evidencia de negocio en `artifacts/` bajo regla de build (Alto)
`artifacts/` está ignorado por la línea estándar de `.gitignore` para salidas de .NET. Sin embargo contiene
evidencia de auditoría y adopción (fraccionamiento, histórico de incorporación, dry-run) que **no es
reproducible sin bases de datos y datos fuente**. Un `git clean -fdx` o una limpieza de build la elimina.

### H2 — Datos fuente no versionados solo localmente (Alto)
`db/db_queries/` (≈100 MB) y los dos XLSM están excluidos vía **`.git/info/exclude`**, que no viaja con el repo.
El código depende de ellos con manifiesto SHA-256 (`VacationOpeningScenarioBImporter`), por lo que en un clon
limpio la simulación de apertura y las pruebas asociadas no pueden ejecutarse. La `especificacion-ledger-vacacional.md`
ya anticipa: "copiar el conjunto completo a un archivo de auditoría inmutable fuera del workspace".

### H3 — Baseline inexistente (Alto)
`db/baseline/` solo tiene `.gitkeep`. `docs/database/README.md` (§2.6) y `db/LEEME.md` lo confirman. El esquema
vivo es la ejecución manual y selectiva de 92 scripts, con varios marcados "NO EJECUTAR". Es la causa raíz de
drift y de la desalineación EF documentada en `docs/database/`.

### H4 — `data_cese.xlsx` versionado (Crítico de seguridad)
Es un Excel operativo con datos personales. Está en Git (`869bfd8 prevent: update`) y la documentación lo
señala como riesgo. Los scripts de despliegue lo bloquean en el paquete, pero **sigue en el historial**.

### H5 — Documentación con referencias muertas (Medio)
`docs/estandares/estructura.md` describe `sql/` (inexistente) y `NavMenu`; `README.md` conserva menciones puntuales a `sql/`.
`docs/database/README.md` fija "74 migraciones" y "15 consultas" (hoy 92 migraciones y 22 `.sql` en `db/queries`,
incluyendo `ledger-vacacional/`). `db/migrations/LEEME.md` no lista 83–92.

### H6 — Duplicidad y versiones sucesivas (Medio)
- `db/db_queries/auditoria_reconstruccion/` tiene múltiples carpetas de resultados equivalentes o supersedidas
  (`_v2`, `_final`, `_pre_fix_manual`, `resultado_actualizado`, `resultado_corte_*`).
- `artifacts/fraccionamiento` v1/v2/v3; `artifacts/fraccionamiento-adopcion` con `candidatos-v3` y `candidatos-final`.
- `docs/historico/diccionario-datos.md` duplicado/superado por `docs/database/02-diccionario-datos.md`.
- `docs/operaciones/despliegue.md` y `scripts/README.md` cubren el mismo despliegue.

### H7 — Utilidades fuera de la solución (Medio)
8 de 10 proyectos en `tools/` no se compilan con `dotnet build` de la solución; no hay pruebas que los cubran.
`Ibr.RealDataDryRun` está vacío. `tools/historico/reorganizar.ps1` ya cumplió su objetivo o quedó parcialmente aplicado.

### H8 — SQL destructivo versionado en `db/queries/` (Medio-Alto)
`db/operaciones/historico/eliminar_movimientos_truncas.sql`, `correccion_comp_acum_piloto.sql`, `mapeo_*.sql`, `rebuild_*.sql`
hacen `DELETE` físicos. Están dentro de `db/`, donde un operador podría confundirlos con migraciones.
`docs/database/06-riesgos.md` ya lo advierte.

### H9 — Fuga de logs y temporales en rutas de datos (Bajo-Medio)
`db/db_queries/auditoria_reconstruccion/.runtime-tmp/` y `temp/` contienen logs de workload; `App_Data/temp/`
también. Son ruido reproducible y no deben acompañar a la evidencia.

### H10 — Documentación de agentes fragmentada (Bajo)
`AGENTS.md`, `CLAUDE.md`, `.github/copilot-instructions.md` y `OPEN.md` se solapan. `OPEN.md` ya actúa de índice;
conviene que los demás enlacen y no repitan, para evitar divergencia.

---

## 5. Riesgos técnicos y de seguridad

| ID | Riesgo | Prob. | Impacto | Evidencia | Mitigación propuesta (no ejecutada) |
|---|---|---|---|---|---|
| R1 | Pérdida de evidencia de negocio en `artifacts/` | Media | Alto | Igual regla que build .NET | Directorio de evidencia separado y explícitamente gestionado (externo/LFS) |
| R2 | Clon limpio no reproducible (`db_queries`, XLSM) | Alta | Alto | `.git/info/exclude`; hashes en código | Documentar ubicación externa + script de aprovisionamiento; no depender de rutas locales |
| R3 | Esquema sin baseline → drift | Alta | Alto | `db/baseline/` vacío; 92 scripts | Generar y versionar baseline schema-only (autorización) |
| R4 | PII en historial Git (`data_cese.xlsx`) | Confirmada | Alto | Commit `869bfd8`; docs | Decidir retiro de HEAD/historial y rotación de artefactos (aprobación) |
| R5 | Ejecución accidental de `db/queries` destructivos | Media | Alto | `DELETE` físicos | Renombrar/mover a `db/operaciones/` o marcarlos como no ejecutables |
| R6 | Herramientas que no compilan ni se prueban | Media | Medio | 8/10 fuera de `.slnx` | Incorporar las vigentes a la solución o archivar las obsoletas |
| R7 | Documentación divergente induce error humano | Alta | Medio | `sql/`, 74 vs 92, diccionario superado | Marcar documentos obsoletos y corregir índices |
| R8 | Secretos o datos en logs locales | Baja | Medio | `app-pw.*.log`, `.runtime-tmp` | Mantener ignorados; limpiar antes de compartir |
| R9 | PII en `db_queries`/XLSM sin custodia formal | Alta | Alto | Datos de empleados/DNI/saldos | Custodia externa cifrada, control de acceso y retención |

---

## 6. Archivos y grupos candidatos a reorganización

> Ningún movimiento se ejecuta en esta fase. Es una lista de candidatos con destino propuesto.

| Origen | Categoría actual | Destino propuesto | Condición |
|---|---|---|---|
| `data_cese.xlsx` | Dato sensible versionado | Fuera del repo (almacenamiento seguro) | Aprobación + decisión de historial |
| `docs/arquitectura/macro_indemnizable.xlsm` | Insumo local excluido | Almacenamiento seguro externo documentado | Aprobación |
| `docs/arquitectura/vacaciones_acumuladas_compensadas.xlsx` | Insumo local excluido | Ídem | Aprobación |
| `db/db_queries/**` | Auditoría/simulación local | Almacenamiento seguro externo + manifiesto | Aprobación y copia verificada |
| `artifacts/historico_incorporacion` | Evidencia generada | `evidence/historico-incorporacion/` (externo o LFS) | Definir política |
| `artifacts/fraccionamiento` (v1/v2) | Versiones supersedidas | Archivar/eliminar tras validar v3 | Validación funcional |
| `artifacts/fraccionamiento/test.txt` | Temporal | Eliminar | Trivial |
| `db/queries/*` destructivos | Consultas ad hoc | `db/operaciones/` (fuera de migraciones) | Aprobación |
| `docs/historico/diccionario-datos.md` | Obsoleto | `docs/historico/` o retirar | Validar que nada lo enlace |
| `docs/historico/auditoria-estructura.md` | Histórico | `docs/historico/` | Tras actualizar `docs/estandares/estructura.md` |
| `docs/historico/ceses-liquidaciones/implementacion-fase*.md` | Bitácora histórica | `docs/historico/ceses/` | Mantener `modelo-datos.md` y `normalizacion-periodo.md` |
| `docs/historico/ledger-vacacional/` | Fase 1 histórica | `docs/historico/ledger-vacacional/` | Mantener enlace desde la especificación |
| `tools/Ibr.RealDataDryRun/` | Vacío | Eliminar | Trivial |
| `tools/historico/reorganizar.ps1` | Un solo uso | `tools/archive/` o eliminar | Validar que ya se aplicó |
| `tools/Ibr.Reproject`, `Ibr.VacationRegularization` | Indeterminados | Evaluar y documentar o archivar | Confirmar uso |

---

## 7. Estructura objetivo propuesta

```
ibr_management/
├─ AGENTS.md · CLAUDE.md · README.md · OPEN.md        (índice; sin duplicar)
├─ .editorconfig · .gitignore · Directory.Build.props
├─ Ibr.Management.slnx                                (incluye src, tests y tools vigentes)
├─ src/                                               (sin cambios)
├─ tests/                                             (sin cambios)
├─ db/
│  ├─ baseline/       00_baseline.sql · 01_datos_referencia.sql
│  ├─ migrations/     NN_AAAA-MM-DD_tema.sql (+ LEEME, RETIRADOS)
│  ├─ archive/        migraciones consolidadas en el baseline
│  └─ operaciones/    consultas ad hoc y destructivas (nunca en un runner de migraciones)
├─ docs/
│  ├─ convenciones.md · portales.md · deuda.md · ui-standards.md · despliegue.md
│  ├─ arquitectura/   C4 vigente + especificación Ledger
│  ├─ database/       auditoría de datos vigente (+ verificacion/)
│  ├─ decisiones/     ADR
│  ├─ auditoria/      este informe + auditorías futuras
│  ├─ modulos/        documentación funcional vigente por módulo (vacaciones, ceses, indicadores…)
│  └─ historico/      bitácoras de fases, auditorías superadas, diccionarios obsoletos
├─ tools/             solo utilidades mantenidas y en la solución
├─ scripts/           publish.ps1 · deploy.ps1 · README.md
└─ evidence/          (externo o gestionado aparte) evidencia generada y datos sensibles
```

Notas de diseño:
- **No** usar `artifacts/` para evidencia de negocio: reservarlo para el término estándar de build .NET.
- Los datos sensibles (XLSM/CSV/Excel) **no** viven en el árbol versionado; se documenta su ubicación externa,
  hash y procedimiento de aprovisionamiento.
- Separar `db/operaciones/` de `db/migrations/` elimina el riesgo de ejecución accidental.

---

## 8. Plan de saneamiento incremental por fases

> Cada fase requiere autorización individual. Ninguna se ejecuta en esta entrega.

| Fase | Objetivo | Entregables | Riesgo | Reversible |
|---|---|---|---|---|
| **F1. Gobernanza de datos** | Cerrar R2, R4, R9 | `.gitignore` explícito para datos sensibles (no solo `.git/info/exclude`), documento de custodia, decisión sobre `data_cese.xlsx` | Alto (historial Git) | Parcial; historial requiere decisión |
| **F2. Baseline de esquema** | Cerrar R3 | `db/baseline/00_baseline.sql` + `01_datos_referencia.sql`, validación contra EF | Medio | Sí (scripts aditivos) |
| **F3. Higiene de consultas** | Cerrar R5 | Mover/renombrar destructivos a `db/operaciones/`, actualizar índices | Bajo | Sí (git) |
| **F4. Consolidación documental** | Cerrar R7, H5, H6 | Marcar obsoletos, corregir `estructura.md`/`README.md`, `docs/historico/`, índice único | Bajo | Sí |
| **F5. Evidencia y artefactos** | Cerrar R1 | Política de `evidence/`, archivar v1/v2, limpiar temporales/logs | Medio | Sí |
| **F6. Herramientas** | Cerrar R6 | Incorporar tools vigentes a `.slnx`, archivar/eliminar obsoletos y vacíos | Bajo | Sí |
| **F7. Migraciones 83–92** | Completar índice | Actualizar `db/migrations/LEEME.md` y `docs/database/*` con cifras reales | Bajo | Sí |

Orden recomendado: **F1 → F2 → F3 → F4 → F5 → F6 → F7**, con validación focalizada tras cada una.

---

## 9. Incertidumbres y decisiones que requieren aprobación

1. **`data_cese.xlsx`:** ¿retirar solo de HEAD o también del historial (reescritura)? La reescritura afecta a
   todos los clones y a los hashes; requiere decisión formal y coordinación.
2. **Custodia de datos sensibles:** ¿dónde viven oficialmente `db/db_queries/`, `macro_indemnizable.xlsm` y
   `vacaciones_acumuladas_compensadas.xlsx`? ¿Se usa almacenamiento cifrado externo, LFS o artefacto de release?
3. **`docs/arquitectura/data_master.xlsx`:** confirmar si contiene datos personales y si debe seguir versionado
   (es insumo de código y se incluye en el publish).
4. **`artifacts/`:** ¿la evidencia de negocio debe conservarse a largo plazo (auditoría legal) o es reproducible
   y desechable? De esto depende si va a almacenamiento externo o se limpia.
5. **`db/queries/`:** confirmar cuáles siguen siendo válidos; los de reconstrucción (`rebuild_*`, `mapeo_*`,
   `ajuste_*`, `piloto_*`) parecen one-off y podrían archivarse.
6. **Herramientas:** confirmar cuáles se mantienen (`OpeningSimulation`, `Fractionation*`, `SqlReadOnlyCheck`,
   `HistoricalIncorporationRunner`) y cuáles se archivan (`Reproject`, `VacationRegularization`, `RealDataDryRun`).
7. **Documentación histórica:** confirmar que `docs/historico/auditoria-estructura.md`, `docs/historico/diccionario-datos.md`,
   `docs/historico/ledger-vacacional/` y las bitácoras `implementacion-fase*` pueden pasar a `docs/historico/`.
8. **Alcance de MPAV:** dado que MPAV evoluciona por separado, confirmar si la auditoría de sus artefactos
   (documentos y pruebas `Mpav*`) debe tener un tratamiento propio en la siguiente fase.
9. **Migraciones 83–92:** confirmar su estado de aplicación en producción para poder documentarlas en el índice
   sin afirmar algo no verificado.

---

### Anexo A — Evidencia de referencias cruzadas (muestra)

- `src/Ibr.Infrastructure/Vacations/VacationOpeningScenarioBImporter.cs:16,21-29` — depende de `db/db_queries` y de los dos XLSM con hashes SHA-256.
- `src/Ibr.Infrastructure/Vacations/VacationOpeningSimulationService.cs:18-34` — lista de archivos exigidos de `db/db_queries`.
- `src/Ibr.Infrastructure/Remuneraciones/VacationHistoricalSourceReader.cs:38-41` — rutas de los XLSM excluidos.
- `src/Ibr.Infrastructure/MasterData/ReporteExcelImportService.cs:22,372-376` — `docs/arquitectura/data_master.xlsx`.
- `tools/Ibr.HistoricalIncorporationRunner/Program.cs:31` — escribe `artifacts/historico_incorporacion`.
- `tools/Ibr.VacationFractionationSimulation/Program.cs:266` — salida por defecto `artifacts/fraccionamiento`.
- `docs/modulos/vacaciones/motor-7-8-15.md:136,139,172` — uso documentado de `Ibr.VacationFractionationAdoption` y `--out artifacts/fraccionamiento-v3`.
- `docs/arquitectura/especificacion-ledger-vacacional.md:177-200` — manifiesto SHA-256 del paquete de auditoría y advertencia de copia externa.
- `db/migrations/RETIRADOS.md` — lista roja y prohibición de ejecutar `db/queries/*`.
- `.git/info/exclude:7` — exclusión local de `db/db_queries/` y de los dos XLSM.
- `docs/historico/ceses-liquidaciones/diagnostico-fase1.md:284` — `data_cese.xlsx` declarado dato personal a no versionar.
- `scripts/publish.ps1:526` y `scripts/deploy.ps1:567` — bloqueo de `data_cese`/`data_master` en el paquete.

### Anexo B — Métricas base

| Métrica | Valor |
|---|---|
| Migraciones SQL | 92 (+ plantilla) |
| Consultas ad hoc `db/queries` | 22 `.sql` (5 en `ledger-vacacional/`) |
| Archivos en `db/db_queries` | 547 (348 CSV) ≈ 100,6 MB |
| Evidencia en `artifacts` | 3,3 MB |
| Documentos Markdown en `docs` | 72 |
| Proyectos en `src` | 5 |
| Proyectos en `tests` | 1 |
| Proyectos en `tools` | 10 (2 en la solución) |
