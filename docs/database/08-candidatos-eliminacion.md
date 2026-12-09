# 08 · Candidatos a eliminación futura

> **Nada de este documento es una autorización.** No se ejecutó ni se ejecutará `DROP`, `DELETE` ni
> `TRUNCATE`. Toda baja requiere: (1) verificación en la BD, (2) respaldo, (3) aprobación escrita del
> dueño, (4) plan de reversión. Ver [10-plan-limpieza-progresivo.md](10-plan-limpieza-progresivo.md).

## Regla de entrada

Una tabla solo puede aparecer aquí si cumple **las cuatro**:

1. Sin consumidor de producción (modo D/G/R) **y** sin job.
2. Sin propósito futuro declarado en el repositorio.
3. Existencia y contenido **verificados** (no inferidos).
4. Reversión posible (respaldo o reconstruible).

Ninguna cumple hoy las cuatro por sí sola: por eso **no hay ningún candidato aprobado**, solo
*candidatos condicionados*.

---

## 1. Obsoletas: no son tablas que borrar, son mapeos que retirar

Las cuatro tablas retiradas por el script 19 **ya no existen** en la base:

| Tabla | Estado | Acción propuesta sobre la BD |
|---|---|---|
| `Vacaciones_Periodos` | no existe | **ninguna** |
| `Vacaciones_MasterSnapshot` | no existe | **ninguna** |
| `Vacaciones_MasterState` | no existe | **ninguna** |
| `Auditoria_Discrepancias` | no existe | **ninguna** |

Lo que queda por limpiar es **código**, no esquema: ver §3.

---

## 2. Históricas con consumidor nulo

| Tabla | Clasificación | Consumidor | Condición para proponer baja |
|---|---|---|---|
| `Vacaciones_Cierres` | Histórica ([C5](07-consolidacion.md#c5--cierre-de-saldo-tabla-propia-vs-movimiento-de-cierre)) | ninguno (0 referencias; el cierre vive en `Vacaciones_Movimientos`) | (a) confirmar 0 filas **o** que todo su contenido es reconstruible desde movimientos; (b) confirmar que el script 40 no se aplicó y la tabla existe; (c) aprobación RRHH |
| `Vacaciones_Movimientos_Auditoria` | Histórica | ninguno (solo tests) | (a) confirmar 0 filas o exportar el histórico; (b) aceptar que la acción `MarcarAcumulada` ya no existe; (c) aprobación RRHH |
| `Vacaciones_EstadoEmpleado` | Histórica / nunca usada | ninguno desde su creación | (a) confirmar 0 filas; (b) aprobación RRHH. **Candidata más limpia del inventario** |
| `Vacaciones_StgLote`, `Vacaciones_StgReporteExcel`, `Vacaciones_StgMapeoSolicitudes` | Staging sin uso (asistente abandonado) | ninguno | (a) confirmar 0 filas; (b) confirmar que el flujo actual no las retomará; (c) aprobación RRHH. **Riesgo:** pertenecen al mismo autor que el remapeo → confirmar con el dueño del proceso |

**Orden recomendado si se autoriza:** primero `Vacaciones_EstadoEmpleado` (nunca usada, sin FK entrante),
después `Vacaciones_Movimientos_Auditoria`, después `Vacaciones_Cierres` (tiene FK hacia
`EmpleadoPeriodos` y `Vacaciones_Movimientos`: hay que soltarlas antes), y por último el trío `Stg`.

---

## 3. Mapeos EF huérfanos — retiro de código, no de tablas

**Esto no toca la base de datos** y es la limpieza de mayor relación beneficio/riesgo.

| Entidad | DbSet | Tabla | Referencias | Acción |
|---|---|---|---:|---|
| `VacationPeriod` | `VacationPeriods` | `Vacaciones_Periodos` | 0 (solo tipo en memoria) | retirar `DbSet` + configuración; conservar la clase **solo** si se renombra a un VO (hoy se usa como modelo en memoria: `VacationTeamService.cs:254`, `VacationFifoEngine.cs:26`) |
| `VacationMasterSnapshot` | `VacationMasterSnapshots` | `Vacaciones_MasterSnapshot` | 0 | retirar entidad + configuración + `DbSet` |
| `VacationMasterState` | `VacationMasterStates` | `Vacaciones_MasterState` | 0 | ídem (arrastra la navegación `Batch`) |
| `AuditDiscrepancy` | `AuditDiscrepancies` | `Auditoria_Discrepancias` | 0 | retirar entidad + configuración + constantes `AuditDiscrepancyType` |
| `VacationClosure` | `VacationClosures` | `Vacaciones_Cierres` | 0 | retirar **solo después** de decidir C5 |
| `VacationMovementAudit` | `VacationMovementAudits` | `Vacaciones_Movimientos_Auditoria` | 0 | ídem, tras decidir su baja |

**Advertencia técnica:** `VacationPeriod` se usa como **tipo de dominio en memoria** en
`VacationFifoEngine` (parámetros `IEnumerable<VacationPeriod>`). Retirar la entidad sin sustituir el tipo
rompe el motor FIFO y sus tests (`VacationFifoMasterChainTests`). Hay que separar «entidad EF» de
«modelo de cálculo» antes de tocar nada.

**Beneficio:** elimina la clase de fallo de [R1](06-riesgos.md#r1) y desbloquea un
`dotnet ef dbcontext script` coherente.

---

## 4. Staging y remapeo — excluidas por diseño

**No se proponen, en ninguna fase, ni ahora ni al cerrar el remapeo sin validación.**

| Tabla | Motivo de exclusión |
|---|---|
| `Remapeo_Lotes` | cabecera del proceso activo de reconstrucción; `db/ANALISIS-ESQUEMA.md:18` la marca «**NO ELIMINAR**» |
| `Vacaciones_Movimientos_Temp` | movimientos propuestos del remapeo |
| `Solicitud_Asignaciones_Temp` | asignaciones propuestas del remapeo |
| `Convenios_Acumulacion_Temp` | convenios en staging |
| `Acuerdos_Compra_Temp` | compras en staging |
| `Vacaciones_LedgerFinal_Temp` | ledger C4 en staging |

**Condiciones de salida (las tres, en este orden):**
1. **Validación de consistencia:** saldos oficiales = saldos recalculados, con informe firmado.
2. **Estrategia de reversión:** procedimiento probado en un entorno con copia, con tiempo de ejecución medido.
3. **Aprobación explícita** del dueño del proceso de remapeo.

Mientras falte una, el staging se conserva **aunque esté vacío**: vacío no significa innecesario, porque
la estructura es parte del procedimiento.

---

## 5. Portal externo, ceses y Zoho — excluidas por pertenencia

Las 12 tablas de D11 (`CesadoProceso`, `CesadoProcesoActivos`, `CesadoProcesoHistorial`,
`TrasladoActivos`, `TrasladoActivosHistorial`, `ZohoSyncEstado`, `ZohoSyncLog`, `ZohoKardex`,
`ZohoKardexDetalle`, `ZohoKardexHistorial`, `PortalExternoAcceso`, `PortalExternoConsultaLog`) **no son
obsoletas**: no tienen referencias *en este repositorio*, pero son el modelo de datos de un sistema
consumidor (portal externo / ceses-liquidaciones).

**Evidencia de que no son residuo:** los scripts 70–74 están **marcados «NO ejecutar todavía»**, lo que
indica trabajo planificado, no abandonado; y `db/operaciones/ceses_backfill_expediente_clave.sql` las trata
como operativas.

**Acción:** ninguna desde `Ibr.Management`. Cualquier decisión debe tomarla el dueño de ese sistema.

---

## 6. C1/C4 «legacy» — **no** son candidatas hoy

`Vacaciones_ReporteExcel` (C1) y `Vacaciones_LedgerFinal` (C4) aparecen frecuentemente como «legacy» en
la documentación, pero **están en uso productivo**:

- C1 se escribe al importar la Base Maestra (`ReporteExcelImportService.cs:103`) y se lee en la
  consolidación (`VacationLedgerConsolidatorService.cs:32,143`).
- C4 es la tabla **más leída** del portal (39 referencias).
- `Vacaciones_ApiBuk` (C3) se reescribe en cada sync (`VacationSyncService.cs:262-279`).

**Por lo tanto: no son candidatas a eliminación.** Sí son candidatas a **consolidación** ([C1](07-consolidacion.md#c1--dos-modelos-de-saldo-de-vacaciones-conviviendo)).
Retirarlas sin cerrar C1 equivale a apagar la pantalla de saldos.

---

## 7. Respaldo — conservar

| Tabla | Por qué no se toca |
|---|---|
| `Vacaciones_Periodos_Bak_20261114` | es el **escudo** del script 19 (`THROW 50001` si falta). Es el único punto de retorno de la consolidación de gémelos del script 15 |
| `Empleados_Historico_Backup_20261127` | único registro de los empleados borrados por el script 55 |

**Acción mínima recomendada:** exportarlas a un archivo fuera de la BD y **entonces** evaluarlas. No
antes.

## Excluidas

Resumen de lo que **este plan nunca propone eliminar**, con el motivo:

| Excluida | Motivo |
|---|---|
| `Remapeo_Lotes` + 5 `*_Temp` | proceso activo protegido (§4) |
| 12 tablas de portal externo / Zoho | pertenecen a otro consumidor (§5) |
| `Vacaciones_ReporteExcel`, `Vacaciones_LedgerFinal`, `Vacaciones_ApiBuk` | en uso productivo (§6) |
| `Log_Impersonation` | `AGENTS.md` §4: solo su ciclo de vida |
| `Vacaciones_Periodos_Bak_20261114`, `Empleados_Historico_Backup_20261127` | respaldos (§7) |
| `Permisos`, `Positions`, `Roles`, `Users`, `UserRoles` | catálogo/servicio activo o sin verificar ([C3](07-consolidacion.md#c3--permissions-existe-pero-no-participa-de-la-autorización), [C4](07-consolidacion.md#c4--dos-modelos-de-identidad)) |
| `vw_Solicitudes_Vacaciones_Limpio` | dependencia crítica de C4 y de dueño externo |

---

## Tabla resumen de candidatos condicionados

| # | Objeto | Tipo | Precondición | Riesgo de la baja | Prioridad |
|---|---|---|---|---|---|
| 1 | Entidades EF zombi (`VacationPeriod`, `VacationMasterSnapshot`, `VacationMasterState`, `AuditDiscrepancy`) | **código** | separar VO de entidad en FIFO | medio (rompe motor si se hace mal) | **P1** |
| 2 | `Vacaciones_EstadoEmpleado` | tabla | 0 filas verificado | muy bajo | P2 |
| 3 | `Vacaciones_Movimientos_Auditoria` | tabla | 0 filas o exportado | bajo | P2 |
| 4 | `Vacaciones_Cierres` | tabla | 0 filas o reconstruible + C5 decidido | bajo | P3 |
| 5 | `Vacaciones_StgLote/_StgReporteExcel/_StgMapeoSolicitudes` | tablas | 0 filas + dueño del remapeo confirma | medio | P3 |
| 6 | `Positions`, `Users`, `UserRoles` | tablas | **solo** tras converger identidad (C4) | alto | P4 (fuera de alcance) |

Ninguna se ejecuta sin pasar por las puertas del [plan](10-plan-limpieza-progresivo.md).
