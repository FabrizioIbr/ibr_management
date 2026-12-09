# 06 · Riesgos técnicos

Cada riesgo lleva **evidencia**, **impacto**, **probabilidad**, **detección** y **mitigación**. La
probabilidad se refiere a que ocurra un incidente *si no se hace nada*.

Escala: 🔴 alto · 🟠 medio · 🟢 bajo.

<a id="r1"></a><a id="r2"></a><a id="r3"></a><a id="r4"></a><a id="r5"></a><a id="r6"></a><a id="r7"></a><a id="r8"></a><a id="r9"></a><a id="r10"></a><a id="r11"></a><a id="r12"></a>

| ID | Riesgo | Impacto | Prob. | Prioridad |
|---|---|---|---|---|
| R1 | 7 entidades EF apuntan a tablas eliminadas | 🔴 | 🟠 | **P1** |
| R2 | El script 40 es hoy peligroso y está supersedido | 🔴 | 🟠 | **P1** |
| R3 | `Planificacion_Conciliacion_Log` depende de un script «no ejecutar» | 🟠 | 🟠 | **P2** |
| R4 | Vista `vw_Solicitudes_Vacaciones_Limpio` sin versionar | 🔴 | 🟢 | **P1** |
| R5 | La cadena 01→74 no es reproducible en una BD limpia | 🟠 | 🔴 | **P2** |
| R6 | `Positions`: existencia contradictoria y API que depende de ella | 🟠 | 🟠 | **P2** |
| R7 | ~25 CHECK viven solo en SQL Server; los tests corren en SQLite | 🟠 | 🟠 | **P2** |
| R8 | `EmpleadoPeriodos.EmployeeID` sin FK | 🟠 | 🟢 | **P3** |
| R9 | Scripts destructivos versionados sin salvaguarda de ejecución | 🔴 | 🟢 | **P1** |
| R10 | `Empleados.MotivoCese` asumida por una consulta, no creada por ninguna migración | 🟢 | 🟠 | **P3** |
| R11 | No existe baseline: el esquema de referencia es la suma de scripts manuales | 🟠 | 🔴 | **P1** |
| R12 | `PropertyAccess` no definido en el repositorio (hallazgo colateral) | 🟠 | 🟠 | **P3** |

---

## R1 · Entidades EF sobre tablas eliminadas

**Evidencia**
- `IbrDbContext.cs:11,23,24,25,31,34` declara `AuditDiscrepancies`, `VacationMasterSnapshots`,
  `VacationMasterStates`, `VacationPeriods`, `VacationMovementAudits`, `VacationClosures`.
- El script `19:34-44` borra `Vacaciones_MasterState`, `Vacaciones_MasterSnapshot`,
  `Auditoria_Discrepancias` y `Vacaciones_Periodos`.
- El código lo confirma: `VacationAdminService.cs:128` («ya no existen»), `VacationMasterCutoff.cs:6`
  («fueron eliminadas»), `VacationAdminService.cs:311` («fue eliminada»).
- Ninguna de esas 5 entidades tiene una sola consulta en `src/` (0 referencias, ver [matriz](04-matriz-codigo-tablas.md)).

**Impacto:** hoy **ninguno en ejecución** (nadie las consulta). El riesgo es Future: cualquier consulta
nueva, un `Include` desde `Empleados`, un catálogo de Maestros o un `dotnet ef dbcontext script`
producirá `Invalid object name 'dbo.Vacaciones_Periodos'`. Además, un futuro `EnsureCreated`/migración
EF generaría una tabla que el equipo considera retirada.

**Mitigación (sin tocar la BD):**
1. Marcar las 6 entidades como `[Obsolete]` y retirar los `DbSet` en una rama aparte, con build + tests.
2. Mientras se decida, **no** añadir navegaciones hacia ellas.
3. Verificar en la BD que las 4 tablas no existen: [`verificacion/02`](verificacion/02_existencia_objetos.sql).

**Detección:** `grep -n "Vacaciones_Periodos" src/` debe dar 0 en código ejecutable.

---

## R2 · El script 40 está supersedido y es peligroso

**Evidencia:** `40_..._drop_tablas_simplificacion.sql:21-48` elimina 8 tablas. Pero el código
**volvió a adoptar** al menos cuatro:
- `Vacaciones_ReporteExcel` → importación de Base Maestra (`ReporteExcelImportService.cs:103`) y
  consolidación C4 (`VacationLedgerConsolidatorService.cs:32,143`), con UI `BaseMaestra.razor`.
- `Vacaciones_AsignacionBorrador` → borradores de asignación (`VacationDraftService.cs:146-182`).
- `Vacaciones_Movimientos_Auditoria` y `Vacaciones_Cierres` → siguen mapeadas.

Si el script 40 se hubiera aplicado, importar el Excel o usar borradores fallaría con error de objeto
inexistente. **Conclusión: el 40 no se aplicó** (ver [R5](#r5--la-cadena-0174-no-es-reproducible-en-una-bd-limpia)).

**Impacto:** un operador que «termine de aplicar las migraciones pendientes» ejecuta el 40 y **rompe la
Capa 1 y los borradores de producción**, borrando además 4,271 filas de `Vacaciones_ReporteExcel`
(el propio script lo advierte en la línea 5 y **no** crea respaldo).

**Mitigación:**
1. Renombrar el archivo a `40_..._OBSOLETO_NO_APLICAR.sql` **o** añadir en la cabecera un `THROW`
   incondicional que lo bloquee. (Cambio de archivo, no de BD; requiere aprobación del dueño.)
2. Añadir el 40 a la lista de scripts prohibidos del runbook.
3. Registrar en `db/migrations/LEEME.md` que 40 quedó supersedido por 36/37/38.

---

## R3 · `Planificacion_Conciliacion_Log` depende de un script «no ejecutar»

**Evidencia:** `VacationConciliationService.cs:58,195` lee y escribe
`db.PlanificacionConciliacionLogs`; el script `66_..._planificacion_conciliacion.sql:11` dice
**«NO ejecutar hasta confirmación»**. No hay `try/catch` ni comprobación de existencia.

**Impacto:** si el 66 no se aplicó, **conciliar un plan lanza una excepción** y la pantalla
`ConciliacionPlanificacionTab` falla.

**Mitigación:** verificar existencia con [`verificacion/02`](verificacion/02_existencia_objetos.sql) §5.
Si falta, aplicar el 66 con aprobación (es aditivo e idempotente) **o** degradar el servicio.

---

## R4 · La vista no está versionada

**Evidencia:** `VacationLedgerConsolidatorService.cs:671-676` consulta
`dbo.vw_Solicitudes_Vacaciones_Limpio`. **Ningún** script de `db/` la crea (0 coincidencias de
`CREATE VIEW` en todo `db/`), y `db/LEEME.md:50` la menciona solo como objeto a incluir en el baseline.

**Impacto:** 🔴 silencioso. Si la vista desaparece o cambia de columnas, la consolidación C4 calcula el
consumo API como **cero** y los saldos quedan inflados **sin error visible**. Un `SELECT` que devuelve
vacío no falla.

**Mitigación:**
1. Extraer su definición (`sp_helptext` / `OBJECT_DEFINITION`) y versionarla en `db/baseline/`.
2. Añadir una comprobación de existencia al inicio de la consolidación que falle ruidosamente.
3. Documentar al dueño de la vista.

---

## R5 · La cadena 01→74 no es reproducible en una BD limpia

**Evidencia (defectos de orden, no de esquema):**

| Defecto | Detalle |
|---|---|
| 11 antes de 13 | `11:6-20` altera `Convenios_Acumulacion`/`Acuerdos_Compra`, que **crea** `13:19-52`. En una BD limpia, 11 falla con «Invalid object name» |
| 22 antes de 23 | `22:141,154-165` inserta en `Planificacion_Vacaciones.DesgloseBolsas`, columna que **añade** `23:19-20` |
| 19 sin escudo | `19:25-28` exige `Vacaciones_Periodos_Bak_20261114`, creada solo por `15:52-53` desde una tabla que **crea un DBA**. En BD limpia, 19 siempre aborta |
| 18/19 divergentes | `18:24-48` y `19:153-174` definen `Vacaciones_LedgerFinal` con **formas incompatibles** (variante A vs B). La B nunca se aplica por el `IF OBJECT_ID IS NULL` |
| 40 posterior a la re-adopción | ver [R2](#r2--el-script-40-está-supersedido-y-es-peligroso) |

**Impacto:** imposible reconstruir el esquema desde cero; cada entorno es un precipitado distinto de
scripts aplicados a mano.

**Mitigación:** generar el **baseline desde la BD real** (procedimiento ya descrito en
`db/LEEME.md:41-88`), marcarlo como fuente de verdad y archivar 01–74 como historia. **No** corregir la
numeración retroactivamente: los scripts ya se aplicaron en producción.

---

## R6 · `Positions`: existencia contradictoria

**Evidencia:** `MaestrosCatalogRegistry.cs:145` afirma «la instalación actual **no tiene** la tabla
Positions», pero `Users.PositionID` tiene FK `FK_Users_Positions` (`UserConfiguration.cs:21-23`) y
`UserService.cs:22` proyecta `user.Position.PositionName` → `GET /api/users` hace `JOIN Positions`.

**Impacto:** si la tabla no existe, **`/api/users` devuelve error 500**; si existe, el catálogo
`posiciones` es usable aunque esté «no publicado».

**Mitigación:** [`verificacion/02`](verificacion/02_existencia_objetos.sql) §3 zanja la duda. No se
propone tocar el mapeo hasta saberlo.

---

## R7 · CHECK constraints solo en SQL Server

**Evidencia:** EF declara **4** CHECK (`CK_IntegrationConnections_AuthType`, `CK_IntegrationRuns_Trigger`,
`CK_IntegrationRuns_Status`, `CK_SyncBukLog_Status`). El servidor tiene **~25 más** definidos en
migraciones (`CK_Mov_*` ×9, `CK_Asig_*` ×2, `CK_Ledger_*`, `CK_Indicadores_*`, `CK_Vacaciones_Alertas_*`,
`CK_Log_Impersonation_*`, `CK_Solicitudes_EstadoMapeo`, `CK_Usuarios_AuthenticationSource`, entre otros).

**Impacto:** la suite (`dotnet test`) corre sobre SQLite generado **desde el modelo EF**; valida un
esquema **más laxo** que producción. Un test verde puede corresponder a un `INSERT` que en SQL Server
falla con error 547. Ejemplos concretos: `Compensacion` con bolsa distinta de `Legales`; `Dias = 0`;
`Goce` con `Dias > 0`; `Estado='Anulado'` sin `AnuladoPor`.

**Mitigación:** no se propone mover las CHECK al modelo EF (cambiaría el esquema de pruebas y de
desarrollo). Se recomienda (a) un test de contrato que compare `sys.check_constraints` con una lista
esperada en CI contra una BD de integración, y (b) mantener la validación equivalente en los servicios.

---

## R8 · `EmpleadoPeriodos.EmployeeID` sin FK

**Evidencia:** `EmployeePeriodConfiguration.cs` no declara FK; la migración `30:7-15` tampoco. En
cambio `Vacaciones_Cierres.EmpleadoPeriodoID` **sí** tiene `FK_Cierre_EmpleadoPeriodo` (`36:274-279`).
La cadena queda medio aplicada.

**Impacto:** pueden existir periodos huérfanos (empleado borrado por el script 55 o por el sync) que el
motor FIFO usa para calcular saldos. El script `55` precisamente **excluye** a los empleados con
`EmpleadoPeriodos`, lo que evidencia que el equipo ya lo consideró.

**Mitigación:** consulta de huérfanos en [`verificacion/04`](verificacion/04_integridad_referencial.sql).
Añadir la FK requiere validar primero que no hay huérfanos y **aprobación de esquema**.

---

## R9 · Scripts destructivos versionados

**Evidencia:**

| Script | Acción destructiva |
|---|---|
| `18_...c4_ledger_final_espejo.sql:20-22` | `DROP TABLE Vacaciones_LedgerFinal` con `THROW` si tiene filas |
| `19_...reset_4capas_schema.sql:34-44` | `DROP` de 4 tablas |
| `23_...planificacion_desglose_bolsas.sql:28` | **`DELETE FROM Planificacion_Vacaciones WHERE DesgloseBolsas IS NULL`** — borra todos los planes previos |
| `40_...drop_tablas_simplificacion.sql:21-48` | `DROP` de 8 tablas (incluye 4,271 filas de C1) |
| `44_...drop_solicitudes_tipo.sql` | `DROP COLUMN` |
| `55_...limpiar_empleados_historicos.sql` | **`DELETE` masivo de `Empleados`** con lista blanca de 337 DNI y guarda `DB_NAME()='ibr_management'` |
| `db/operaciones/historico/eliminar_movimientos_truncas.sql` | `DELETE` incondicional de movimientos `Truncas` |
| `db/operaciones/historico/correccion_comp_acum_piloto.sql`, `mapeo_*.sql`, `rebuild_*.sql` | `DELETE` físicos de movimientos |

**Impacto:** un `for` ingenuo sobre `db/migrations/*.sql` destruye datos de producción. El 55 es
especialmente grave: su `#Keep` está **hardcodeado** y cualquier empleado nuevo no listado queda fuera
del respaldo lógico.

**Mitigación:** (a) los scripts destructivos ya están aplicados o son obsoletos: **no volver a
ejecutarlos**; (b) mover `db/queries/` fuera del árbol de migraciones para que ningún runner lo
confunda; (c) documentar la lista roja en el runbook.

---

## R10 · `Empleados.MotivoCese` asumida por una consulta

**Evidencia:** `db/operaciones/ceses_backfill_expediente_clave.sql:58` lee `e.MotivoCese` desde
`dbo.Empleados`. Ninguna migración añade esa columna a `Empleados`: el 70 la añade a `CesadoProceso` y a
`EmpleadoPeriodos`. En el modelo EF **sí** existe (`EmployeeConfiguration.cs:34`), así que o la creó un
DBA o la asunción es incorrecta.

**Impacto:** 🟢 bajo (script ad-hoc, no productivo). Si la columna no existiera, el script falla al
ejecutarse — no hay daño silencioso.

**Mitigación:** confirmar con [`verificacion/05`](verificacion/05_columnas_y_deriva.sql) y registrar la
columna como «creada fuera de la cadena» si existe.

---

## R11 · No existe baseline

**Evidencia:** `db/baseline/` sólo tiene `.gitkeep`; `db/archive/` también. `db/LEEME.md:26` afirma que
el baseline es «posterior a 52» y que los scripts incluidos en él no se re-ejecutan. **Ese archivo no
está en el repositorio.**

**Impacto:** 🔴 estructural. No hay fuente de verdad del esquema; cada conclusión de esta auditoría sobre
«qué existe» depende de inferencia. Es la causa raíz de R1, R5 y R6.

**Mitigación:** es la **Fase 0** del [plan de limpieza](10-plan-limpieza-progresivo.md#fase-0--verificación-y-baseline-sin-cambios).
Generar `00_baseline.sql` schema-only desde la BD real, versionarlo y declararlo fuente de verdad.

---

## R12 · Hallazgo colateral: `PropertyAccess` no existe

**Evidencia:** `CatalogGrid.razor:30,54` usa `PropertyAccess.GetDynamicPropertyExpression(...)`. Un
grep en todo el repositorio devuelve **solo esas dos apariciones**: no hay clase `PropertyAccess`.

**Impacto:** ajeno al esquema, pero indica que el árbol puede no compilar en su estado actual
(`dotnet build` es la comprobación). No se afirma que el build esté roto: no se pudo ejecutar el
ejecutor de comandos en este entorno.

**Mitigación:** quien compile primero debe confirmarlo; si efectivamente falta, restaurar la clase antes
de cualquier trabajo de esquema. **No** se modifica código productivo en esta auditoría.

---

## Riesgos aceptados (documentados, sin acción propuesta)

| Riesgo | Por qué se acepta |
|---|---|
| `Portals.RoleID` es `nvarchar(450)` guardando un `int` | Cambiarlo exige migrar datos y tocar el mapeo; el coste supera el beneficio. Ya está contenido con `HasConversion<string>()` |
| Dos modelos de identidad (`Users` vs `Usuarios`) | `Users` sigue alimentando el catálogo; retirarlo es un proyecto, no una limpieza |
| Dos modelos de saldo (D5 vs D6) | Ver [C1](07-consolidacion.md#c1): la convergencia es de producto, no de base de datos |
| `DeletedAt` sin query filter en `Portals`/`Users` | Comportamiento actual conocido; añadir el filtro cambiaría el universo de datos visible (decisión funcional) |
