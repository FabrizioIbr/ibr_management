# 10 · Plan de limpieza progresivo y reversible

Principios del plan:

1. **Nada se borra en la fase en que se descubre.** Cada baja tiene una fase, una precondición medida y
   una puerta de aprobación.
2. **Toda fase es reversible.** O el cambio está en Git (código/scripts), o existe respaldo verificado
   antes de tocar la BD, o el cambio es aditivo y se deshace con un `DROP` del objeto nuevo.
3. **Una fase = un entorno.** Ninguna fase se aplica primero en producción.
4. **La verificación precede a la decisión.** Nada avanza con datos `Sin verificar`.

```
Fase 0  Verificación + baseline        (0 cambios en producción)
   │
Fase 1  Higiene documental y de scripts (0 cambios en BD)
   │
Fase 2  Retiro de mapeos EF huérfanos   (solo código, reversible con git)
   │
Fase 3  Consolidaciones aditivas        (ALTER ADD / índice; reversible con DROP)
   │
Fase 4  Bajas de tablas históricas      (requiere respaldo + aprobación)
   │
Fase 5  Cierre del remapeo              (bloqueada por el proceso, no por este plan)
   │
Fase 6  Dominio portal externo          (fuera de alcance de Ibr.Management)
```

---

## Fase 0 · Verificación y baseline sin cambios

**Objetivo:** convertir todo lo `Sin verificar` en hecho medido, y crear la fuente de verdad del esquema.

| Acción | Entregable | Toca producción |
|---|---|---|
| Ejecutar [`verificacion/00_verificacion_readonly.sql`](verificacion/00_verificacion_readonly.sql) | Informe de existencia de los 74 objetos | No (solo lectura) |
| Ejecutar [`01_conteo_y_tamano.sql`](verificacion/01_conteo_y_tamano.sql) | Filas y MB por tabla | No |
| Ejecutar [`02_existencia_objetos.sql`](verificacion/02_existencia_objetos.sql) | Confirma qué existe y qué no | No |
| Ejecutar [`03_objetos_programables.sql`](verificacion/03_objetos_programables.sql) | Vistas, SP, funciones, triggers reales | No |
| Ejecutar [`04_integridad_referencial.sql`](verificacion/04_integridad_referencial.sql) | Huérfanos y FK faltantes | No |
| Ejecutar [`05_columnas_y_deriva.sql`](verificacion/05_columnas_y_deriva.sql) | Columnas reales vs modelo EF | No |
| Ejecutar [`06_uso_indices_y_estadisticas.sql`](verificacion/06_uso_indices_y_estadisticas.sql) | Índices usados/no usados, fragmentación | No |
| Generar `db/baseline/00_baseline.sql` (schema-only) | Baseline versionado | No |
| Extraer la definición de `vw_Solicitudes_Vacaciones_Limpio` | Vista versionada | No |
| Documentar resultados en `docs/database/11-hallazgos-verificados.md` | Informe firmado | No |

**Puerta G0:** el baseline existe, está revisado y las 7 consultas se ejecutaron sin error. Sin esto,
**no avanza ninguna otra fase** ([R11](06-riesgos.md#r11--no-existe-baseline)).

**Reversión:** no aplica (solo lectura + archivos nuevos).

**Responsable:** DBA + Arquitectura.

---

## Fase 1 · Higiene documental y de scripts

**Objetivo:** que nadie ejecute por error un script destructivo y que la documentación no mienta.

| Acción | Reversión |
|---|---|
| Marcar `40_..._drop_tablas_simplificacion.sql` como **OBSOLETO / NO APLICAR** (renombrar el archivo o añadir `THROW` en la cabecera) | `git revert` |
| Añadir cabecera + bloque ROLLBACK a los scripts 41–51 y 12, 14, 20, 21, 60 (incumplen la propia plantilla del repo) | `git revert` |
| Documentar 70–74 en `db/migrations/LEEME.md` (hoy termina en 69) | `git revert` |
| Mover `db/queries/` fuera del árbol de migraciones (o renombrar el directorio a `db/operaciones/`) para que ningún runner lo confunda | `git revert` |
| Corregir el orden 11↔13 y 22↔23 **en la documentación**, no en los scripts (ya aplicados) | `git revert` |
| Añadir `docs/database/` al índice de documentación del repo | `git revert` |
| Actualizar `docs/historico/diccionario-datos.md` para que apunte al nuevo diccionario | `git revert` |

**Puerta G1:** revisión por pares del diff. Sin cambios en BD.

**Responsable:** Arquitectura.

> Esta fase es la de **mejor relación beneficio/riesgo de todo el plan**: evita el escenario de
> [R2](06-riesgos.md#r2--el-script-40-está-supersedido-y-es-peligroso) y no toca datos.

---

## Fase 2 · Retiro de mapeos EF huérfanos (solo código)

**Objetivo:** eliminar de `IbrDbContext` las 4–6 entidades que apuntan a tablas inexistentes o sin uso,
sin tocar la base de datos.

| Paso | Acción | Verificación |
|---|---|---|
| 2.1 | Separar el **modelo en memoria** `VacationPeriod` de la entidad EF (hoy `VacationFifoEngine` lo usa como parámetro) | `dotnet test` verde, en especial `VacationFifoMasterChainTests` y `VacationMatrixServiceTests` |
| 2.2 | Retirar `DbSet` + `IEntityTypeConfiguration` de `VacationPeriod`, `VacationMasterSnapshot`, `VacationMasterState`, `AuditDiscrepancy` | `dotnet build` sin advertencias nuevas; `dotnet test` verde |
| 2.3 | Retirar las constantes asociadas (`AuditDiscrepancyType`, etc.) si quedan sin uso | grep de 0 referencias |
| 2.4 | (Opcional) retirar `VacationClosure` y `VacationMovementAudit` **solo** si la Fase 0 confirma que sus tablas están vacías | idem |

**Reversión:** `git revert` del commit. La BD no se toca, así que revertir es trivial.

**Puerta G2:** build + tests en verde y revisión de que el modelo EF generado ya no contiene las tablas
retiradas (`dotnet ef dbcontext script` comparado con el baseline).

**Riesgo:** retirar `VacationPeriod` sin separar el VO **rompe el motor FIFO**. Es el único paso delicado
de la fase. **No** hacerlo en un commit conjunto con 2.2.

**Responsable:** Desarrollo + Arquitectura.

---

## Fase 3 · Consolidaciones aditivas

**Objetivo:** mejorar el modelo **solo añadiendo**, de modo que deshacer sea `DROP` del objeto nuevo.

| Paso | Acción | Precondición | Reversión |
|---|---|---|---|
| 3.1 | Añadir `SyncBukLog.IntegrationRunID` + FK a `IntegrationRuns` (nullable) — [C2](07-consolidacion.md#c2--dos-bitácoras-de-integración-con-el-mismo-grano) | G0 y G1 | `ALTER TABLE … DROP CONSTRAINT` + `DROP COLUMN` |
| 3.2 | Retirar el índice redundante `IX_UserPortals_UserID_PortalID` — [§4.2](09-indices-y-mantenimiento.md#42-ix_userportals_userid_portalid--duplicado-del-clúster) | G0 confirma 0 lecturas | `CREATE INDEX` con la definición del script 14 |
| 3.3 | Crear los índices de §3.1–§3.5 solo si la medición los respalda | [`verificacion/06`](verificacion/06_uso_indices_y_estadisticas.sql) | `DROP INDEX` |
| 3.4 | Evaluar retiro de `IX_Ledger_EsVigente` | 0 lecturas y alto `user_updates` | `CREATE INDEX` |
| 3.5 | `UPDATE STATISTICS` de las tablas de carga masiva | — | no aplica |

**Formato obligatorio:** un script por cambio en `db/migrations/` con la plantilla del repo
(`_PLANTILLA.sql.template`), idempotente, transaccional y con bloque ROLLBACK.

**Puerta G3:** aplicar en copia de producción, medir antes/después y revisar el plan de ejecución. Solo
entonces a producción, en ventana.

**Responsable:** DBA.

---

## Fase 4 · Bajas de tablas históricas

**Objetivo:** retirar las tablas que la Fase 0 confirmó vacías y sin consumidor.

**Precondición acumulativa — las cinco a la vez:**
1. G0, G1, G2 y G3 cumplidas.
2. Conteo verificado: **0 filas** (o exportadas a archivo).
3. Confirmación por escrito de que ningún job, vista, SP ni sistema externo las referencia
   (`verificacion/03` lo demuestra para la BD).
4. Respaldo completo de la BD **verificado** (no solo ejecutado).
5. Aprobación firmada del dueño funcional.

**Orden (de menor a mayor riesgo):**

| # | Tabla | Dependencias a soltar antes | Aprobador |
|---|---|---|---|
| 4.1 | `Vacaciones_EstadoEmpleado` | ninguna | RRHH |
| 4.2 | `Vacaciones_Movimientos_Auditoria` | `FK_MovAudit_Movimiento` | RRHH |
| 4.3 | `Vacaciones_Cierres` | `FK_Cierre_Empleados`, `FK_Cierre_EmpleadoPeriodo`, `FK_Cierre_Movimiento` | RRHH + DBA |
| 4.4 | `Vacaciones_StgLote`, `_StgReporteExcel`, `_StgMapeoSolicitudes` | 4 FK entre ellas | RRHH (dueño del remapeo) |

**Forma de la baja (patrón obligatorio):**

```sql
-- 1) Verificación que aborta si hay datos (no borra nada por sorpresa)
IF EXISTS (SELECT 1 FROM dbo.Vacaciones_EstadoEmpleado)
    THROW 51001, 'Abortado: la tabla tiene filas. Exportar antes de eliminar.', 1;

-- 2) Respaldo del objeto
SELECT * INTO dbo.Vacaciones_EstadoEmpleado_Bak_AAAAMMDD FROM dbo.Vacaciones_EstadoEmpleado;

-- 3) Baja
BEGIN TRANSACTION;
DROP TABLE dbo.Vacaciones_EstadoEmpleado;
COMMIT;
```

**Reversión:** recrear desde el `_Bak_AAAAMMDD` con el DDL del script de origen (38 para
`Vacaciones_EstadoEmpleado`, 37, 36, 31). **Guardar el DDL original junto al script de baja.**

**Ventana de observación:** **30 días** entre cada baja (4.1 → 4.2 → 4.3 → 4.4), con el `_Bak` intacto.
Si hay cualquier incidente, se restaura y se detiene la fase.

**Puerta G4:** por tabla, no por fase.

**Responsable:** DBA ejecuta, RRHH aprueba.

---

## Fase 5 · Cierre del remapeo

**Estado: BLOQUEADA por el proceso de negocio, no por este plan.**

Las 6 tablas de staging (`Remapeo_Lotes` + 5 `*_Temp`) **no se tocan** hasta que existan, en este orden:

1. **Validación de consistencia:** informe que demuestre que los saldos oficiales coinciden con los
   recalculados desde el staging, sin excepciones abiertas.
2. **Estrategia de reversión probada:** procedimiento ejecutado en un entorno con copia, con tiempo
   medido y resultado correcto.
3. **Aprobación explícita** del dueño del proceso.

Después de eso, y **solo entonces**, se podrá evaluar su retiro en una Fase 4 ampliada — con el mismo
patrón (verificación de vacío, respaldo, DDL guardado, ventana de observación).

**Este plan no propone fechas ni condiciones para esta fase.** Cualquier intento de acelerarla es una
violación directa de la consideración especial del encargo.

---

## Fase 6 · Dominio portal externo / ceses / Zoho

**Fuera de alcance.** Las 12 tablas de D11 pertenecen a otro consumidor. Este plan **no** propone
ninguna acción. Si el dueño de ese sistema decide algo, debe hacerlo con su propio plan y su propio
baseline.

---

## Lo que este plan **no** hará

| Prohibición | Motivo |
|---|---|
| `DROP` de `Remapeo_Lotes` o cualquier `*_Temp` | proceso activo protegido (Fase 5) |
| Renombrar tablas o columnas | `AGENTS.md` §7: la BD es intacta, el puente es EF |
| Tocar `Log_Impersonation` más allá de su ciclo de vida | `AGENTS.md` §4 |
| Retirar `Vacaciones_ReporteExcel`, `_LedgerFinal` o `_ApiBuk` | en uso productivo ([08 §6](08-candidatos-eliminacion.md#6-c1c4-legacy--no-son-candidatas-hoy)) |
| Ejecutar el script 40, 23, 55 o cualquier `db/queries/*` | destructivos ([R9](06-riesgos.md#r9--scripts-destructivos-versionados)) |
| Corregir la numeración de migraciones retroactivamente | ya aplicadas en producción; se documentan, no se reescriben |
| Cambiar el esquema de pruebas (SQLite) para igualar SQL Server | decisión aparte ([R7](06-riesgos.md#r7--check-constraints-solo-en-sql-server)) |

---

## Cronograma sugerido (relativo, no comprometido)

| Fase | Duración estimada | Bloqueada por |
|---|---|---|
| 0 | 1–2 días | acceso a la BD |
| 1 | 1 día | revisión de pares |
| 2 | 2–3 días | G0 (para saber qué es huérfano de verdad) |
| 3 | 3–5 días | G0 + ventana de mantenimiento |
| 4 | 4 bajas × 30 días de observación | G3 + aprobaciones |
| 5 | indeterminada | negocio |
| 6 | — | otro equipo |

**Regla de oro:** si una fase no puede revertirse en menos de una hora, no está lista para producción.
