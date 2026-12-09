# 05 · Clasificación del ciclo de vida

Cada tabla recibe **una** categoría, un criterio verificable, una condición de salida y el dueño que
debe aprobar cualquier movimiento. La regla anti-falso-positivo es explícita: *no tener entidad EF, no
tener escrituras o tener pocas lecturas **no** convierte una tabla en obsoleta*.

## 1. Resumen

| Categoría | N.º | Tablas |
|---|---:|---|
| **Activa** | 41 | T01–T13, T17–T30, T33–T38, T43–T50 |
| **Preparada para implementación** | 12 | T61–T72 |
| **Staging o remapeo** | 9 | T51–T59 |
| **Histórica** | 5 | T14, T15, T31, T32, T60 |
| **Respaldo** | 2 | T73, T74 |
| **Obsoleta** | 4 | T39–T42 |
| **Sin verificar** | 1 | T16 |
| | **74** | |

Además: **V01** (`vw_Solicitudes_Vacaciones_Limpio`) → *Sin verificar* (objeto externo).

## 2. Activa (41)

**Criterio:** existe al menos un consumidor de producción que la lee o escribe (modo D, G o R de la
[matriz](04-matriz-codigo-tablas.md)), o un job programado la toca.

| Subgrupo | Tablas | Nota |
|---|---|---|
| Identidad y organización | T01 `Areas`, T02 `Cargos`, T03 `Cargos_Areas`, T04 `Companies`, T05 `Empleados`, T06 `Usuarios`, T07 `Usuarios_Roles`, T08 `Roles`, T09 `Permissions`, T10 `Portals`, T11 `PortalSections`, T12 `UserPortals`, T13 `Log_Impersonation` | `Permissions` **activa solo como catálogo**: no participa de RBAC |
| Integraciones | T17–T20 | |
| Organización laboral | T21 `EmpleadoPeriodos`, T22 `Vacaciones_Definitions` | |
| Solicitudes y planificación | T23–T27 | `T27` depende de un script marcado «no ejecutar» → [R3](06-riesgos.md#r3) |
| Libro v2 | T28 `Vacaciones_Movimientos`, T29 `Solicitud_Asignaciones`, T30 `Vacaciones_AsignacionBorrador` | |
| Cadena Excel | T33–T38 | `T33` está declarada eliminable por el script 40 → [R2](06-riesgos.md#r2) |
| Alertas e indicadores | T43–T46 | |
| MPAV | T47–T50 | |

**Condición de salida:** solo por decisión de producto (sustitución funcional), nunca por limpieza.

## 3. Preparada para implementación (12)

**Criterio:** creada por un script, con propósito declarado y **sin consumidor en este repositorio**;
pertenece a una iniciativa en curso (portal externo / ceses / Zoho).

| Tabla | Evidencia de "preparada" | Consumidor previsto |
|---|---|---|
| T61 `CesadoProceso` | script 56; `db/operaciones/ceses_backfill_expediente_clave.sql` | portal externo / ceses-liquidaciones |
| T62 `TrasladoActivos` | scripts 56, 58, 72 | espejo de Zoho `SOLICITUD_FINANZAS` (`appsettings.json:34`) |
| T63 `TrasladoActivosHistorial` | script 56 | historial público del traslado |
| T64 `ZohoSyncEstado` | scripts 56, 71 | cursor de sincronización |
| T65 `ZohoSyncLog` | scripts 56, 71 | bitácora de sync |
| T66 `PortalExternoAcceso` | scripts 56, 74 (**«NO ejecutar todavía»**) | acceso de un solo uso al portal externo |
| T67 `PortalExternoConsultaLog` | scripts 56, 74 | auditoría de consultas |
| T68 `ZohoKardex` | script 71 (**«NO ejecutar todavía»**) | kardex de activos TECN |
| T69 `ZohoKardexDetalle` | script 71 | equipos del kardex |
| T70 `ZohoKardexHistorial` | script 71 | eventos del kardex |
| T71 `CesadoProcesoActivos` | script 73 (**«NO ejecutar todavía»**) | activos verificados del cese |
| T72 `CesadoProcesoHistorial` | script 73 | historial del expediente |

**Condición de salida:** pasar a **Activa** cuando exista el módulo consumidor; a **Obsoleta** solo si la
iniciativa se cancela formalmente. **Nunca** por "no tener referencias hoy".

> Estas 12 tablas pueden incluso **no existir todavía**: los scripts 70–74 dicen literalmente
> «NO ejecutar todavía» y el 71/73 no se han aplicado. Su existencia se confirma con
> [`verificacion/02_existencia_objetos.sql`](verificacion/02_existencia_objetos.sql).

## 4. Staging o remapeo (9) — **PROTEGIDAS**

**Criterio:** almacén intermedio del proceso activo de reconstrucción y remapeo histórico.

| Tabla | Rol en el proceso | Script |
|---|---|---|
| T51 `Remapeo_Lotes` | cabecera y máquina de estados del lote | 47 |
| T52 `Vacaciones_Movimientos_Temp` | movimientos propuestos | 47 |
| T53 `Solicitud_Asignaciones_Temp` | asignaciones propuestas | 47 |
| T54 `Convenios_Acumulacion_Temp` | convenios en staging | 49 |
| T55 `Acuerdos_Compra_Temp` | compras en staging | 49 |
| T56 `Vacaciones_LedgerFinal_Temp` | ledger C4 en staging | 49 |
| T57 `Vacaciones_StgLote` | cabecera del asistente de importación | 31 |
| T58 `Vacaciones_StgReporteExcel` | filas crudas del asistente | 31/33 |
| T59 `Vacaciones_StgMapeoSolicitudes` | mapa solicitud↔empleado/periodo | 31 |

**Condición de salida (T51–T56):** únicamente cuando el remapeo haya cerrado, con **tres** evidencias:
(a) validación de consistencia (saldos oficiales = saldos recalculados), (b) estrategia de reversión
documentada y probada, (c) aprobación explícita del dueño del proceso. **No antes.**

T57–T59 son de un asistente distinto (script 31) que el flujo actual no usa; su retiro es posible tras
la misma validación, pero **no se propone en este plan** para no mezclar dos procesos.

## 5. Histórica (5)

**Criterio:** conserva hechos pasados o quedó superada por un modelo posterior; se mantiene por
trazabilidad pero ya no se escribe (o solo residualmente).

| Tabla | Por qué histórica | No es obsoleta porque |
|---|---|---|
| T14 `Users` | modelo de identidad anterior a Entra ID; `IUserSessionValidator.cs:9`: «datos legacy. Ya no autentica» | sigue leyéndose en `GET /api/users` y edilizándose en el catálogo `usuarios` |
| T15 `UserRoles` | puente del modelo anterior | `.Many(nameof(User.Roles))` sigue escribiéndolo desde Maestros |
| T31 `Vacaciones_Movimientos_Auditoria` | la acción `MarcarAcumulada` salió del flujo; la supervivencia quedó en `EsAcumulada` | puede contener rastro histórico de auditoría |
| T32 `Vacaciones_Cierres` | el rollover escribe movimientos `ReferenceType='Cierre'` (`VacationPeriodRollover.cs:104`), no filas aquí | puede contener cierres reales previos |
| T60 `Vacaciones_EstadoEmpleado` | modo Normal/Reconstrucción abandonado | creada y nunca usada; sin datos relevantes esperados |

**Condición de salida:** T14/T15 no salen mientras la UI de Maestros los use. T31/T32/T60 requieren
verificar que estén **vacías o solo con histórico** ([`verificacion/01`](verificacion/01_conteo_y_tamano.sql))
antes de cualquier propuesta.

## 6. Respaldo (2)

| Tabla | Origen | Condición de salida |
|---|---|---|
| T73 `Vacaciones_Periodos_Bak_20261114` | `SELECT * INTO` (script 15) | **es el escudo del script 19**: no se toca sin sustituirlo por un respaldo formal |
| T74 `Empleados_Historico_Backup_20261127` | `SELECT e.* INTO` (script 55) | conservar mientras no exista respaldo de BD verificable |

Ninguna se propone para eliminación: son el único punto de retorno de dos operaciones destructivas.

## 7. Obsoleta (4)

**Criterio:** sin consumidor **y** sin propósito futuro declarado **y** existencia verificable.

| Tabla | Por qué | Evidencia decisiva |
|---|---|---|
| T39 `Vacaciones_Periodos` | eliminada por el script 19 | `VacationAdminService.cs:128`: «ya no existen» |
| T40 `Vacaciones_MasterSnapshot` | eliminada por el script 19 | `VacationMasterCutoff.cs:6` |
| T41 `Vacaciones_MasterState` | eliminada por el script 19 | `VacationAdminService.cs:128`, `VacationMasterCutoff.cs:6` |
| T42 `Auditoria_Discrepancias` | eliminada por el script 19; la reemplaza `Vacaciones_Conciliacion` | `VacationAdminService.cs:311` |

> **Matiz importante:** estas tablas son **obsoletas como estructura**, pero sus **entidades EF siguen
> vivas** en `IbrDbContext`. Lo que hay que retirar no es la tabla (ya no está) sino el **mapeo**. Ver
> [R1](06-riesgos.md#r1) y [08](08-candidatos-eliminacion.md#3-mapeos-ef-huérfanos--retiro-de-código-no-de-tablas).

## 8. Sin verificar (1)

| Objeto | Qué falta | Consulta |
|---|---|---|
| T16 `Positions` | su **existencia**. `MaestrosCatalogRegistry.cs:145` dice que no existe, pero `Users.PositionID` tiene FK hacia ella y `GET /api/users` la usa en un `JOIN` | `verificacion/02` §3 |
| V01 `vw_Solicitudes_Vacaciones_Limpio` | su **definición** (columnas, filtros) y dueño | `verificacion/03` |

**Criterio de salida:** pasar a Obsoleta (si no existe) o a Activa-legacy (si existe) tras ejecutar la
verificación. No se propone ninguna acción antes.

## 9. Regla de decisión aplicada

```
¿Tiene consumidor de producción (D/G/R) o job?           → Activa
¿Tiene propósito declarado y fecha futura?               → Preparada
¿Es soporte del remapeo en curso?                        → Staging (protegida)
¿Conserva hechos pasados / modelo superado?              → Histórica
¿Es copia de otra tabla?                                 → Respaldo
¿Sin consumidor + sin propósito + existe?                → Obsoleta
¿La evidencia no alcanza?                                → Sin verificar
```

Ninguna tabla se clasificó como Obsoleta **solo** por no tener entidad EF: `Permissions`,
`PortalSections`, `Roles`, `Positions` y `Users` no tienen `db.X` y aun así son Activa/Sin verificar.
Ninguna se clasificó como Obsoleta **solo** por pocas lecturas: no se pudo medir lecturas.
