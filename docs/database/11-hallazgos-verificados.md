# 11 · Hallazgos verificados (plantilla)

> **Estado: pendiente de ejecución.** Este documento se completa ejecutando
> [`verificacion/`](verificacion/) contra la instancia real. Hasta entonces, la auditoría se apoya en
> evidencia estática y todo lo demás está marcado `Sin verificar`.
>
> **No borrar este archivo**: la [Fase 0](10-plan-limpieza-progresivo.md#fase-0--verificación-y-baseline-sin-cambios)
> del plan lo usa como entregable y las fases siguientes están bloqueadas por él.

## Cómo completarlo

1. Ejecutar los 7 scripts de [`verificacion/`](verificacion/README.md) en orden.
2. Guardar cada salida (`resultado_00.txt` … `resultado_06.txt`).
3. Rellenar las tablas de abajo con los valores reales.
4. Firmar la sección 6 (responsable técnico + dueño funcional).

## 1. Inventario real

| Métrica | Esperado por la auditoría | Real | Diferencia |
|---|---:|---:|---|
| Tablas (`sys.tables`, sin MS) | 74 | | |
| Vistas (`sys.views`, sin MS) | 1 | | |
| Procedimientos + funciones + triggers | 0 | | |
| Objetos presentes **no** inventariados | 0 | | |

## 2. Existencia de objetos clave

| Objeto | Esperado | Real | Conclusión |
|---|---|---|---|
| `Vacaciones_Periodos` | AUSENTE | | |
| `Vacaciones_MasterSnapshot` | AUSENTE | | |
| `Vacaciones_MasterState` | AUSENTE | | |
| `Auditoria_Discrepancias` | AUSENTE | | |
| `Vacaciones_ReporteExcel` (C1) | PRESENTE | | |
| `Vacaciones_AsignacionBorrador` | PRESENTE | | |
| `Vacaciones_Cierres` | PRESENTE | | |
| `Vacaciones_Movimientos_Auditoria` | PRESENTE | | |
| `Vacaciones_EstadoEmpleado` | DUDOSO | | |
| `Vacaciones_StgLote` / `_StgReporteExcel` / `_StgMapeoSolicitudes` | DUDOSO | | |
| `Positions` | DUDOSO | | |
| `Planificacion_Conciliacion_Log` | PRESENTE | | |
| `Remapeo_Lotes` + 5 `*_Temp` | PRESENTE | | |
| `Vacaciones_Periodos_Bak_20261114` | DUDOSO | | |
| `Empleados_Historico_Backup_20261127` | DUDOSO | | |
| `vw_Solicitudes_Vacaciones_Limpio` | PRESENTE | | |

## 3. Cierre de riesgos

| Riesgo | Se cierra con | Resultado | Estado final |
|---|---|---|---|
| [R1](06-riesgos.md#r1) entidades EF sobre tablas ausentes | `02` §2 | | |
| [R2](06-riesgos.md#r2) script 40 aplicado o no | `02` §3 | | |
| [R3](06-riesgos.md#r3) tabla de conciliación de planificación | `02` §4 | | |
| [R4](06-riesgos.md#r4) vista crítica | `00` §5-6, `03` §5-7 | | |
| [R6](06-riesgos.md#r6) `Positions` | `02` §1 | | |
| [R7](06-riesgos.md#r7) CHECK reales vs EF | `05` §4 | | |
| [R8](06-riesgos.md#r8) FK faltante en `EmpleadoPeriodos` | `04` §3-4 | | |
| [R10](06-riesgos.md#r10) `Empleados.MotivoCese` | `05` §2.3 | | |
| [R11](06-riesgos.md#r11) baseline | `00` completo + `00_baseline.sql` | | |

## 4. Conteos que habilitan (o bloquean) la Fase 4

| Tabla | Filas | ¿Puede evaluarse su baja? |
|---|---:|---|
| `Vacaciones_EstadoEmpleado` | | solo si 0 filas |
| `Vacaciones_Movimientos_Auditoria` | | solo si 0 filas o exportado |
| `Vacaciones_Cierres` | | solo si 0 filas o reconstruible |
| `Vacaciones_StgLote` / `_StgReporteExcel` / `_StgMapeoSolicitudes` | | solo si 0 filas + aprobación del dueño del remapeo |
| `Remapeo_Lotes` + 5 `*_Temp` | | **NO** — protegidas |

## 5. Deriva de esquema detectada

| Punto | Resultado real | Acción |
|---|---|---|
| Variante de `Vacaciones_LedgerFinal` (A de 18 / B de 19) | | |
| `Planificacion_Envios_Detalle.PlanUpdatedAt` (columna no mapeada) | | |
| Columnas retiradas que siguen presentes (`BukEmployeeID`, `SourceHash`, `LastChangedAt`, `Email`, `AppRole`, `PasswordHash`, `VacationTypeCode`, `TIPO`) | | |
| FK `is_not_trusted = 1` | | |
| Índices con 0 lecturas y uptime suficiente | | |
| Índices faltantes sugeridos por el optimizador | | |

## 6. Firmas

| Rol | Nombre | Fecha | Firma |
|---|---|---|---|
| Responsable técnico (DBA) | | | |
| Arquitectura | | | |
| Dueño funcional (RRHH) | | | |

> Sin las tres firmas, la Fase 1 del [plan](10-plan-limpieza-progresivo.md) no comienza.
