# Fase 5B — Consolidación versionada de migraciones SQL

> **Estado:** preparación y bloqueo documentado. **No se generó baseline SQL** porque no hay acceso
> autorizado a metadatos de producción. No se actualizó la base local. No se ejecutó DDL ni DML.
> No se movieron migraciones. No se modificó `src/`, MPAV ni Ledger V2. No se hizo commit ni push.
>
> **Fecha:** 2026-12-09
> **Corte de referencia:** commit `607abcd96767a939d54e7d317402b56b38c45b28`,
> rama `feat/vacaciones-integracion-20261205`, árbol de trabajo **sucio** (cambios preexistentes).

---

## 1. Resumen ejecutivo

- La fuente de verdad debe ser el **esquema de producción**, inspeccionado solo por metadatos.
- **No hay acceso autorizado** a producción en este entorno: no existe cadena de conexión ni
  credenciales disponibles. La base local `ibr_management` está **intencionalmente desactualizada** y
  **no se usó** como fuente.
- Se creó el instrumental seguro de extracción de metadatos
  (`db/baseline/v1.0/metadata/extract_schema_metadata.sql`), validado sintácticamente contra local
  (solo lectura, 19 secciones, sin errores).
- Se creó la **matriz de trazabilidad de las 92 migraciones**
  (`db/baseline/v1.0/traceability.csv`) y el **manifiesto** (`manifest.json`), marcado como
  `blocked_pending_production_schema`.
- Se preparó la estructura `db/baseline/v1.0/{metadata,sql}` y
  `db/archive/pre-baseline-v1.0/` (solo README; las migraciones no se movieron).
- **No se generó ningún script SQL de baseline**: hacerlo sin metadatos productivos implicaría inventar
  objetos y declarar una equivalencia no verificada.

---

## 2. Fuente de verdad y bloqueo

| Aspecto | Estado |
|---|---|
| Producción | **No accedida**. Sin cadena/credenciales; no se solicitaron. |
| SQL Server local | Disponible, pero **no es fuente** (desactualizado intencionalmente). |
| Azure SQL | Sin acceso autorizado (ver Fase 5A). |
| Metadatos de producción | **Pendientes** de extracción por el responsable autorizado. |

**Consulta de extracción entregada:** `db/baseline/v1.0/metadata/extract_schema_metadata.sql`.
Debe ejecutarse con un login de **solo lectura** y entregar únicamente el archivo de salida. No incluye
datos de negocio ni personales.

```powershell
sqlcmd -S <servidor> -d <base> -E -C -b -i db\baseline\v1.0\metadata\extract_schema_metadata.sql -o metadata_produccion.txt
```

La salida incluye: base y compatibilidad, esquemas, tablas, columnas y tipos, identity/defaults,
PK/UQ/FK, índices, CHECK, columnas calculadas, vistas, procedimientos, funciones, triggers, secuencias,
table types, sinónimos, extended properties y dependencias SQL. **No lee tablas de negocio.**

---

## 3. Estrategia de consolidación

El baseline se generará a partir del **estado final** de producción, no reproduciendo transformaciones
intermedias:

1. **Estado final por objeto:** tabla/columna/índice/restricción en su forma definitiva.
2. **Objetos eliminados o columnas retiradas:** no se incluyen; se registran en la matriz como
   “retirados/supersedidos”.
3. **Objetos preexistentes no creados por migraciones** (catálogos núcleo, vista
   `vw_Solicitudes_Vacaciones_Limpio`): se extraen del esquema productivo y **sí** entran al baseline.
4. **Objetos sin consumidor EF:** no se excluyen automáticamente. Se clasifican como:
   - vigentes en producción,
   - retirados,
   - presentes pero aparentemente sin consumidores (pendiente de validación),
   - pendientes de incorporación (MPAV u otro trabajo),
   - exclusivos de procesos históricos.
5. **Staging/temporales** usados por apertura/remapeo/promoción (`*_Temp`, `Remapeo_Lotes`): no se
   eliminan por ausencia de EF; su inclusión en el baseline de dev/test es una decisión pendiente.
6. **Datos**: el baseline es **schema-only**. Las transformaciones históricas no se reproducen.

La asignación por dominio y el motivo de inclusión/exclusión de cada migración están en
`traceability.csv`.

---

## 4. Estructura creada

```
db/
  baseline/
    v1.0/
      README.md                 estado, criterios y aprovisionamiento
      manifest.json             versión, corte, commit, hashes, pendientes
      traceability.csv          matriz de 92 migraciones
      metadata/
        extract_schema_metadata.sql
      sql/
        README.md               plan de scripts por dominio (sin SQL generado)
  archive/
    pre-baseline-v1.0/
      README.md                 destino futuro; migraciones NO movidas
```

Las 92 migraciones permanecen intactas en `db/migrations/`.

---

## 5. Matriz de trazabilidad

`db/baseline/v1.0/traceability.csv` contiene una fila por migración con:

`migration_number, migration_file, domain, classification, created_tables, dropped_tables,
added_columns, dropped_columns, data_operations, consolidated_script, reason, production_verification,
leeme_status`.

Distribución por dominio previsto:

| Script consolidado previsto | Migraciones |
|---|---:|
| `10_core_catalogs.sql` | (objetos preexistentes; se completará con metadatos) |
| `20_identity_portals.sql` | 7 |
| `30_employees_sync.sql` | 11 |
| `40_vacations_ledger.sql` | 35 |
| `50_planning_mpav.sql` | 11 |
| `60_fractionation_consolidation.sql` | 2 |
| `70_integrations_automation.sql` | 9 |
| `80_indicators_alerts.sql` | 4 |
| `90_ceses_external_portal.sql` | 12 |
| `archive/pre-baseline-v1.0` (retirada 40) | 1 |

Reglas aplicadas en la matriz:

- **Retirada:** 40 → excluida.
- **Solo datos/transformación:** excluida del baseline de esquema.
- **Esquema:** se incluye como DDL final en el script de dominio.
- **Esquema + datos:** se incluye el DDL; los datos históricos **no** se reproducen.
- **NO EJECUTAR (LEEME):** se marca y queda pendiente de verificación productiva.
- **No documentada en LEEME:** 79, 83–92; se marca explícitamente.

---

## 6. Datos de referencia

Se mantendrán **separados** del esquema (`db/baseline/v1.0/01_datos_referencia.sql`, a redactar).

**Candidatos a incluir (idempotentes, sin PII):**
- `Roles` base.
- `Companies` mínima.
- `Portals` con códigos estables.
- `PortalSections` mínimas vigentes (sin la sección retirada por la migración 78).
- `Permissions` solo si se usa como catálogo maestro.

**Excluidos:**
- Empleados, periodos, usuarios, movimientos, solicitudes, planificación y ledger real.
- Excel/CSV históricos, datos personales y evidencias.
- `IntegrationConnections` / `IntegrationEndpoints` (URLs, cron y secretos por entorno).
- Configuración específica de producción, logs y alertas operativas.

No se exportarán filas de producción de forma indiscriminada.

---

## 7. Migraciones futuras y registro

- Numeración: **continúa en 093**; no se renumeran 01–92.
- Tabla de registro propuesta (no creada aún):

```sql
CREATE TABLE dbo.SchemaMigrations (
    Version       int            NOT NULL CONSTRAINT PK_SchemaMigrations PRIMARY KEY,
    Name          nvarchar(200)  NOT NULL,
    Checksum      char(64)       NOT NULL,
    AppliedAtUtc  datetime2(3)   NOT NULL,
    AppliedBy     nvarchar(200)  NOT NULL,
    ExecutionMs   int            NULL,
    Success       bit            NOT NULL
);
```

- Checksum: **SHA-256** del archivo con normalización de saltos de línea, calculado antes de aplicar.
- Una migración aplicada no se reescribe; si cambia el checksum, el runner aborta.

### Flujos

**A. Instalación nueva**
`baseline v1.0 (schema + referencia)` → registrar baseline como versión 0/1.0 y marcar 01–92 como
incorporadas → aplicar migraciones **093+**.

**B. Actualización existente**
Verificar que exista `SchemaMigrations` (o crearla de forma controlada) → comparar versión y checksums →
aplicar solo pendientes 093+ en orden → detener ante error.

**Una base existente nunca ejecuta el baseline.**

---

## 8. Automatización futura (diseño, no implementación)

### `scripts/Initialize-Database.ps1`
- Parámetros obligatorios: servidor, base destino, entorno, confirmación explícita.
- Verifica que la base esté **vacía** o no exista.
- Bloquea producción por defecto; exige `-AllowProduction` + confirmación.
- Ejecuta `baseline/v1.0/sql/*.sql` en orden y luego datos de referencia.
- Se detiene al primer error (`SET XACT_ABORT ON`, `-b`).
- Registra baseline y checksums en `SchemaMigrations`.

### `scripts/Update-Database.ps1`
- Verifica versión actual y checksums ya aplicados.
- Aplica solo migraciones `093+` pendientes, en orden.
- Aborta si detecta checksum distinto, migración duplicada o base equivocada.
- Exige backup/ventana y confirmación; no ejecuta baseline sobre base existente.

---

## 9. Protección de MPAV

- El baseline se construirá desde el **corte productivo**, no desde cambios de trabajo.
- Los objetos/cambios de MPAV no presentes en producción se registran como **pendientes** (futuras
  migraciones 093+), no se inventan ni se mezclan.
- No se modificó código ni pruebas de MPAV.

---

## 10. Plan de validación para Fase 5C

1. Ejecutar `extract_schema_metadata.sql` en producción (solo lectura) y entregar la salida.
2. Generar los scripts consolidados por dominio en `db/baseline/v1.0/sql/`.
3. Crear una base **aislada** de validación (nunca producción).
4. Aplicar baseline + datos de referencia en la base aislada.
5. Ejecutar la misma extracción en la base aislada y comparar metadatos contra producción:
   tablas, columnas/tipos, nulabilidad, identity, defaults, PK/FK/UQ, índices, CHECK, vistas y
   dependencias. Objetivo: **0 diferencias no explicadas**.
6. Ejecutar pruebas focalizadas de solo lectura y `health/ready` contra la base aislada.
7. Registrar manifiesto final, hashes y aprobación.
8. Solo entonces mover 01–92 a `db/archive/pre-baseline-v1.0/`.

---

## 11. Manifiesto e integridad

`db/baseline/v1.0/manifest.json` registra:

- versión `v1.0`, estado `blocked_pending_production_schema`;
- commit, rama y árbol de trabajo;
- última migración incluida (092), total 92;
- hashes SHA-256 de README, matriz, extractor y plan SQL;
- scripts planificados;
- divergencias pendientes;
- nota explícita: **no hay baseline SQL generado**.

---

## 12. Riesgos, limitaciones y decisiones

| ID | Riesgo / decisión | Impacto | Acción |
|---|---|---|---|
| B1 | Sin acceso a metadatos de producción | **Bloqueante** | Autorizar lectura o ejecutar extractor y entregar salida |
| B2 | Local no es fuente válida | Alto | No usarla para baseline |
| B3 | Objetos núcleo sin DDL en repo | Alto | Extraer del esquema productivo |
| B4 | Staging/temp en baseline | Medio | Decidir inclusión para dev/test |
| B5 | Datos de referencia | Medio | Aprobar catálogos mínimos; no exportar PII |
| B6 | Corte respecto a MPAV | Medio | Congelar tras integrar o registrar pendientes |
| B7 | Checksums y registro | Medio | Implementar en Fase 5C |
| B8 | Validación de equivalencia | Alto | Obligatoria antes de archivar migraciones |

**Decisiones pendientes:** acceso a producción; inclusión de staging/temp; contenido de datos de
referencia; momento respecto a MPAV; aprobación del esquema de registro.

**No se inició la Fase 5C.**
