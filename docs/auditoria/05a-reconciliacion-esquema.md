# Fase 5A — Auditoría y reconciliación del esquema de base de datos

> **Estado:** diagnóstico. No se ejecutó DDL ni DML. Solo se consultaron **catálogos de sistema**
> (`sys.*`) en una instancia SQL local autorizada. No se consultaron datos operativos ni personales.
> No se generó el baseline. No se modificó `src/`, pruebas, migraciones, MPAV ni Ledger V2.
> No se hizo commit ni push.
>
> **Fecha:** 2026-12-09

---

## 1. Resumen ejecutivo

**Hechos verificados**

- Existen **92 migraciones** SQL manuales (`db/migrations/01…92`). `db/migrations/LEEME.md` documenta
  81: **no lista 79 ni 83–92**.
- El SQL Server local está disponible y expone la base `ibr_management`:
  - **58 tablas**, **1 vista**, **0 procedimientos**, **0 funciones**, **0 triggers**, **0 secuencias**.
  - **58 PK**, **4 unique constraints**, **78 FK**, **174 índices**, **49 CHECK**, **0 columnas calculadas**,
    **47 columnas identity**.
  - Compatibilidad **170**, collation `Modern_Spanish_CI_AS`, recovery `FULL`.
- Azure SQL **no está disponible**: no hay cadena de conexión ni autorización en el entorno. Se registra
  como bloqueo; no se solicitó ni usó credencial alguna.
- Entity Framework declara **69 `DbSet`**, **67 `ToTable`**, más tablas puente (`Cargos_Areas`,
  `UserPortals`, `UserRoles`) y entidades por convención (`Users`, `Positions`).
- **El esquema local está por detrás de las migraciones recientes.** Faltan **18 tablas** y **60 columnas**
  que las migraciones 79–91 crean/añaden. La precisión decimal local sigue en `decimal(10,2)` donde la
  migración 90 exige `decimal(12,4)`.
- **23 tablas mapeadas por EF no existen en local**; **12 tablas locales no están mapeadas por EF**.
- **15 tablas núcleo y 1 vista no son creadas por ninguna migración** (preexistentes). Por tanto, un
  baseline **no puede generarse solo desde `db/migrations/`**.

**Inferencias**

- El entorno local refleja un estado histórico (aproximadamente hasta las migraciones 78–82) y **no es
  una fuente válida por sí solo** para el baseline de Ledger V2, fraccionamiento, consolidación ni flujos
  de integración.
- Las migraciones que solo transforman datos **no son verificables por metadatos**; su estado queda
  indeterminado.
- El baseline requiere una fuente autorizada con **todas** las migraciones aplicadas o un entorno
  desechable donde aplicarlas (Fase 5B).

**Conclusión:** la generación del baseline queda **bloqueada** hasta decidir la fuente de verdad del
esquema. No se generó ningún script en `db/baseline/`.

---

## 2. Inventario de las 92 migraciones

- 60 migraciones son predominantemente de **esquema**; 17 combinan **esquema + datos**; 11 son solo
  **datos/transformaciones**; 1 está **retirada** (40); 3 son solo índices/restricciones o cambios de tipo.
- **Retirada:** `40` (aborta con `THROW 51140`; ver `db/migrations/RETIRADOS.md`).
- **Marcadas “NO EJECUTAR” en LEEME:** 70–74, 76, 77, 80, 81, 82 (algunas con efectos presentes en local,
  lo que no confirma su ejecución formal).
- **No documentadas en LEEME:** 79, 83–92.
- **Datos/transformaciones** (no reproducibles en una base nueva): 08, 12, 15, 21, 22, 39, 50, 54, 55,
  60, 68, 69, 78, 79 (update), 80 (updates), 81 (updates), 87 (archivo), 92.
- **Destructivas de esquema:** 18, 19, 40 (retirada), 44, 87.
- **Dependencia de la base preexistente:** las migraciones asumen tablas núcleo que no crean (ver §7).

El detalle de las 92 (tipo, estado LEEME y aporte a una base nueva) está en el **Anexo A**.

---

## 3. Inventario del esquema por entorno

| Entorno | Estado | Evidencia |
|---|---|---|
| SQL Server local | **Disponible y consultado** | `127.0.0.1,1433`, autenticación integrada |
| Azure SQL | **No disponible / no autorizado** | Sin cadena de conexión ni credenciales; no se solicitó acceso |
| `ibr_management_test`, `ibr_vacation_test_source` | Existen en local; **no analizadas** | Fuera del alcance de esta fase |

### 3.1 Métricas del esquema local (`ibr_management`)

| Objeto | Cantidad |
|---|---:|
| Esquemas | 1 (`dbo`) |
| Tablas | 58 |
| Vistas | 1 (`dbo.vw_Solicitudes_Vacaciones_Limpio`) |
| Columnas | 835 |
| PK | 58 |
| Unique constraints | 4 |
| Foreign keys | 78 |
| Índices (incluye PK/UQ) | 174 |
| CHECK constraints | 49 |
| Columnas calculadas | 0 |
| Columnas identity | 47 |
| Procedimientos / funciones / triggers / secuencias | 0 / 0 / 0 / 0 |

La lista completa de tablas locales está en el **Anexo B**.

---

## 4. Comparación SQL local, Azure SQL y Entity Framework

Azure no aporta datos (bloqueo). La comparación efectiva es **Local vs EF vs migraciones**.

### 4.1 Cobertura del modelo EF

- 69 `DbSet`; 67 `ToTable`; puentes `Cargos_Areas`, `UserPortals`, `UserRoles`; convenciones `Users`,
  `Positions`.
- El modelo EF **incluye** tablas de Ledger V2, fraccionamiento, consolidación, flujos de integración e
  indicadores que **no existen en local**.

### 4.2 Tablas mapeadas por EF que no existen en local (23)

- **Nuevas/activas no reflejadas en local:** `Indicadores_PoliticaVencidos`,
  `IntegrationFlows`, `IntegrationFlowSteps`, `IntegrationFlowRuns`, `IntegrationFlowRunSteps`,
  `IntegrationSchedulerHeartbeat`, `Remuneraciones_Historico_Auditoria`, `Vacaciones_Conciliacion`,
  `Vacaciones_Consolidacion_Evidencia`, `Vacaciones_Consolidacion_Seguimiento`,
  `Vacaciones_Fraccionamiento_Atribucion`, `Vacaciones_Fraccionamiento_Politica`.
- **Legado/simplificación (EF conserva mapeo a tablas retiradas):** `Auditoria_Discrepancias`,
  `Vacaciones_AsignacionBorrador`, `Vacaciones_Cierres`, `Vacaciones_MasterSnapshot`,
  `Vacaciones_MasterState`, `Vacaciones_Movimientos_Auditoria`, `Vacaciones_Periodos`,
  `Vacaciones_ReporteExcel`.
- **Identidad legacy:** `Users`, `Positions`, `UserRoles` (local usa `Usuarios`, `Usuarios_Roles`).

### 4.3 Tablas locales no mapeadas por EF (12)

- **Staging/temporales:** `Remapeo_Lotes`, `Solicitud_Asignaciones_Temp`, `Vacaciones_Movimientos_Temp`,
  `Vacaciones_LedgerFinal_Temp`, `Convenios_Acumulacion_Temp`, `Acuerdos_Compra_Temp`.
- **Catálogos de acceso dinámico (MaestrosCatalogRegistry):** `Portals`, `Roles`, `Permissions`.
- **Notificaciones:** `Notificaciones_Log`, `Portal_Notificaciones`.
- **Identidad legacy:** `Usuarios_Roles`.

La ausencia de entidad EF **no implica obsolescencia**: varios son usados por SQL crudo, catálogos
dinámicos o herramientas históricas.

### 4.4 Objetos usados por SQL directo

- `dbo.vw_Solicitudes_Vacaciones_Limpio` (consolidación C4).
- `dbo.Vacaciones_Fraccionamiento_Politica` y `Vacaciones_Fraccionamiento_Atribucion` (bloqueos de
  concurrencia de fraccionamiento).
- `dbo.Indicadores_PoliticaVencidos` (bloqueos/consultas de fraccionamiento).
- `dbo.Vacaciones_Apertura_Reemplazos` y tablas `*_Temp` de apertura (promoción de apertura V2).
- `dbo.Remapeo_Lotes` y `*_Temp` (promoción/remapeo).

> Estos objetos deben estar en el baseline aunque no tengan `DbSet` o los cree una migración.

---

## 5. Matriz de diferencias (agrupada)

| Objeto / grupo | Local | EF | Impacto | Origen probable | Fuente de verdad propuesta | Acción recomendada | Riesgo | ¿Aprobación? |
|---|---|---|---|---|---|---|---|---|
| Ledger V2: columnas/tablas 83–88 | Faltan 60 columnas y tablas de archivo | Presente | **Alto** | Local desactualizado | Esquema con migraciones 83–88 aplicadas | Validar en entorno autorizado; no usar local | Funcionalidad V2 fallaría | Sí |
| Fraccionamiento 89 | Tablas ausentes | Presente | **Alto** | Local desactualizado; MPAV activo | Migración 89 + esquema vivo | No tocar MPAV; baseline desde fuente actualizada | Rompe fraccionamiento | Sí |
| Consolidación 91 | Tablas ausentes | Presente | Alto | Local desactualizado | Migración 91 | Incluir en baseline tras validación | Seguimiento/evidencia sin soporte | Sí |
| Flujos de integración 86 + heartbeat 80 | Tablas/columnas ausentes | Presente | Medio | Local desactualizado | Migraciones 80/86 | Incluir en baseline | Automatizaciones incompletas | Sí |
| Indicadores política 79 | Tabla/columnas ausentes | Presente | Medio | Local desactualizado | Migración 79 | Incluir en baseline | Cálculo de vencidos distinto | Sí |
| `Empleados.SaldosBukSyncAt` (82) | Ausente | Presente | Medio | Local desactualizado | Migración 82 | Incluir en baseline | Sync de saldos sin marca | Sí |
| `Vacaciones_Conciliacion` (19/33) | Ausente | Presente | Medio | Aplicación parcial/histórica de 19 | Esquema con 19+33 | Validar si sigue vigente | Conciliación no operativa | Sí |
| Precisión decimal (90) | `decimal(10,2)` | Configuración actual | **Alto** | Migración 90 no reflejada | Migración 90 | Revalidar en entorno autorizado | Diferencias de céntimos/cuatro decimales | Sí |
| Tablas retiradas aún mapeadas por EF | Ausentes | Presentes | Medio | Deuda EF tras 19/40 | Modelo EF depurado | Retirar mapeos en fase de código (fuera de alcance) | Consultas latentes fallidas | Sí |
| Identidad legacy (`Users`/`UserRoles`/`Positions`) | Ausentes; local usa `Usuarios`/`Usuarios_Roles` | Presentes | Medio | Herencia de identidad | Configuración EF/uso actual | Confirmar que no se consultan | Error 208 si se consultan | Sí |
| Tablas locales sin EF (temp/staging/catálogos/notificaciones) | Presentes | No mapeadas | Bajo/Medio | SQL crudo, catálogos dinámicos | Esquema vivo + código | Incluir en baseline según uso | Pérdida de soporte si se omiten | Sí |
| Vista `vw_Solicitudes_...` | Presente | No mapeada | Medio | Objeto preexistente | Esquema vivo | Incluir en baseline | Consolidación C4 falla | Sí |
| 15 tablas núcleo no creadas por migraciones | Presentes | Parcial | **Alto** | Base preexistente | Esquema vivo | Extraer DDL para baseline | Baseline incompleto | Sí |

---

## 6. Estado verificable de las migraciones

> Se distingue **efectos presentes** de **ejecución confirmada**. No existe tabla de historial de
> migraciones; por tanto ninguna aplicación queda “confirmada por registro”.

| Rango | Estado en local | Evidencia |
|---|---|---|
| 01–18 | Efectos de esquema presentes | Tablas/columnas existen |
| 19 | **Parcial** | Falta `Vacaciones_Conciliacion` |
| 20–32 | Efectos presentes | Tablas/columnas existen |
| 33 | **Parcial** | Falta `Vacaciones_Conciliacion.EvidenciaJSON` |
| 34–78 | Efectos presentes | Tablas/columnas existen; 40 retirada |
| 79–89 | **No reflejadas** | Faltan tablas y columnas listadas en Anexo C |
| 90 | **No reflejada** | Decimales locales `(10,2)` ≠ `(12,4)` |
| 91 | **No reflejada** | Faltan tablas de consolidación |
| 92 | **Indeterminada** | Solo actualiza datos |

- **Datos/transformaciones:** 08, 12, 15, 21, 22, 39, 50, 54, 55, 60, 68, 69, 78, 92 → no verificables
  por metadatos; quedan **indeterminadas**.
- **70–74, 76, 77:** los objetos/columnas están presentes en local, pero LEEME las marca “NO EJECUTAR”.
  Se registra **efectos presentes**, no ejecución confirmada.
- **40:** **Retirada**; no debe ejecutarse. Las tablas que eliminaría están ausentes en local.

El detalle de migraciones con artefactos faltantes está en el **Anexo C**.

---

## 7. Objetos históricos o pendientes de validación

1. **Tablas núcleo y vista no creadas por migraciones** (15 tablas + 1 vista): `Areas`, `Cargos`,
   `Cargos_Areas`, `Companies`, `Empleados`, `Permissions`, `Portals`, `PortalSections`, `Roles`,
   `Solicitudes_Vacaciones`, `UserPortals`, `Usuarios`, `Usuarios_Roles`, `Notificaciones_Log`,
   `Portal_Notificaciones` y `vw_Solicitudes_Vacaciones_Limpio`. Deben extraerse del esquema vivo para el
   baseline.
2. **Tablas EF legacy** que apuntan a tablas retiradas: riesgo latente, no error activo.
3. **Staging/temporales** usados por apertura/remapeo: no son obsoletos; decidir si entran en el baseline
   de desarrollo/pruebas.
4. **Objetos de notificaciones** (`Notificaciones_Log`, `Portal_Notificaciones`): sin EF; validar
   consumidores.
5. **MPAV**: sus tablas existen y están mapeadas; no se modifican en esta fase.

---

## 8. Datos de referencia imprescindibles

Propuesta de `01_datos_referencia.sql` (a autorizar y redactar en Fase 5B):

**Incluir (catálogos estables, idempotentes):**
- `Roles` base (`System_Admin`, `RRHH`, …) — confirmar contra código.
- `Companies` mínima (IBR) — sin datos personales.
- `Portals` con códigos estables (`control-vacaciones`, `remuneraciones`, `gestion-maestros`).
- `PortalSections` mínimas y rutas vigentes (sin la sección Base Maestra retirada por 78).
- `Permissions` solo si se usa como catálogo maestro.

**Excluir del baseline:**
- `Empleados`, `EmpleadoPeriodos`, `Usuarios`, `Usuarios_Roles`, `UserPortals`.
- `Solicitudes_Vacaciones`, `Planificacion_Vacaciones`, `Vacaciones_*` transaccionales y staging.
- `IntegrationConnections`, `IntegrationEndpoints` (URLs, cron y secretos dependen del entorno).
- `MPAV_Config` y cualquier configuración operativa específica (validar si hay defaults).
- `Log_Impersonation`, `IntegrationRuns`, `SyncBukLog`, `Notificaciones_*`, alertas.
- Cualquier fila exportada de producción.

> Los `INSERT` de migraciones (p. ej. 05, 07, 16, 53, 62, 80) mezclan navegación y configuración de
> integraciones; **no** deben copiarse ciegamente al baseline.

---

## 9. Estrategia de generación del baseline

No se genera todavía. Estrategia propuesta:

1. **Fuente de verdad:** obtener un esquema con **todas** las migraciones aplicadas:
   - Azure SQL autorizado (solo lectura, schema-only), o
   - base desechable de desarrollo creada en Fase 5B aplicando 01–92 en orden.
   - **No** usar `ibr_management` local actual (le faltan 79–91).
2. **Extracción schema-only** (sin datos) con SSMS *Generate Scripts* o `sqlpackage /Action:Extract`:
   tablas, columnas, tipos/precisión, nulabilidad, identity, defaults, PK, FK, unique, CHECK, índices,
   columnas calculadas, vistas y extended properties relevantes.
3. **Revisión de objetos:** incluir `vw_Solicitudes_Vacaciones_Limpio`, tablas núcleo preexistentes,
   tablas de staging/temporales necesarias y tablas de Ledger V2/fraccionamiento/consolidación.
4. **Excluir:** datos personales, históricos, movimientos reales, secretos, configuración de producción
   y transformaciones históricas.
5. **`01_datos_referencia.sql`:** solo si se aprueba; redactado a mano e idempotente, sin exportar
   producción.
6. **Manifiesto** (`db/baseline/MANIFIESTO.md` o similar): versión de origen, fecha, lista de objetos y
   hash SHA-256 del baseline.
7. **`db/baseline/README.md`:** orden de aprovisionamiento, requisitos y validación.
8. **Validación de equivalencia:** crear una base vacía, aplicar baseline (+ referencia), y comparar
   metadatos contra la fuente (tablas, columnas, tipos, nulabilidad, PK, FK, unique, índices, CHECK,
   vistas). Ejecutar después pruebas focalizadas de solo lectura.
9. **Numeración futura:** conservar **93+** para migraciones nuevas; no renumerar 01–92.
10. **Archivo:** mover 01–92 a `db/archive/` solo **después** de validar el baseline; conservar
    `RETIRADOS.md`.

---

## 10. Riesgos, limitaciones y decisiones pendientes

| ID | Riesgo / decisión | Impacto | Acción |
|---|---|---|---|
| R1 | Local no refleja 79–91 | Alto | No usarlo como fuente de baseline |
| R2 | Azure sin autorización | Alto | Solicitar acceso **solo lectura** o crear base desechable |
| R3 | EF mapea tablas ausentes | Medio | Depurar modelo EF en fase de código |
| R4 | 15 tablas núcleo sin DDL en repo | Alto | Extraerlas del esquema vivo |
| R5 | Precisión decimal divergente | Alto | Validar migración 90 en entorno autorizado |
| R6 | Transformaciones de datos no verificables | Medio | Documentar como indeterminadas |
| R7 | Sin tabla de historial de migraciones | Medio | Aceptar “efectos presentes” como evidencia máxima |
| R8 | MPAV en evolución | Medio | Congelar baseline tras integrar MPAV o excluir sus objetos con decisión explícita |
| R9 | Staging/temp en baseline | Medio | Decidir si se incluyen para dev/test |
| R10 | Datos de referencia de integraciones | Medio | No copiar configuraciones de producción |

**Decisiones que requieren aprobación:** fuente de verdad del esquema; acceso Azure read-only o base
desechable; inclusión de staging/temp; contenido de datos de referencia; momento respecto a MPAV;
numeración 93+.

---

## Anexo A — Inventario de las 92 migraciones

| # | Archivo | Tipo | Estado LEEME | Aporte a nueva base |
|---:|---|---|---|---|
| 1 | `01_2026-10-30_planificacion_vacaciones.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 2 | `02_2026-11-02_empleados_buk_sync.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 3 | `03_2026-11-02_integraciones.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 4 | `04_2026-11-02_integraciones_authtype.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 5 | `05_2026-11-03_vacaciones_definitions.sql` | Esquema + Datos | Historico: verificar en produccion | Si (DDL equivalente) |
| 6 | `06_2026-11-05_appusers_identidad_externa.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 7 | `07_2026-11-07_indicadores_snapshot.sql` | Esquema + Datos | Historico: verificar en produccion | Si (DDL equivalente) |
| 8 | `08_2026-11-08_backfill_planes_noviembre.sql` | Datos | Historico: verificar en produccion | No (solo datos/transformacion) |
| 9 | `09_2026-11-08_fifo_bolsas_tipo_solicitud.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 10 | `10_2026-11-11_entra_impersonacion.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 11 | `11_2026-11-13_convenios_documentos_buk.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 12 | `12_2026-11-13_cron_vacaciones_indicadores.sql` | Datos | Historico: verificar en produccion | No (solo datos/transformacion) |
| 13 | `13_2026-11-13_empleados_documento_y_convenios.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 14 | `14_2026-11-13_portals_indices.sql` | Sin objeto | Historico: verificar en produccion | No (solo datos/transformacion) |
| 15 | `15_2026-11-14_vacaciones_consolidar_gemelos_buk.sql` | Esquema + Datos + Destructiva | Historico: verificar en produccion | Si (DDL equivalente) |
| 16 | `16_2026-11-17_base_maestra_validacion.sql` | Esquema + Datos | Historico: verificar en produccion | Si (DDL equivalente) |
| 17 | `17_2026-11-18_base_maestra_inyeccion.sql` | Esquema | Historico: verificar en produccion | Si (DDL equivalente) |
| 18 | `18_2026-11-18_c4_ledger_final_espejo.sql` | Esquema + Destructiva | Historico: verificar en produccion | Si (DDL equivalente) |
| 19 | `19_2026-11-18_reset_4capas_schema.sql` | Esquema + Destructiva | Historico: verificar en produccion | Si (DDL equivalente) |
| 20 | `20_2026-11-19_empleados_indices_busqueda_camaleon.sql` | Sin objeto | Historico: verificar en produccion | No (solo datos/transformacion) |
| 21 | `21_2026-11-19_ledger_final_recalculo_saldo.sql` | Datos | Historico: verificar en produccion | No (solo datos/transformacion) |
| 22 | `22_2026-11-20_backfill_planes_bolsas_fifo.sql` | Datos | Historico: verificar en produccion | No (solo datos/transformacion) |
| 23 | `23_2026-11-20_planificacion_desglose_bolsas.sql` | Esquema + Datos | Historico: verificar en produccion | Si (DDL equivalente) |
| 24 | `24_2026-11-22_bloque1_empleados_usuarios.sql` | Esquema + Datos | Requerido si no se aplico | Si (DDL equivalente) |
| 25 | `25_2026-11-22_bloque2_sync.sql` | Esquema | Requerido si no se aplico | Si (DDL equivalente) |
| 26 | `26_2026-11-22_bloque2b_sync.sql` | Esquema | Requerido si no se aplico | Si (DDL equivalente) |
| 27 | `27_2026-11-22_bloque3a_portals_code.sql` | Esquema + Datos | Requerido antes de este build | Si (DDL equivalente) |
| 28 | `28_2026-11-22_bloque3b_log_impersonation.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 29 | `29_2026-11-22_bloque3c_ttl_suplantacion.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 30 | `30_2026-11-23_empleado_periodos.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 31 | `31_2026-11-23_remuneraciones_importacion_staging.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 32 | `32_2026-11-23_solicitudes_estado_mapeo.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 33 | `33_2026-11-23_importacion_validaciones_acumuladas.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 34 | `34_2026-11-23_ledger_version_vigente.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 35 | `35_2026-11-23_solicitudes_tipo.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 36 | `36_2026-11-23_vacaciones_movimientos.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 37 | `37_2026-11-23_vacaciones_acumulada_reasignacion.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 38 | `38_2026-11-23_saldos_enlaces_modo_borradores.sql` | Esquema | Requerido antes de este build | Si (DDL equivalente) |
| 39 | `39_2026-11-24_truncas_api_movimientos.sql` | Datos | Backfill unico de Truncas API a movimientos | No (solo datos/transformacion) |
| 40 | `40_2026-11-24_drop_tablas_simplificacion.sql` | Retirada | **RETIRADO: NO EJECUTAR.** Supersedido por 36/37/38; aborta con `THROW 51140`. Ver `RETIRADOS.md` | No (retirada) |
| 41 | `41_2026-11-24_widen_bolsa_acumuladas.sql` | Esquema | Ajuste de esquema: amplia Bolsa a VARCHAR(30) en movimientos/asignaciones | Si (DDL equivalente) |
| 42 | `42_2026-11-24_movimientos_modelo_v2_constraints.sql` | Esquema | Constraints CHECK del modelo v2 de movimientos y asignaciones | Si (DDL equivalente) |
| 43 | `43_2026-11-24_limpieza_columnas_solicitudes.sql` | Esquema | Limpieza: retira columna EsReconstruccion de asignaciones | Si (DDL equivalente) |
| 44 | `44_2026-11-24_drop_solicitudes_tipo.sql` | Esquema | Destructivo: retira columna TIPO de Solicitudes_Vacaciones | Si (DDL equivalente) |
| 45 | `45_2026-11-24_compensadas_bolsa_vencidas.sql` | Esquema | CHECK de compensacion incluye bolsa Vencidas | Si (DDL equivalente) |
| 46 | `46_2026-11-24_revert_compensadas_solo_legales.sql` | Esquema | Revierte 45: compensacion solo sobre bolsa Legales | Si (DDL equivalente) |
| 47 | `47_2026-11-25_remapeo_staging.sql` | Esquema | Remapeo: crea Remapeo_Lotes y tablas temporales de movimientos/asignaciones | Si (DDL equivalente) |
| 48 | `48_2026-11-25_estados_mapeo_corte_temp.sql` | Esquema | Ajuste temporal del CHECK de estado de mapeo | Si (DDL equivalente) |
| 49 | `49_2026-11-25_staging_convenios_ledger.sql` | Esquema | Staging de convenios/acuerdos/ledger en tablas temporales | Si (DDL equivalente) |
| 50 | `50_2026-11-25_backfill_maximo_goce.sql` | Datos | Backfill: MaximoGoce = FinPeriodo + 1 anio | No (solo datos/transformacion) |
| 51 | `51_2026-11-25_indicador_dimensiones_devengo.sql` | Esquema | Indicadores: dimensiones propias de Dias Devengados | Si (DDL equivalente) |
| 52 | `52_2026-11-25_vacaciones_alertas.sql` | Esquema | Alertas mensuales + detalle + outbox de notificaciones | Si (DDL equivalente) |
| 53 | `53_2026-11-26_empleados_departamento_y_historial.sql` | Esquema + Datos | Empleados.Departamento y endpoint employees-history | Si (DDL equivalente) |
| 54 | `54_2026-11-26_fix_employees_history_path.sql` | Datos | Corrige el Path de employees-history | No (solo datos/transformacion) |
| 55 | `55_2026-11-27_limpiar_empleados_historicos.sql` | Esquema + Datos | Destructivo: borra inactivos fuera de employees.json (con backup) | Si (DDL equivalente) |
| 56 | `56_2026-11-27_cesados_traslados_portal_externo.sql` | Esquema | Cesados, traslados Zoho y acceso al portal externo | Si (DDL equivalente) |
| 57 | `57_2026-11-27_cesado_origen_y_desactivacion.sql` | Esquema | CesadoProceso: Origen y seguimiento/desactivaciÃ³n | Si (DDL equivalente) |
| 58 | `58_2026-11-27_traslado_ultima_consulta_zoho.sql` | Esquema | TrasladoActivos: Ãºltima consulta a Zoho | Si (DDL equivalente) |
| 59 | `59_2026-11-27_cesado_permite_duplicados.sql` | Sin objeto | CesadoProceso: permite varios ceses por empleado | No (solo datos/transformacion) |
| 60 | `60_2026-11-27_cesado_liquidacion_1_0.sql` | Datos | CesadoProceso: Liquidacion 1/0 y limpia comentarios del Excel | No (solo datos/transformacion) |
| 61 | `61_2026-11-27_empleados_boss_map.sql` | Esquema | Empleados.BossIDMap (jefe interno que reemplaza a BossID de Buk) | Si (DDL equivalente) |
| 62 | `62_2026-11-27_mpav_planificacion_adaptativa.sql` | Esquema + Datos | MPAV: bloques, periodo, configuraciÃ³n y auditorÃ­a de planificaciÃ³n adaptativa | Si (DDL equivalente) |
| 63 | `63_2026-11-27_planificacion_borrado_logico.sql` | Esquema | Planificacion_Vacaciones: borrado lÃ³gico con actor y motivo | Si (DDL equivalente) |
| 64 | `64_2026-11-27_mpav_h4_rowversion_indice_tdrift.sql` | Esquema + Datos | MPAV H4: rowversion, snapshot T con hash e Ã­ndice filtrado de bloques vivos | Si (DDL equivalente) |
| 65 | `65_2026-11-29_planificacion_connect_id.sql` | Esquema | Planificacion_Vacaciones.Connect_Id (VARCHAR(100), nullable, default NULL) | Si (DDL equivalente) |
| 66 | `66_2026-11-29_planificacion_conciliacion.sql` | Esquema | Planificacion_Vacaciones.SolicitudID + FK + Ã­ndices; tabla de auditorÃ­a de conciliaciÃ³n | Si (DDL equivalente) |
| 67 | `67_2026-11-29_planificacion_envios.sql` | Esquema | Planificacion_Envios + detalle/snapshot + evidencia antes/despuÃ©s de conciliaciÃ³n | Si (DDL equivalente) |
| 68 | `68_2026-11-29_cron_vacaciones_tres_horarios.sql` | Datos | Cron vacations a 03:00, 12:00 y 17:00 America/Lima | No (solo datos/transformacion) |
| 69 | `69_2026-11-30_planificacion_origen.sql` | Esquema + Datos | Origen explÃ­cito de planes: Aprobador, BukEspejo o BukIncorporado | Si (DDL equivalente) |
| 70 | `70_2026-11-30_cesado_proceso_expediente.sql` | Esquema | **NO EJECUTAR TODAVÃA.** CesadoProceso: expediente y verificaciÃ³n (requiere aprobaciÃ³n de negocio) | Si (DDL equivalente) |
| 71 | `71_2026-11-30_zoho_kardex.sql` | Esquema | **NO EJECUTAR TODAVÃA.** Kardex de activos TECN de Zoho (rÃ©plica de solo lectura) | Si (DDL equivalente) |
| 72 | `72_2026-11-30_traslado_activos_zoho.sql` | Esquema | **NO EJECUTAR TODAVÃA.** TrasladoActivos: columnas del espejo Zoho | Si (DDL equivalente) |
| 73 | `73_2026-11-30_cesado_proceso_activos_historial.sql` | Esquema | **NO EJECUTAR TODAVÃA.** CesadoProcesoActivos + historial del expediente | Si (DDL equivalente) |
| 74 | `74_2026-11-30_portal_externo_seguridad.sql` | Esquema + Datos | **NO EJECUTAR TODAVÃA.** PortalExternoAcceso/ConsultaLog: estado, revocaciÃ³n y auditorÃ­a | Si (DDL equivalente) |
| 75 | `75_2026-11-30_empleado_periodos_company_fk.sql` | Esquema | FK `EmpleadoPeriodos.CompanyID` (idempotente; ya presente en el entorno revisado) | Si (DDL equivalente) |
| 76 | `76_2026-11-30_cesado_proceso_fecha_envio_macros.sql` | Esquema | Fecha de envÃ­o de macros a Finanzas (DATE NULL). **NO EJECUTAR todavÃ­a; requiere aprobaciÃ³n.** | Si (DDL equivalente) |
| 77 | `77_2026-11-30_portal_externo_correo_otp.sql` | Esquema | PortalExternoAcceso: correo destino y vigencia/reenvÃ­o OTP. **NO EJECUTAR todavÃ­a.** | Si (DDL equivalente) |
| 78 | `78_2026-12-01_retirar_base_maestra_portal_section.sql` | Datos | Retira del menÃº la secciÃ³n Base Maestra (`/admin/base-maestra`) vÃ­a PortalSections. No borra datos. **Aplicar a mano; no automÃ¡tico.** | No (solo datos/transformacion) |
| 79 | `79_2026-12-01_indicadores_politica_mensual.sql` | Esquema + Datos | (no listada) | Si (DDL equivalente) |
| 80 | `80_2026-12-02_motor_conexiones_automatizaciones.sql` | Esquema + Datos | Motor de conexiones: `AutoRunEnabled`/`RecoveryPolicy`/`LastFiredAt`, `IntegrationRuns.Failed` + `PartialSuccess`, Ã­ndice Ãºnico de corridas `Running`, heartbeat y tres procesos internos desactivados. **NO EJECUTAR todavÃ­a; requiere autorizaciÃ³n.** | Si (DDL equivalente) |
| 81 | `81_2026-12-02_clasificacion_procesos_persistida.sql` | Esquema + Datos | ClasificaciÃ³n administrativa persistida: `Category`, `DisplayOrder`, `DisplayName`, `Description` y backfill de los diez procesos. **NO EJECUTAR todavÃ­a; requiere autorizaciÃ³n.** | Si (DDL equivalente) |
| 82 | `82_2026-12-03_empleados_saldos_buk_sync.sql` | Esquema | `Empleados.SaldosBukSyncAt` (DATETIME2 UTC): marca independiente de la Ãºltima sincronizaciÃ³n exitosa de saldos Buk. **NO EJECUTAR todavÃ­a; requiere autorizaciÃ³n.** | Si (DDL equivalente) |
| 83 | `83_2026-12-03_ledger_v2_persistencia.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 84 | `84_2026-12-03_temp_v2_staging.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 85 | `85_2026-12-04_apertura_v2_oficial.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 86 | `86_2026-12-06_orquestacion_flujos.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 87 | `87_2026-12-06_ledgerfinal_archivo_depuracion_847.sql` | Esquema + Datos | (no listada) | Si (DDL equivalente) |
| 88 | `88_2026-12-06_historico_compras_convenios.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 89 | `89_2026-12-07_fraccionamiento_7_8_15.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 90 | `90_2026-12-07_precision_decimal_vacacional.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 91 | `91_2026-12-07_consolidacion_seguimiento_evidencia.sql` | Esquema | (no listada) | Si (DDL equivalente) |
| 92 | `92_2026-12-07_endpoint_consolidacion_vacacional.sql` | Datos | (no listada) | No (solo datos/transformacion) |


## Anexo B — Tablas del esquema local (58)

`Acuerdos_Compra`, `Acuerdos_Compra_Temp`, `Areas`, `Cargos`, `Cargos_Areas`, `CesadoProceso`, `CesadoProcesoActivos`, `CesadoProcesoHistorial`, `Companies`, `Convenios_Acumulacion`, `Convenios_Acumulacion_Temp`, `EmpleadoPeriodos`, `Empleados`, `Indicadores_Snapshot_Mensual`, `IntegrationConnections`, `IntegrationEndpoints`, `IntegrationRuns`, `Log_Impersonation`, `MPAV_Auditoria`, `MPAV_Bloques`, `MPAV_Config`, `MPAV_Periodos`, `Notificaciones_Log`, `Permissions`, `Planificacion_Conciliacion_Log`, `Planificacion_Envios`, `Planificacion_Envios_Detalle`, `Planificacion_Vacaciones`, `Portal_Notificaciones`, `PortalExternoAcceso`, `PortalExternoConsultaLog`, `Portals`, `PortalSections`, `Remapeo_Lotes`, `Roles`, `Solicitud_Asignaciones`, `Solicitud_Asignaciones_Temp`, `Solicitudes_Vacaciones`, `SyncBukLog`, `TrasladoActivos`, `TrasladoActivosHistorial`, `UserPortals`, `Usuarios`, `Usuarios_Roles`, `Vacaciones_Alertas`, `Vacaciones_Alertas_Detalle`, `Vacaciones_ApiBuk`, `Vacaciones_Definitions`, `Vacaciones_LedgerFinal`, `Vacaciones_LedgerFinal_Temp`, `Vacaciones_Movimientos`, `Vacaciones_Movimientos_Temp`, `Vacaciones_Notificaciones`, `ZohoKardex`, `ZohoKardexDetalle`, `ZohoKardexHistorial`, `ZohoSyncEstado`, `ZohoSyncLog`

## Anexo C — Migraciones con artefactos faltantes en local

| Migración | Artefactos exigidos | Faltan en local | Tablas faltantes | Columnas faltantes |
|---|---:|---:|---|---|
| `19_2026-11-18_reset_4capas_schema.sql` | 2 | 1 | Vacaciones_Conciliacion |  |
| `33_2026-11-23_importacion_validaciones_acumuladas.sql` | 1 | 1 |  | Vacaciones_Conciliacion.EvidenciaJSON |
| `79_2026-12-01_indicadores_politica_mensual.sql` | 4 | 4 | Indicadores_PoliticaVencidos | Indicadores_Snapshot_Mensual.DiasExcluidosPolitica, Indicadores_Snapshot_Mensual.DiasTruncosExcluidos, Indicadores_Snapshot_Mensual.PoliticaVencidos |
| `80_2026-12-02_motor_conexiones_automatizaciones.sql` | 5 | 5 | IntegrationSchedulerHeartbeat | IntegrationEndpoints.AutoRunEnabled, IntegrationEndpoints.LastFiredAt, IntegrationEndpoints.RecoveryPolicy, IntegrationRuns.Failed |
| `81_2026-12-02_clasificacion_procesos_persistida.sql` | 4 | 4 |  | IntegrationEndpoints.Category, IntegrationEndpoints.Description, IntegrationEndpoints.DisplayName, IntegrationEndpoints.DisplayOrder |
| `82_2026-12-03_empleados_saldos_buk_sync.sql` | 1 | 1 |  | Empleados.SaldosBukSyncAt |
| `83_2026-12-03_ledger_v2_persistencia.sql` | 8 | 8 |  | Vacaciones_Movimientos.EarningPeriodId, Vacaciones_Movimientos.OpeningRunId, Vacaciones_Movimientos.PostingKey, Vacaciones_Movimientos.ReversalOfMovementId, Vacaciones_Movimientos.SourceHash, Vacaciones_Movimientos.SourceRecordKey, Vacaciones_Movimientos.SourceSystem, Vacaciones_Movimientos.VinculoLaboralId |
| `84_2026-12-03_temp_v2_staging.sql` | 20 | 20 |  | Convenios_Acumulacion_Temp.VinculoLaboralId, Solicitud_Asignaciones_Temp.EarningPeriodId, Solicitud_Asignaciones_Temp.VinculoLaboralId, Vacaciones_LedgerFinal_Temp.Confianza, Vacaciones_LedgerFinal_Temp.EarningPeriodId, Vacaciones_LedgerFinal_Temp.OpeningRunId, Vacaciones_LedgerFinal_Temp.ReservasAprobadas, Vacaciones_LedgerFinal_Temp.SourceHash, Vacaciones_LedgerFinal_Temp.Suspense, Vacaciones_LedgerFinal_Temp.VinculoLaboralId, Vacaciones_Movimientos_Temp.Confianza, Vacaciones_Movimientos_Temp.EarningPeriodId, Vacaciones_Movimientos_Temp.EstadoRevision, Vacaciones_Movimientos_Temp.OpeningRunId, Vacaciones_Movimientos_Temp.PostingKey, Vacaciones_Movimientos_Temp.ReversalOfMovementId, Vacaciones_Movimientos_Temp.SourceHash, Vacaciones_Movimientos_Temp.SourceRecordKey, Vacaciones_Movimientos_Temp.SourceSystem, Vacaciones_Movimientos_Temp.VinculoLaboralId |
| `85_2026-12-04_apertura_v2_oficial.sql` | 5 | 5 | Vacaciones_Apertura_Reemplazos | Solicitud_Asignaciones.EarningPeriodId, Solicitud_Asignaciones.VinculoLaboralId, Vacaciones_Movimientos.Confianza, Vacaciones_Movimientos.EstadoRevision |
| `86_2026-12-06_orquestacion_flujos.sql` | 4 | 4 | IntegrationFlowRuns, IntegrationFlowRunSteps, IntegrationFlows, IntegrationFlowSteps |  |
| `87_2026-12-06_ledgerfinal_archivo_depuracion_847.sql` | 2 | 2 | Vacaciones_Apertura_Reemplazos_Historico, Vacaciones_LedgerFinal_Historico |  |
| `88_2026-12-06_historico_compras_convenios.sql` | 11 | 11 | Remuneraciones_Historico_Auditoria | Acuerdos_Compra.EarningPeriodId, Acuerdos_Compra.EsHistorico, Acuerdos_Compra.EstadoContable, Acuerdos_Compra.SourceRecordKey, Acuerdos_Compra.VinculoLaboralId, Convenios_Acumulacion.EarningPeriodId, Convenios_Acumulacion.EsHistorico, Convenios_Acumulacion.EstadoContable, Convenios_Acumulacion.SourceRecordKey, Convenios_Acumulacion.VinculoLaboralId |
| `89_2026-12-07_fraccionamiento_7_8_15.sql` | 4 | 4 | Vacaciones_Fraccionamiento_Atribucion, Vacaciones_Fraccionamiento_Atribucion_Historial, Vacaciones_Fraccionamiento_Politica, Vacaciones_Fraccionamiento_Politica_Historial |  |
| `91_2026-12-07_consolidacion_seguimiento_evidencia.sql` | 2 | 2 | Vacaciones_Consolidacion_Evidencia, Vacaciones_Consolidacion_Seguimiento |  |


> Nota: la migración 90 falla además por precisión (`decimal(10,2)` local vs `decimal(12,4)` esperado)
> y no aparece en esta tabla porque usa `ALTER COLUMN`, no `ADD`.
