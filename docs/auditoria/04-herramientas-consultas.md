# Fase 4 — Saneamiento de herramientas y consultas SQL

> **Estado:** ejecutada. No se modificó `src/`, MPAV, Ledger V2, migraciones ni base de datos.
> No se ejecutaron herramientas, SQL, APIs externas ni envíos de correo. No se reescribió historial Git.
> No se usó `git add`, `git clean`, ni se hizo commit/push. Los cambios staged de Fase 1B siguen intactos.
>
> **Fecha:** 2026-12-09

---

## 1. Inventario y clasificación definitiva de herramientas

| Herramienta | Propósito | Dependencias | Lectura/escritura BD | Clasificación |
|---|---|---|---|---|
| `Ibr.MailTest` | Correo de prueba vía Microsoft Graph | `src/Application`, `src/Infrastructure`, User Secrets | No | **Permanente** |
| `Ibr.ZohoDiscovery` | Descubrimiento de módulos/campos Zoho CRM | `src/Application`, `src/Infrastructure`, OAuth | No (API externa) | **Permanente / utilidad bajo demanda** |
| `Ibr.SqlReadOnlyCheck` | Verificaciones SQL read-only | `Microsoft.Data.SqlClient` | Solo lectura | **Permanente** |
| `Ibr.VacationFractionationSimulation` | Simulación de fraccionamiento | Ledger V2/fraccionamiento, BD, archivos | Lectura + salida a archivos | **Utilidad bajo demanda** |
| `Ibr.VacationFractionationAdoption` | Adopción de fraccionamiento | Ledger V2/fraccionamiento, BD | Simulación; escritura con `--apply` | **Utilidad bajo demanda** |
| `Ibr.VacationRegularization` | Regularización controlada Ledger V2 | Ledger V2, BD | Escritura con `--apply --confirm APPLY` | **Pendiente de validación** |
| `Ibr.OpeningSimulation` | Dry-run/promoción de apertura histórica | `db/db_queries`, BD/staging | Lectura; escritura con parámetros | **Histórico reproducible** |
| `Ibr.HistoricalIncorporationRunner` | Incorporación histórica | XLSM de reconstrucción, `db/db_queries`, BD | Lectura/escritura con `--mode apply` | **Histórico reproducible** |
| `Ibr.Reproject` | Reproyección focalizada | Ledger V2, BD | Escritura con guard | **Histórico reproducible** |
| `Ibr.RealDataDryRun` | Solo `bin/obj` generados | — | — | **Retirado (sin código fuente)** |
| `reorganizar.ps1` | Reorganización puntual del repo | — | No | **Obsoleto confirmado** |
| `reparar-encoding.ps1` | Reparación de mojibake | — | No | **Utilidad mantenida** |
| `sqldiag-1433.ps1` | Diagnóstico de bloqueo SQL pre-login | — | No ejecuta SQL de negocio | **Utilidad bajo demanda** |

No se asumió obsolescencia por ausencia en la solución: la decisión se basó en propósito, dependencia
con funcionalidades vigentes y evidencia de campaña concluida.

---

## 2. Herramientas mantenidas, archivadas y retiradas

**Mantenidas en `tools/`**

- `Ibr.MailTest`, `Ibr.ZohoDiscovery`, `Ibr.SqlReadOnlyCheck`.
- `Ibr.VacationFractionationSimulation`, `Ibr.VacationFractionationAdoption`, `Ibr.VacationRegularization`
  (se conservan por posible reutilización y por dependencia con Ledger V2/fraccionamiento; no se movieron
  para no interferir con MPAV).

**Archivadas en `tools/historico/`**

- `Ibr.OpeningSimulation`, `Ibr.HistoricalIncorporationRunner`, `Ibr.Reproject`.
- `reorganizar.ps1`.

**Retirada**

- `Ibr.RealDataDryRun/`: contenía exclusivamente 131 archivos generados (`bin/obj`), sin código fuente ni
  configuración única. Se eliminaron los generados y el directorio vacío.

**Utilidades sueltas**

- `reparar-encoding.ps1`: mantenida en `tools/`.
- `sqldiag-1433.ps1`: utilidad bajo demanda en `tools/`; no se ejecutó.

---

## 3. Proyectos incorporados a la solución

Se agregó a `Ibr.Management.slnx`:

- `tools/Ibr.SqlReadOnlyCheck/Ibr.SqlReadOnlyCheck.csproj`

Los proyectos históricos **no** se agregaron a la solución (se compilan individualmente).

---

## 4. Resultados de compilación focalizada

| Proyecto | Resultado |
|---|---|
| `tools/Ibr.SqlReadOnlyCheck` | Correcta — 0 advertencias, 0 errores |
| `tools/Ibr.MailTest` | Correcta — 0 advertencias, 0 errores |
| `tools/Ibr.ZohoDiscovery` | Correcta — 0 advertencias, 0 errores |
| `tools/historico/Ibr.OpeningSimulation` | Correcta — 0 advertencias, 0 errores |
| `tools/historico/Ibr.HistoricalIncorporationRunner` | Correcta — 0 advertencias, 0 errores |
| `tools/historico/Ibr.Reproject` | Correcta — 0 advertencias, 0 errores |

Las herramientas históricas requirieron restauración tras el cambio de ruta; con ello se validaron las
referencias relativas actualizadas (`..\..\..\src\...`). No se ejecutó ningún programa.

---

## 5. Clasificación individual de consultas SQL

`db/queries/` quedó con **5** consultas de solo lectura/diagnóstico; **17** se movieron a
`db/operaciones/` (3 activas) y `db/operaciones/historico/` (14).

| # | Archivo | Comportamiento | Destino |
|---:|---|---|---|
| 1 | `auditoria_3_tablas.sql` | Solo lectura | `db/queries/` |
| 2 | `ledger-vacacional/01_verificacion_esquema_readonly.sql` | Solo lectura | `db/queries/` |
| 3 | `ledger-vacacional/02_verificacion_temp_readonly.sql` | Solo lectura | `db/queries/` |
| 4 | `ledger-vacacional/03_regularizacion_identidad_diagnostico.sql` | Diagnóstico (temporales) | `db/queries/` |
| 5 | `ledger-vacacional/05_precision_decimal_verificacion_pre_post.sql` | Diagnóstico (temporales) | `db/queries/` |
| 6 | `ceses_backfill_expediente_clave.sql` | Backfill opcional | `db/operaciones/` |
| 7 | `crear_ledger_ingresos_activos.sql` | Backfill/reconstrucción idempotente | `db/operaciones/` |
| 8 | `limpieza_snapshots_indicadores_diciembre_2026.sql` | Limpieza acotada (destructiva) | `db/operaciones/` |
| 9 | `ajuste_6935_acumuladas.sql` | Corrección de datos | `db/operaciones/historico/` |
| 10 | `correccion_comp_acum_piloto.sql` | Corrección / piloto | `db/operaciones/historico/` |
| 11 | `correccion_ledger_compensaciones_vencidas.sql` | Corrección de datos | `db/operaciones/historico/` |
| 12 | `eliminar_movimientos_truncas.sql` | Operación destructiva | `db/operaciones/historico/` |
| 13 | `mapeo_12_solicitudes.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 14 | `mapeo_6903_matriz.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 15 | `mapeo_adelantadas_3_tablas.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 16 | `mapeo_muestra_4_empleados.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 17 | `piloto_compensaciones_acumuladas.sql` | Reconstrucción / piloto | `db/operaciones/historico/` |
| 18 | `rebuild_movimientos_6903_6881.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 19 | `rebuild_movimientos_6935.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 20 | `remapeo_6881.sql` | Reconstrucción histórica | `db/operaciones/historico/` |
| 21 | `repoblar_movimientos_ledger.sql` | Reconstrucción / backfill | `db/operaciones/historico/` |
| 22 | `ledger-vacacional/04_restaurar_ledgerfinal_historico.sql` | Restauración histórica (escritura) | `db/operaciones/historico/` |

> Se preservó el contenido SQL byte a byte (17/17 hashes idénticos antes/después).
> No se ejecutó ningún script. `db/queries/` no contiene escrituras a tablas permanentes; solo
> temporales en los diagnósticos.

---

## 6. Archivos reorganizados

**Herramientas**

- `tools/Ibr.OpeningSimulation/` → `tools/historico/Ibr.OpeningSimulation/`
- `tools/Ibr.HistoricalIncorporationRunner/` → `tools/historico/Ibr.HistoricalIncorporationRunner/`
- `tools/Ibr.Reproject/` → `tools/historico/Ibr.Reproject/`
- `tools/reorganizar.ps1` → `tools/historico/reorganizar.ps1`
- `tools/Ibr.RealDataDryRun/` → eliminado (solo generados)

**Consultas SQL**

- 17 archivos movidos a `db/operaciones/` y `db/operaciones/historico/` según §5.
- 5 archivos permanecen en `db/queries/`.

**Documentación**

- Nuevos: `tools/README.md`, `tools/historico/README.md`, `db/queries/README.md`, `db/operaciones/README.md`.
- Actualizados: `docs/README.md`, `db/LEEME.md`, `Ibr.Management.slnx`, `docs/estandares/estructura.md`
  y referencias a scripts movidos en documentos activos.

---

## 7. Referencias actualizadas

- 11 documentos actualizaron rutas a SQL movidos (`ceses_backfill`, `limpieza_snapshots`, destructivos).
- `tools/reorganizar.ps1` → `tools/historico/reorganizar.ps1` en documentación activa.
- `docs/README.md` incorpora la sección de herramientas y SQL operativo.
- `db/LEEME.md` distingue `queries/` (lectura) de `operaciones/` (no migraciones).
- Las auditorías históricas conservan sus rutas originales como evidencia; no se reescribieron hallazgos.

---

## 8. Métricas antes/después

| Métrica | Antes | Después |
|---|---:|---:|
| Proyectos de herramientas en `tools/` | 10 | 6 en raíz + 3 históricos = 9 |
| Scripts sueltos en `tools/` | 3 | 2 mantenidos + 1 histórico |
| Proyectos de `tools/` en la solución | 2 | 3 |
| Consultas en `db/queries/` | 22 | 5 |
| Consultas en `db/operaciones/` | 0 | 17 (3 activas + 14 históricas) |
| Migraciones modificadas | 0 | 0 |
| Enlaces documentales rotos | — | 0 |
| Hashes SQL alterados | 0 | 0 |

---

## 9. Bloqueos pendientes

1. **`Ibr.VacationFractionationSimulation`, `Ibr.VacationFractionationAdoption` y
   `Ibr.VacationRegularization`** se mantienen en `tools/` (no en `historico/`) por posible reutilización
   y dependencia con Ledger V2/fraccionamiento. Requieren validación funcional para decidir su archivo.
2. Los proyectos históricos **no** están en la solución; se compilan individualmente.
3. `sqldiag-1433.ps1` y `reparar-encoding.ps1` se mantienen como utilidades; no se ejecutaron.
4. Las auditorías históricas conservan rutas previas a esta fase; los documentos activos ya apuntan a
   las nuevas ubicaciones.
5. El estado real de aplicación de migraciones por entorno sigue sin verificarse.
6. No se tocó MPAV ni Ledger V2; los cambios del usuario en `src/` y `tests/` permanecen intactos.
