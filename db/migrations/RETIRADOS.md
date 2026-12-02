# Migraciones retiradas — no ejecutar

Registro de scripts que **se conservan por historial** pero que **no deben ejecutarse**. Cada uno es
idempotente por diseño, pero eso no lo hace inocuo: si se ejecuta hoy produce pérdida de datos o
referencias obsoletas.

> **Regla:** un script de esta lista no se borra ni se reescribe. Su contenido queda intacto en git y el
> archivo incorpora un aborto explícito (`THROW`). El historial de migraciones es un contrato: se
> documenta, no se reescribe.

## Lista roja

| # | Script | Estado | Fecha de retiro | Motivo | Reemplazo |
|---|---|---|---|---|---|
| 40 | `40_2026-11-24_drop_tablas_simplificacion.sql` | **RETIRADO — aborta con `THROW 51140`** | 2026-11-30 | Supersedido por la cadena 36/37/38: eliminaría tablas que la app **volvió a adoptar**. Destruiría 4.271 filas de C1 sin respaldo | `36`, `37`, `38` (libro de movimientos, borradores, staging de remapeo) |

## Detalle del script 40

**Qué eliminaría (8 tablas):**

| Tabla | ¿En uso? | Consecuencia real |
|---|---|---|
| `Vacaciones_ReporteExcel` (C1) | **Sí** | Rompe la importación de Base Maestra (`ReporteExcelImportService.cs:103`) y la consolidación C4 (`VacationLedgerConsolidatorService.cs:32,143`). Borra 4.271 filas |
| `Vacaciones_AsignacionBorrador` | **Sí** | Rompe borradores y preview (`VacationDraftService.cs:146-182`, `VacationPreviewService.cs:48`) |
| `Vacaciones_Cierres` | No | Sin efecto hoy; su baja se evalúa en la Fase 4 del plan |
| `Vacaciones_Movimientos_Auditoria` | No | Sin efecto hoy |
| `Vacaciones_EstadoEmpleado` | No | Sin efecto hoy |
| `Vacaciones_StgLote` / `_StgReporteExcel` / `_StgMapeoSolicitudes` | No | Se perdería el staging del asistente abandonado |

**Por qué no basta con «no ejecutarlo»:** un operador que «termine de aplicar las migraciones pendientes»
lo ejecutaría en orden. El `THROW` lo detiene antes de abrir la transacción.

**Evidencia completa:** `docs/database/13-decisiones-arquitectonicas.md` §5 y
`docs/database/06-riesgos.md` R2.

## Otros scripts que no deben ejecutarse todavía

No están «retirados» (son trabajo planificado), pero tampoco deben correrse sin aprobación explícita:

| Scripts | Motivo |
|---|---|
| `70`–`74` | Marcados «NO ejecutar todavía» en su propio encabezado: dependen de una decisión de negocio (Ceses y Liquidaciones / Zoho / portal externo) |
| `55` | `DELETE` masivo de `Empleados` con lista blanca de DNI; requiere backup verificado |
| `18`, `19`, `24`, `44` | Ya aplicados o destructivos por definición: no re-ejecutar |
| `db/queries/*.sql` | **No son migraciones.** Varias hacen `DELETE` físicos de movimientos. Nunca deben incluirse en un runner |

## Procedimiento para retirar un script en el futuro

1. Documentar aquí el número, motivo, evidencia y reemplazo.
2. Añadir al inicio del archivo un `;THROW <código>, '<mensaje>', 1;` con el código reservado (51140+).
3. Añadir el número a la lista roja de `LEEME.md`.
4. **No** borrar, mover ni reescribir el contenido: el historial debe seguir siendo auditable.
5. Si en el futuro se hace un baseline, los retirados **no** se incluyen en él.
