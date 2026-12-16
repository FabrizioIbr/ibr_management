# 15 — Diagnóstico y diseño de normalización definitiva de la base `ibr_management`

**Fecha:** 2026-12-14  
**Base:** `sqldb-ibrmanagement` (`sql-ibrmanagement-prod`)  
**Alcance:** diagnóstico y diseño exclusivamente **de solo lectura**. No se ejecutó `DROP`, `DELETE`, `ALTER`, `TRUNCATE`, `MERGE`, ni migraciones; no se crearon tablas, ramas ni worktrees; no se tocó el rediseño de Conciliación Vacacional en curso.

> Inventario técnico completo de las 101 tablas, columnas de tablas críticas, PK/FK/índices/CHECK y referencias por archivo: [`16-inventario-produccion-2026-12-14.md`](16-inventario-produccion-2026-12-14.md).

---

## 1. Resumen ejecutivo

1. **La base productiva tiene 101 tablas de usuario** y 1 vista de usuario (`dbo.vw_Solicitudes_Vacaciones_Limpio`); 0 procedimientos, 0 triggers y 0 funciones de usuario. El inventario está en el documento 16.
2. **El esquema EF declara 11 tablas que no existen en producción**: `Vacaciones_Conciliacion`, `Vacaciones_AsignacionBorrador`, `Vacaciones_ReporteExcel`, `Vacaciones_Movimientos_Auditoria`, `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState`, `Vacaciones_Periodos`, `Auditoria_Discrepancias`, `Users`, `UserRoles`, `Positions`. Varias siguen referenciadas por código vigente o servicios registrados en DI; es deuda **preexistente** al corte 100 y no se resuelve con esta limpieza.
3. **Candidatos residuales verificados:** 31 objetos (22 tablas `Backup_Corte20261214_*` + 9 tablas de apertura/reconstrucción/archivo). Suman **89,503 filas**, **35.37 MB reservados / 33.95 MB usados**, equivalente al **57 %** de los 62.08 MB reservados por tablas.
4. **No hay dependencias SQL** de vistas, procedimientos, funciones ni triggers sobre los candidatos. La única vista de usuario depende solo de `Solicitudes_Vacaciones` y `Empleados`.
5. **Las tablas de apertura/reconstrucción no tienen consumidores en runtime**: `Remapeo_Lotes`, las 5 tablas `*_Temp` y `Vacaciones_Apertura_Reemplazos` solo son usadas por `VacationOpeningStagingWriter` / `VacationOpeningPromotionService` (registrados en `DependencyInjection.cs:271-274`, sin controlador, job ni página que los invoque) y por la herramienta histórica `tools/historico/Ibr.OpeningSimulation`.
6. **Consolidación NO es residual ni experimental.** `Vacaciones_Consolidacion_Seguimiento` (67 filas: 26 `Validated`, 35 `PendingEvidence`, 6 `EvidenceConflict`) y `Vacaciones_Consolidacion_Evidencia` (584 filas) se escriben y leen por el job `vacation-consolidation` (EndpointID 11) y por `OfficialV2PlanningLedgerReader`; `Vacaciones_Cierres` (1,216 filas) también es operativa. **Se conservan.**
7. **El corte 100 y la reproyección oficial no dependen de los candidatos.** El lector oficial (`OfficialV2PlanningLedgerReader`), la reproyección (`VacationOfficialLedgerProjection`) y la sincronización Buk usan `Empleados`, `EmpleadoPeriodos`, `Vacaciones_Definitions`, `Vacaciones_ApiBuk`, `Solicitudes_Vacaciones`, `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_LedgerFinal`, `Vacaciones_Cierres` y `Vacaciones_Consolidacion_*`; no usan Tablas Temp, Remapeo, Reemplazos, Históricos ni Backup.
8. **`Vacaciones_LedgerFinal` está contablemente consistente con el motor oficial** (955 colaboradores, 2,290 filas vigentes, saldo total **17,120.3323**, 0 duplicados vigentes por `(EmployeeID, Periodo, Tipo)`). Su proyección no debe recalcularse con una fórmula SQL alternativa: hay 6 filas donde una fórmula simplificada no coincide porque el motor incluye `Traspasos`, `VencidasRecibidas` y convenios. Se preservan las columnas de la proyección oficial.
9. **Hay dos columnas claramente consolidables en `LedgerFinal`**, pero ninguna se elimina en esta etapa:
   - `EarningPeriodId` es alias exacto de `Periodo` (0 diferencias en 2,290 filas); candidato a fusión en `Periodo` tras adaptar lectores.
   - `LoteOrigen` solo tiene 45 filas con valor `1` y su único consumidor es el flujo C1/conciliación legado; candidato a eliminación tras retirar ese flujo (no antes, porque `AuditarEmpleadoContraC4Async` lo lee).
10. **En `Vacaciones_Movimientos` no se identifican columnas eliminables.** `Periodo` y `EarningPeriodId` no son duplicados (604 filas vigentes difieren y 904 filas legacy tienen `EarningPeriodId` nulo); se mantienen y se documenta su semántica. Las columnas de trazabilidad (`PostingKey`, `SourceSystem`, `SourceRecordKey`, `SourceHash`, `OpeningRunId`, `Confianza`, `EstadoRevision`, `ReversalOfMovementId`) tienen uso y se conservan.
11. **Recomendación:** archivar externamente y retirar del esquema operativo los 31 candidatos en una fase controlada; retirar antes el código muerto de apertura/staging y el flujo C1/Excel obsoleto; no tocar `Vacaciones_Consolidacion_*`, `Vacaciones_Cierres`, ni los archivos del rediseño de Conciliación en curso.

---

## 2. Método y evidencias

- Consultas de solo lectura vía `Microsoft.Data.SqlClient` con token de Azure CLI (`az account get-access-token`), sobre `sys.*`, `sys.dm_db_index_usage_stats`, y `COUNT_BIG(*)` real por tabla (los metadatos de partición sobrecontaban tablas con múltiples allocation units; p. ej. `Cargos`: 432 reales vs 1,296 en particiones).
- Inventario de columnas, PK, FK, índices, CHECK, defaults, módulos SQL y dependencias (`sys.sql_expression_dependencies`).
- Lectura de `src/`, `tests/`, `tools/`, `db/` y `docs/`; matriz de referencias por tabla en `16-inventario-produccion-2026-12-14.md`.
- Verificación de integridad: 0 huérfanos en las relaciones de vacaciones; ninguna FK deshabilitada; 1 FK no confiable (`FK_Empleados_BossMap`, `is_not_trusted = 1`); 0 CHECK deshabilitados.

Datos de producción relevantes:

| Indicador | Valor |
|---|---:|
| Tablas de usuario | 101 |
| Vistas de usuario | 1 (`vw_Solicitudes_Vacaciones_Limpio`) |
| Filas totales exactas | 136,328 |
| Reservado en tablas | 62.08 MB |
| Usado en tablas | 56.67 MB |
| Data file / Log file | 176 MB / 152 MB |
| `Vacaciones_LedgerFinal` vigentes | 2,290 filas; 955 colaboradores; saldo 17,120.3323 |
| `Vacaciones_Movimientos` | 15,380 (14,374 vigentes; 1,006 anuladas) |
| `Vacaciones_Consolidacion_Seguimiento` | 67 (26 `Validated`, 35 `PendingEvidence`, 6 `EvidenceConflict`) |
| `Vacaciones_Consolidacion_Evidencia` | 584 |
| `Vacaciones_Cierres` | 1,216 |
| `Vacaciones_ApiBuk` | 2,616 |

---

## 3. Inventario y clasificación

### 3.1 Resumen por clasificación

| Clasificación | Cantidad | Decisión |
|---|---:|---|
| Operativa indispensable / auditoría indispensable / implementada sin uso / otro módulo | 70 | Conservar |
| Respaldo (`Backup_Corte20261214_*`) | 22 | Archivar externo y eliminar de BD operativa |
| Temporal de reconstrucción | 7 | Archivar externo y eliminar (una ya con 0 filas) |
| Histórica no operativa | 2 | Archivar externo y eliminar |
| Total | 101 | |

### 3.2 Tablas que se conservan y por qué (no son residuales)

- **Núcleo del libro y proyección oficial:** `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_LedgerFinal`, `Vacaciones_Cierres`, `Vacaciones_ApiBuk`, `Acuerdos_Compra`, `Convenios_Acumulacion`, `Vacaciones_Definitions`, `Solicitudes_Vacaciones`, `EmpleadoPeriodos`, `Empleados`.
- **Consolidación y convalidación (activas):** `Vacaciones_Consolidacion_Seguimiento`, `Vacaciones_Consolidacion_Evidencia`. Evidencia: `DependencyInjection.cs:228-230,240`; `BukVacationConsolidationJob.cs:9-13`; `VacationConsolidationOrchestrator.cs:15-...`; `VacationSyncService.cs:358-431,721-758,1257-1318`; `OfficialV2PlanningLedgerReader.cs:95-104`; EndpointID 11 (`vacation-consolidation`) activo y ejecutado el 2026-12-14 12:00 UTC (`IntegrationRuns` RunID 169).
- **Fraccionamiento 7-8-15:** `Vacaciones_Fraccionamiento_Politica` (385), `Vacaciones_Fraccionamiento_Atribucion` (3) y sus tablas de historial temporal (0 y 13 filas, versionado por sistema). Creadas y vigentes por migración 89; no se retiran sin desactivar `SYSTEM_VERSIONING`.
- **Auditoría del corte/incorporación histórica:** `Remuneraciones_Historico_Auditoria` (455 filas: 252 `DERECHO`, 3 `COMPENSACION`, 136 `Acumulacion`, 64 `Compra`) se conserva para trazabilidad del corte 100 y de `tools/historico/Ibr.HistoricalIncorporationRunner` (`Program.cs:186`).
- **Planificación/comunicación/indicadores/alertas/MPAV/notificaciones:** tablas con 0 filas actuales no se declaran obsoletas; tienen código, esquema y flujo implementado o reservado. Se conservan fuera del alcance de esta limpieza.
- **Otros módulos (ceses, Zoho, portal externo):** 12 tablas con datos y código activo; no se tocan.
- **Seguridad/maestros/integraciones:** se conservan; `Log_Impersonation` no se toca (regla AGENTS.md §4).

### 3.3 Matriz definitiva de candidatos

Leyenda de decisión: **Archivar** = exportar fuera del esquema operativo antes de eliminar; **Eliminar** = retirar de la BD operativa tras la exportación y el retiro de código; **Conservar** = permanece en la BD operativa.

| Tabla(s) | Clasificación | Decisión | Justificación funcional y evidencia | Dependencias actuales | Código a retirar/adaptar | Impacto reproyección oficial / sync Buk | Recuperación |
|---|---|---|---|---|---|---|---|
| `Backup_Corte20261214_*` (22 tablas, ver lista exacta) | Respaldo | **Archivar + eliminar** | Copias físicas creadas por el script 100 el 2026-12-14 16:12:21-23. Estado: 48,437 filas, 15.61 MB. Solo tuvieron lecturas de validación (16:21); sin escrituras posteriores (excepto Manifest). No son fuente de ningún proceso. | Sin FK, sin índices, sin módulos SQL, 0 referencias en `src/`/`tests/`/`tools/`. | Ninguno en runtime. Retirar su creación del procedimiento operativo futuro; el script 100 queda como histórico. | **Nulo** en reproyección y sync Buk; no son leídas. | Paquete externo (export + manifest SHA-256) + backup completo; restauración probada. |
| `Remapeo_Lotes` | Temporal de reconstrucción | **Archivar + eliminar** | 2,647 filas: 846 `Descartado` + 846 `Promovido` (apertura 846/847) + 955 `Validado` (`Corte20261214`). Es cabecera de staging de apertura; su uso vigente de negocio es solo historia de reconstrucción. 1.26 MB. | FK hacia `Empleados`; inbound FK desde las 5 tablas `*_Temp`; sin módulos SQL; referencias solo en `VacationOpeningStagingWriter` y `VacationOpeningPromotionService` (`src` 11 líneas; tests 21). | Retirar `IVacationOpeningStagingWriter`/`PromotionService` del runtime (`DependencyInjection.cs:271-274`) y archivar `tools/historico/Ibr.OpeningSimulation` (usa `PromotionService` y `StagingWriter` en `Program.cs:27,131,427`). | **Nulo**; ni el lector oficial ni la sync Buk lo consultan. | Exportar CSV/Parquet + DDL; incluye la foto de corte; restaurar en BD aislada si se necesitara. |
| `Vacaciones_Movimientos_Temp` | Temporal de reconstrucción | **Archivar + eliminar** | 21,523 filas, 12.32 MB. Contiene fotos de apertura 846/847 (7,149 filas, coincidente con `Backup_Corte...Movimientos_Temp`) + foto post-corte 2026-12-14 (14,374 filas, coincide con movimientos vigentes). 888 empleados. | FK a `Empleados` y `Remapeo_Lotes`; inbound FK desde `Solicitud_Asignaciones_Temp`, `Convenios_Acumulacion_Temp`, `Acuerdos_Compra_Temp`; sin módulos SQL; solo servicios de apertura. | Igual que `Remapeo_Lotes`. | **Nulo** en reproyección/sync Buk. | Exportar completo antes de eliminar; conservar en el mismo paquete que el corte 100. |
| `Vacaciones_LedgerFinal_Temp` | Temporal de reconstrucción | **Archivar + eliminar** | 6,515 filas, 2.88 MB. Fotos 846/847 (`Borrador` 4,226 = backup) + foto post-corte (`Revisado` 2,087 + `OpeningRunId NULL` 202). 955 empleados. | FK a `Empleados` y `Remapeo_Lotes`; sin módulos SQL; solo servicios de apertura. | Igual que `Remapeo_Lotes`. | **Nulo**; el lector oficial lee `Vacaciones_LedgerFinal`, no `_Temp`. | Exportar completo; recuperable para auditoría del corte. |
| `Solicitud_Asignaciones_Temp` | Temporal de reconstrucción | **Archivar + eliminar** | 921 filas, 0.32 MB; 489 lotes; 226 empleados; asignaciones de la reconstrucción. | FK a `Remapeo_Lotes`, `Vacaciones_Movimientos_Temp`, `Solicitudes_Vacaciones`; sin módulos SQL; solo servicios de apertura. | Igual que `Remapeo_Lotes`. | **Nulo**. | Exportar completo. |
| `Convenios_Acumulacion_Temp` | Temporal de reconstrucción | **Archivar + eliminar** | 45 filas, 0.07 MB; 21 empleados; staging de convenios. | FK a `Remapeo_Lotes`, `Vacaciones_Movimientos_Temp`, `Empleados`; sin módulos SQL; solo servicios de apertura. | Igual que `Remapeo_Lotes`. | **Nulo**. | Exportar completo. |
| `Acuerdos_Compra_Temp` | Temporal de reconstrucción | **Archivar + eliminar** | 64 filas, 0.07 MB; 31 empleados; staging de compras. | FK a `Remapeo_Lotes`, `Vacaciones_Movimientos_Temp`, `Empleados`; sin módulos SQL; solo servicios de apertura. | Igual que `Remapeo_Lotes`. | **Nulo**. | Exportar completo. |
| `Vacaciones_Apertura_Reemplazos` | Temporal de reconstrucción | **Eliminar tras retirar código** | 0 filas. Trazabilidad de rollback de promoción de apertura; su último uso corresponde a aperturas históricas; el rollback 847 ya fue cerrado y archivado. | Referenciada únicamente por `VacationOpeningPromotionService.cs` (`src` 7 líneas; tests 3; sin módulos SQL). | Retirar `VacationOpeningPromotionService` del runtime y la herramienta histórica asociada. | **Nulo**. | 0 filas; backup del corte → tabla vacía. |
| `Vacaciones_Apertura_Reemplazos_Historico` | Histórica no operativa | **Archivar + eliminar** | 5,099 filas (847 `OpeningRunId`: 4,204 `Ledger` + 895 `Movimiento`; `MotivoArchivo = APERTURA_847`; archivado 2026-12-06). 0.70 MB. Copia idéntica en `Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico` (5,099). | Sin FK; sin módulos SQL; 0 referencias en `src/`/`tests/`/`tools/`. | Ninguno. | **Nulo**. | Exportación externa + backup corte; no necesaria en operación. |
| `Vacaciones_LedgerFinal_Historico` | Histórica no operativa | **Archivar + eliminar** | 4,252 filas (4,204 `DEPURACION_847`, 23 `DEPURACION_847` con run 847, 25 `DEPURACION_REMANENTES_25`); archivado 2026-12-06. 2.07 MB. Copia idéntica en `Backup_Corte20261214_Vacaciones_LedgerFinal_Historico` (4,252). | Sin FK; sin módulos SQL; 0 referencias en `src/`. | Ninguno. | **Nulo**. | Exportación externa + backup corte. |

Lista exacta de las 22 tablas de respaldo a archivar/eliminar:

```text
Backup_Corte20261214_Acuerdos_Compra
Backup_Corte20261214_Acuerdos_Compra_Temp
Backup_Corte20261214_Convenios_Acumulacion
Backup_Corte20261214_Convenios_Acumulacion_Temp
Backup_Corte20261214_Manifest
Backup_Corte20261214_Planificacion_Vacaciones
Backup_Corte20261214_Remapeo_Lotes
Backup_Corte20261214_Solicitud_Asignaciones
Backup_Corte20261214_Solicitud_Asignaciones_Temp
Backup_Corte20261214_Solicitudes_Vacaciones
Backup_Corte20261214_Vacaciones_Apertura_Reemplazos
Backup_Corte20261214_Vacaciones_Apertura_Reemplazos_Historico
Backup_Corte20261214_Vacaciones_ApiBuk
Backup_Corte20261214_Vacaciones_Cierres
Backup_Corte20261214_Vacaciones_Consolidacion_Evidencia
Backup_Corte20261214_Vacaciones_Consolidacion_Seguimiento
Backup_Corte20261214_Vacaciones_Definitions
Backup_Corte20261214_Vacaciones_LedgerFinal
Backup_Corte20261214_Vacaciones_LedgerFinal_Historico
Backup_Corte20261214_Vacaciones_LedgerFinal_Temp
Backup_Corte20261214_Vacaciones_Movimientos
Backup_Corte20261214_Vacaciones_Movimientos_Temp
```

### 3.4 Orden de dependencias para el retiro futuro

```text
Vacaciones_Apertura_Reemplazos_Historico
Vacaciones_LedgerFinal_Historico
Backup_Corte20261214_* (22)
Acuerdos_Compra_Temp
Convenios_Acumulacion_Temp
Solicitud_Asignaciones_Temp
Vacaciones_LedgerFinal_Temp
Vacaciones_Movimientos_Temp
Remapeo_Lotes
Vacaciones_Apertura_Reemplazos
```

Las primeras 24 no tienen FK. Las cinco `*_Temp` deben retirarse antes de `Remapeo_Lotes` (o deshabilitar sus FK dentro de la misma transacción). No hay objetos SQL programables que dependan de ellas.

---

## 4. Auditoría de `Vacaciones_LedgerFinal`

### 4.1 Perfil de datos (2,290 filas, todas `EsVigente = 1`)

- 955 colaboradores y 955 `VinculoLaboralId` distintos; 14 períodos distintos (`2013-2014` a `2026-2027`).
- `Tipo`: `Legales` 1,348 filas; `Legales_Vencidas` 942; `Legales_Acumuladas` 0.
- `OpeningRunId`: `847` en 2,087 filas; `NULL` en 203. `LoteOrigen`: `1` en 45 filas; `NULL` en 2,245. `Confianza`: `Alta` 1,431; `Media` 671; `Baja` 2; `NULL` 186.
- `Periodo = EarningPeriodId` en las 2,290 filas (0 diferencias). `VinculoLaboralId` y `EarningPeriodId` nunca nulos/vacíos.
- `InicioPeriodo`, `FinPeriodo`, `MaximoGoce`: 2 filas con fechas nulas; 6 filas con etiqueta de período que no empieza por el año de `InicioPeriodo` (casos de borde contractuales existentes).
- Columnas con valores no nulos: `Ganadas` (37,795.9023), `Tomadas` (30,786.0000), `Compensadas` (767.0000), `Adelantadas` (22.0000), `Vencidas` (0.0000), `Truncas` (10,928.4400), `Acumuladas` (15.0000), `SaldoPendiente` (17,120.3323), `ReservasAprobadas` (44.8334), `Suspense` (0.0000).
- **No** se recalcula `SaldoPendiente` con SQL: 4 filas `Legales` y 2 `Legales_Vencidas` no coinciden con la fórmula simplificada `Ganadas - Tomadas - Compensadas [± Vencidas] + Truncas/Acumuladas`; el motor oficial incorpora `Traspasos`, `VencidasRecibidas` y efectos de convenio/Acumuladas (ver `VacationLedgerProjector.cs:487-530`). La autoridad es el motor oficial y su reproyección.

### 4.2 Matriz de columnas de `Vacaciones_LedgerFinal`

| Columna | Semántica actual | Uso / evidencia | Clasificación | Disposición propuesta |
|---|---|---|---|---|
| `LedgerID` | PK identity | PK; referenciada por `Solicitud_Asignaciones` no (usa Movimiento); `Indicadores_Ciclo_Necesidad_Detalle.LedgerID` FK y `Vacaciones_Apertura_Reemplazos.LedgerID` | Clave técnica | **Conservar** |
| `EmployeeID` | Colaborador | FK `FK_Ledger_Empleados`; usado en todo el portal | Identidad | **Conservar** |
| `Periodo` | Período contractual (etiqueta `YYYY-YYYY`) | Parte de la clave única vigente `UX_Ledger_Empleado_Periodo_Tipo`; `OfficialV2PlanningLedgerReader` lo usa como período de la proyección | Identidad contractual | **Conservar como canónico** |
| `InicioPeriodo` | Inicio del período de devengo | `PeriodStartDate` en entidad; usado por `VacationPolicyResolver`, `VacationRightRecognition`, `VacationSyncService`, UI | Fecha contractual/de devengo | **Conservar** |
| `FinPeriodo` | Fin del período de devengo | `PeriodEndDate`; usado por reglas de derecho y fechas | Fecha contractual/de devengo | **Conservar** |
| `MaximoGoce` | Límite máximo de goce | `MaxUseDate`; usado por alertas, planificación y proyección | Fecha contractual/de goce | **Conservar** |
| `Tipo` | Bolsa: `Legales` / `Legales_Vencidas` (CHECK admite además `Legales_Acumuladas`) | Parte de clave única; impacta fórmula contable y FIFO; `VacationLedgerCategory` | Identidad contable (bolsa) | **Conservar**; no fusionar bolsas con impacto contable |
| `Ganadas` | Derecho adquirido del período | Proyectado por `VacationLedgerProjector`; usado por FIFO, UI, alertas, indicadores | Proyección contable | **Conservar** (materializada; no fuente primaria) |
| `Tomadas` | Días utilizados | Proyectado; usado por FIFO y UI | Proyección contable | **Conservar** |
| `Compensadas` | Días compensados por acuerdo/compra según semántica del motor | Proyectado; usado por `VacationFractionationEngine`, `VacationLedgerProjector`, UI | Proyección contable | **Conservar** |
| `Adelantadas` | Días consumidos por adelantado (clasificación de goce) | Proyectado; 22 días en 4 filas; usado por FIFO/alertas; no se suma como descuento adicional en la fórmula simplificada | Proyección contable | **Conservar** |
| `Vencidas` | Días vencidos del período | Proyectado; 0 en producción; contrato de fórmula `Legales` | Proyección contable | **Conservar** (valor 0 no implica columna obsoleta) |
| `Truncas` | Truncas reconocidas | Proyectado; 887 filas con valor; leído por `OfficialV2PlanningLedgerReader` como compatibilidad | Proyección contable | **Conservar** |
| `Acumuladas` | Días acumulados por convenio/protección | Proyectado; 2 filas con valor; usado por FIFO y convenios | Proyección contable | **Conservar** |
| `SaldoPendiente` | Saldo pendiente | Derivado de la proyección oficial (`VacationLedgerAccounts`/`VacationLedgerProjector`, incluye Traspasos/VencidasRecibidas); leído por UI/FIFO/indicadores | Derivada / proyección | **Conservar** como columna materializada; **no** recalcular con fórmula SQL propia |
| `LoteOrigen` | Lote de importación C1 legado | 2,245 nulos; 45 con `1`; solo `VacationLedgerConsolidatorService.cs:278` y `AuditarEmpleadoContraC4Async`; `ReporteExcel` ausente y flujo C1 retirado (MasterDataController devuelve 410) | Obsoleta / legado C1 | **Candidata a eliminar** tras retirar C1/consolidación legada; conservar mientras exista `AuditarEmpleadoContraC4Async` |
| `CalculadoEl` | Marca UTC del cálculo | `CalculatedAt`; actualizado en proyección/edición manual; usado por UI/auditoría | Auditoría | **Conservar** |
| `EsVigente` | Versión vigente de la fila | Filtro del índice único parcial; `IsCurrent` en 34 archivos; todas las filas actuales son vigentes | Control de versión / auditoría | **Conservar** |
| `VinculoLaboralId` | Vínculo laboral canónico (`BUK:{EmployeeID}:{HireDate}`) | 955 valores distintos; usado por 76 archivos, lector oficial, fraccionamiento, consolidación, UI | Identidad contractual | **Conservar**; candidato a endurecer a NOT NULL en fase posterior |
| `EarningPeriodId` | Período de devengo | 304 usos en 59 archivos; **idéntico a `Periodo` en el 100 % de las filas** | Identidad duplicada en esta tabla | **Fusionar en `Periodo` (condicionado)**; alta superficie de cambio, diferir a fase posterior a la limpieza de tablas |
| `OpeningRunId` | Corrida de apertura que originó la fila | 2,087 filas con `847`; usado por lector oficial (`OfficialV2PlanningLedgerReader.cs:267`) y `Ibr.VacationRegularizationAudit/Program.cs:181-188`; trazabilidad del corte 100 | Auditoría / procedencia | **Conservar** como trazabilidad nullable; no usar para nuevos cálculos |
| `ReservasAprobadas` | Reservas aprobadas de planificación | 8 filas con valor; usado por `VacationLedgerAccounts`, `VacationOpeningFifoCorrection`, lector de planificación | Proyección/planificación | **Conservar** |
| `Suspense` | Días en suspense por compensación sin período | Todas las filas actuales en 0; componentes de `VacationLedgerAccounts`/`VacationManagementService`/proyección oficial lo usan; el script 100 lo preservó explícitamente | Contable / auditoría | **Conservar**; no eliminar por estar en 0 |
| `Confianza` | Confianza de la evidencia de apertura (`Alta`/`Media`/`Baja`) | Usado por `OfficialV2PlanningLedgerReader` para bloquear por `Confianza == Baja` y por planificación/alertas | Calidad / auditoría | **Conservar** |

**Estructura definitiva propuesta para `Vacaciones_LedgerFinal` (sin romper nombres físicos ni crear otra fórmula):**

1. **Identidad:** `EmployeeID`, `VinculoLaboralId`, `Periodo` (canónico; `EarningPeriodId` se fusiona aquí cuando se adapte el código), `Tipo`.
2. **Fechas contractuales:** `InicioPeriodo` (inicio devengo), `FinPeriodo` (fin devengo), `MaximoGoce` (límite de goce). No se añade `InicioGoce` ni fórmula alternativa; el motor conserva su convención actual.
3. **Proyección contable:** `Ganadas` (derecho adquirido), `Truncas`, `Acumuladas`, `Tomadas` (utilizados), `Adelantadas`, `Compensadas`, `Vencidas`, `ReservasAprobadas`, `Suspense`, `SaldoPendiente` (derivado del motor). Los días comprados siguen en su fuente `Acuerdos_Compra` (no se duplica una segunda fuente en el ledger; el motor los refleja en las columnas que correspondan).
4. **Trazabilidad/auditoría:** `OpeningRunId`, `Confianza`, `CalculadoEl`, `EsVigente`. `LoteOrigen` se retira tras el cierre del legado C1/conciliación.

---

## 5. Auditoría de `Vacaciones_Movimientos`

Perfil: 15,380 filas; 14,374 vigentes; 1,006 anulados; rango de fechas 2013-08-09 a 2028-11-30; creado entre 2026-11-26 y 2026-12-14.

| Columna | Semántica / datos | Uso y evidencia | Disposición |
|---|---|---|---|
| `MovimientoID` | PK identity | FKs de `Solicitud_Asignaciones`, `Vacaciones_Cierres`, `Acuerdos_Compra`, `Convenios_Acumulacion`, `Vacaciones_Apertura_Reemplazos_Historico` | **Conservar** |
| `EmployeeID` | Colaborador | FK `FK_Mov_Empleados`; 166 archivos | **Conservar** |
| `TipoMovimiento` | Tipo de asiento (9 valores en prod: `Truncas`, `Ajuste`, `Goce`, `Ganadas`, `Tomadas`, `Vencidas`, `Devengo`, `Traspaso`, `Compensacion`) | CHECK `CK_Mov_Tipo`; motor y lector oficial | **Conservar** |
| `Bolsa` | Bolsa del asiento; 599 nulas (Goces repartidos en asignaciones) | Usada por proyección/FIFO; CHECK `CK_Mov_Bolsa` | **Conservar** |
| `Periodo` | Período contractual de la bolsa/asignación | 599 nulas/vacías; usado por proyección, asignaciones y UI | **Conservar** |
| `Fecha` | Fecha de negocio | Usada por reglas/alertas/indicadores | **Conservar** |
| `Dias` | Días con signo (DECIMAL(12,4)) | Núcleo contable; CHECK no cero | **Conservar** |
| `ReferenciaTipo` / `ReferenciaID` | Origen (`Manual`, `Apertura`, `Corte`, `Solicitud`, `Cierre`; 5 valores) | Usado por proyección, FIFO y regularización; índices | **Conservar** |
| `Motivo` | Motivo/descripción (56 valores distintos; 93 nulas) | Trazabilidad operativa; usado por servicios/UI | **Conservar** |
| `Estado` | `Vigente` / `Anulado` | CHECK; todas las consultas oficiales filtran `Vigente` | **Conservar** |
| `CreadoPor` / `CreadoEl` | Auditoría de creación (UTC) | `Calculated`/auditoría | **Conservar** |
| `AnuladoPor` / `AnuladoEl` / `MotivoAnulacion` | Auditoría de anulación; 1,006 anulados con motivo | CHECK `CK_Mov_Anulacion`; movimientos nunca se borran | **Conservar** |
| `EsAcumulada` | Etiqueta de vencida no indemnizada; 0 filas con `1` en prod | Usada por `VacationLedgerProjector`, contratos y pruebas; no se declara obsoleta por ser 0 | **Conservar** |
| `MovimientoAnteriorID` | Goce reemplazado; 68 filas con valor | FK autorreferente; reasignaciones FIFO y regularización | **Conservar** |
| `VinculoLaboralId` | Vínculo laboral; 904 filas nulas (legacy) | 76 archivos; lector oficial resuelve vínculos legados desde período + EmpleadoPeriodos | **Conservar**; validar/backfill legacy solo con decisión de negocio |
| `EarningPeriodId` | Período de devengo; 904 nulas; 604 filas vigentes difieren de `Periodo` | Semántica distinta a `Periodo` (período de devengo vs período de bolsa/asignación); lector oficial y servicios V2 lo usan | **Conservar**; no fusionar con `Periodo` en Movimientos |
| `PostingKey` | Clave idempotente; 14,360 vigentes con valor; 14 vigentes sin valor (legacy) | Índice único filtrado `UX_Mov_PostingKey`; proyección/regularización | **Conservar** |
| `ReversalOfMovementId` | Contrapartida; 1,478 filas con valor | FK autorreferente; índice único filtrado `UX_Mov_Reverso`; motor de reversos | **Conservar** |
| `SourceSystem` / `SourceRecordKey` / `SourceHash` | Origen y huella (`BUK`, `Opening`, `IBR`, `Historico`, `Regulacion`, `NULL`); `SourceHash` nulo en 12,017 filas (mayormente no-apertura) | Trazabilidad y reproducibilidad de apertura/histórico; usado por proyección y regularización | **Conservar**; `SourceHash` nullable documentado |
| `OpeningRunId` | Corrida de apertura (`847` en 6,582 filas) | `BukVacationLedgerPostingService.cs:98-111` evita republicar goces cubiertos por apertura; lector/regularización | **Conservar** como trazabilidad |
| `Confianza` | Confianza de evidencia de apertura (6,620 filas) | `VacationOpeningReviewPolicy`, lector oficial | **Conservar** |
| `EstadoRevision` | Estado de revisión (`Aprobado` en 6,656 filas; nulo resto) | Bloqueo de revisión en lector oficial; `VacationOpeningReviewPolicy` | **Conservar** |

**Conclusión de columnas de Movimientos:** no hay columnas candidatas a eliminar o fusionar. Se recomienda en una fase posterior, y solo con regla de negocio aprobada, evaluar completar `VinculoLaboralId`/`EarningPeriodId`/`Periodo` en las 904 filas legacy y reducir la mezcla de nulos; no hacerlo en esta etapa ni con una fórmula alternativa.

---

## 6. Normalización general: hallazgos y pendientes

1. **Desalineación modelo EF ↔ producción (11 tablas ausentes):**
   - `Vacaciones_ReporteExcel`: flujos C1 retirados (`MasterDataController` devuelve **410 Gone** en todas sus rutas; `BaseMaestra.razor` redirige). `ReporteExcelImportService` y `VacationLedgerConsolidatorService.AuditarDescuadresAsync` siguen registrados y contienen código C1 sobre una tabla inexistente → **obsoletos; retirar**.
   - `Vacaciones_Conciliacion`: usada por `VacationLedgerConsolidatorService.AuditarEmpleadoContraC4Async`, `RemuneracionesWorkbenchService` (sync/conciliación/eliminar auditoría) y endpoints de `RemuneracionesController`. Ausente en producción; **bloqueante funcional** si se invoca. Está entrelazada con el rediseño de Conciliación en curso: **no tocar en esta fase**.
   - `Vacaciones_AsignacionBorrador`: usada por `VacationDraftService`, `VacationDraftsController` y UI `RemuneracionesSaldos.razor`; ausente en producción. Decidir con producto si se restaura tabla o se retira borrador; **no recrear silenciosamente**.
   - `Vacaciones_Movimientos_Auditoria`, `Vacaciones_MasterSnapshot`, `Vacaciones_MasterState`, `Vacaciones_Periodos`, `Auditoria_Discrepancias`: obsoletas/zombis, solo configuración EF y comentarios; retirar entidades/configuraciones.
   - `Users`, `UserRoles`, `Positions`: legado de identidad no presente en producción; `Position` está neutralizado con sonda defensiva; `UsersController`/`UserService` dependen del modelo ausente. Fuera de la prioridad de Vacaciones; incluir en limpieza general coordinada.
2. **Tablas productivas sin mapeo EF:** las 31 candidatas residuales más `Usuarios_Roles`, historiales de fraccionamiento (versionado por sistema), `Notificaciones_Log` y `Portal_Notificaciones`. Estas últimas cuatro se conservan; las 31 candidatas se retiran tras archivo externo.
3. **Columnas redundantes/obsoletas identificadas:** `Vacaciones_LedgerFinal.EarningPeriodId` (alias exacto de `Periodo`, fusión condicionada) y `Vacaciones_LedgerFinal.LoteOrigen` (legado C1, eliminación condicionada); todas las columnas de los candidatos desaparecen con la tabla. En `Vacaciones_Movimientos` no hay eliminaciones recomendadas.
4. **Integridad y restricciones:** ningún huérfano en relaciones de vacaciones; todas las FK están habilitadas y confiables salvo `FK_Empleados_BossMap` (`is_not_trusted = 1`), que debe validarse con `WITH CHECK` en una ventana autorizada (no es de Vacaciones). No hay CHECK deshabilitados.
5. **Datos de integración que requieren seguimiento (no limpieza):** `EmpleadoPeriodos` tiene 1 fila en producción mientras el lector oficial resuelve vínculos por `Empleados`/períodos; documentar y validar con negocio antes de cualquier cambio.
6. **Tipos:** las columnas de días críticas están en `DECIMAL(12,4)` y las longitudes de texto clave (`Periodo`, `VinculoLaboralId`, `EarningPeriodId`, etc.) coinciden con la configuración EF; no se detectó deriva de tipos en las tablas auditadas.
7. **Índices:** no se propone eliminar índices operativos en esta etapa. Los índices de las tablas candidatas desaparecen con ellas. Observaciones de bajo uso (`IX_Ledger_EsVigente`, `IX_Ledger_EmployeeID`, `IX_Ledger_Vinculo_Periodo`) deben reevaluarse tras un periodo de uptime representativo y con el rediseño de Conciliación cerrado.
8. **Dependencias dinámicas:** la vista `dbo.vw_Solicitudes_Vacaciones_Limpio` no depende de candidatos; el acceso dinámico de catálogos (`MaestrosCatalogRegistry`) no usa tablas de vacaciones candidatas. No hay SQL dinámico en la base (`sys.sql_modules` solo muestra la vista y la vista de sistema).

---

## 7. Arquitectura actual frente a arquitectura propuesta

### 7.1 Capas actuales (resumen)

```text
Fuentes maestras/Buk: Areas, Cargos, Cargos_Areas, Companies, Empleados, EmpleadoPeriodos,
                      Vacaciones_Definitions, Usuarios/Roles/Portales, Integraciones
Fuentes de negocio:   Solicitudes_Vacaciones, Vacaciones_ApiBuk, Acuerdos_Compra,
                      Convenios_Acumulacion, Planificacion_Vacaciones, Planificacion_Envios*
Operación contable:   Vacaciones_Movimientos + Solicitud_Asignaciones + Vacaciones_Cierres
                      + Vacaciones_Fraccionamiento_* + Vacaciones_Consolidacion_*
Proyección/lectura:   Vacaciones_LedgerFinal, Indicadores_*, Alertas*, Notificaciones*
Planificación:        Planificacion_*, MPAV_*, Alertas*, Reportes/Envíos
Auditoría:            Log_Impersonation, IntegrationRuns/FlowRuns, SyncBukLog,
                      Vacaciones_Consolidacion_Evidencia, Remuneraciones_Historico_Auditoria,
                      historiales temporales
Reconstrucción:       Remapeo_Lotes, Vacaciones_*_Temp, Vacaciones_Apertura_Reemplazos*,
                      Vacaciones_LedgerFinal_Historico, Backup_Corte20261214_*   <-- deuda
Otros módulos:        Ceses/Zoho/PortalExterno
```

### 7.2 Esquema objetivo propuesto

- **Se mantienen los mismos nombres físicos** (regla AGENTS.md §7; el puente es EF). No se crean tablas nuevas para la operación.
- **Fuentes originales:** `Empleados`, `EmpleadoPeriodos`, `Areas`, `Cargos`, `Cargos_Areas`, `Companies`, `Vacaciones_Definitions`, `Solicitudes_Vacaciones`, `Vacaciones_ApiBuk`, `Acuerdos_Compra`, `Convenios_Acumulacion`.
- **Operaciones y control:** `Vacaciones_Movimientos`, `Solicitud_Asignaciones`, `Vacaciones_Cierres`, `Vacaciones_Fraccionamiento_Politica`, `Vacaciones_Fraccionamiento_Atribucion`, `Vacaciones_Fraccionamiento_*_Historial`, `Vacaciones_Consolidacion_Seguimiento`, `Vacaciones_Consolidacion_Evidencia`.
- **Proyecciones/lecturas:** `Vacaciones_LedgerFinal` (proyección oficial materializada; única representación de saldos por empleado/vínculo/período/bolsa), `Indicadores_Snapshot_Mensual`, `Indicadores_Ciclo_*`, `Indicadores_Objetivos`, `Indicadores_PoliticaVencidos`.
- **Planificación/comunicación:** `Planificacion_Vacaciones`, `Planificacion_Envios`, `Planificacion_Envios_Detalle`, `Planificacion_Conciliacion_Log`, `MPAV_*`, `Vacaciones_Alertas*`, `Vacaciones_Notificaciones`, `Portal_Notificaciones`/`Notificaciones_Log` (futuras).
- **Auditoría y trazabilidad:** `Log_Impersonation`, `IntegrationRuns`, `IntegrationFlowRuns*`, `SyncBukLog`, `Remuneraciones_Historico_Auditoria`, historiales temporales de fraccionamiento.
- **Fuera del esquema operativo:** respaldos del corte 100 y artefactos de apertura/reconstrucción en almacenamiento externo recuperable; la base operativa no aloja tablas `Backup_*`, `*_Temp`, `Remapeo_Lotes`, `*_Reemplazos*` ni `*_Historico` de reconstrucción.
- **Otros módulos:** sin cambios (`CesadoProceso*`, `TrasladoActivos*`, `ZohoKardex*`, `ZohoSync*`, `PortalExterno*`).

**Respuesta a la pregunta de retiro de mecanismos experimentales:** sí, se pueden retirar del runtime los mecanismos de staging/promoción de apertura y el flujo C1, sin afectar la operación futura:
- El lector oficial V2 y la reproyección no usan Temp/Remapeo/Reemplazos/Histórico/Backup.
- La consolidación Buk usa `Vacaciones_Consolidacion_*` y `Vacaciones_Cierres`, que se conservan.
- La herramienta histórica `Ibr.OpeningSimulation` debe archivarse o moverse fuera del runtime; si en el futuro se requiere una nueva apertura, debe diseñarse como campaña versionada que no dependa de tablas Temp residuales.
- El rediseño de Conciliación debe cerrar la decisión sobre `Vacaciones_Conciliacion`, `Vacaciones_AsignacionBorrador` y `LoteOrigen` antes de eliminar esos objetos/columnas.

---

## 8. Estimación de almacenamiento

| Medición | Antes | Después propuesto | Diferencia |
|---|---:|---:|---:|
| Tablas: reservado | 62.08 MB | 26.71 MB | -35.37 MB (-57 %) |
| Tablas: usado | 56.67 MB | 22.72 MB | -33.95 MB |
| Filas en tablas | 136,328 | 46,825 | -89,503 |
| Data file / Log file | 176 MB / 152 MB | Sin `SHRINK` inmediato; páginas liberadas se reutilizan | Compactación opcional y monitoreada |
| Respaldo externo | — | 31 tablas / 89,503 filas (≈ 33.95 MB lógicos usados antes de compresión) | Paquete comprimido + SHA-256 y manifiesto |

No se recomienda `DBCC SHRINKFILE` como parte de la limpieza; el espacio liberado quedará reutilizable para el crecimiento normal y el log debe monitorearse durante la ventana de `DROP`.

---

## 9. Archivos de código afectados / a retirar o adaptar

### 9.1 Retiro de mecanismos de apertura/reconstrucción (sin tocar Conciliación)

- `src/Ibr.Infrastructure/DependencyInjection.cs:271-274` (registros `IVacationOpeningSimulationService`, `IVacationOpeningScenarioBImporter`, `IVacationOpeningStagingWriter`, `IVacationOpeningPromotionService`).
- `src/Ibr.Infrastructure/Vacations/VacationOpeningStagingWriter.cs`
- `src/Ibr.Infrastructure/Vacations/VacationOpeningPromotionService.cs`
- `src/Ibr.Infrastructure/Vacations/VacationOpeningSimulationService.cs`
- `src/Ibr.Infrastructure/Vacations/VacationOpeningScenarioBImporter.cs`
- `src/Ibr.Application/Vacations/IVacationOpeningPromotionService.cs`
- `src/Ibr.Application/Vacations/VacationOpeningSimulation.cs`
- `src/Ibr.Application/Vacations/VacationOpeningPlanning.cs` (verificar usos de simulación/staging antes de retirar; no confundir con `OpeningPlanning` del lector oficial)
- `src/Ibr.Application/Vacations/VacationOpeningCorrectedScenarioBuilder.cs`, `VacationOpeningFifoCorrection.cs` (evaluar si solo los usa la simulación histórica)
- `tools/historico/Ibr.OpeningSimulation/Program.cs` (herramienta histórica; archivar/retirar del build si se retira el servicio)
- Pruebas asociadas de staging/promoción en `tests/Ibr.Tests` (inventariar antes de retirar; no eliminar cobertura del lector oficial).

**No retirar** `src/Ibr.Infrastructure/Vacations/OpeningPlanning/*` (lector oficial, evidencia de clasificación, proyección de apertura usada por `OfficialV2PlanningLedgerReader`/planificación) ni `VacationOpeningComponent`/`VacationOpeningReviewPolicy` (contratos usados por el motor).

### 9.2 Retiro del legado C1 / Base Maestra y limpieza de EF

- `src/Ibr.Infrastructure/MasterData/ReporteExcelImportService.cs` y `Ibr.Application/MasterData/IReporteExcelImportService.cs` (flujo retirado; tabla ausente).
- `src/Ibr.Infrastructure/Vacations/VacationLedgerConsolidatorService.cs` / `IVacationLedgerConsolidator.cs`: separar lo que aún usa el workbench/conciliación (coordinado con rediseño) y retirar `AuditarDescuadresAsync`/acceso a `ReporteExcels` y la dependencia de `LoteOrigen`.
- Entidades/configuraciones zombi a retirar: `AuditDiscrepancy`/`AuditDiscrepancyConfiguration`/`AuditDiscrepancyType`, `VacationMasterSnapshot`/config, `VacationMasterState`/config, `VacationPeriod`/config, `VacationMovementAudit`/config, y `VacationReporteExcel`/config una vez retirado C1.
- `src/Ibr.Infrastructure/DependencyInjection.cs:283-286` y `276-277`: revisar registro de `IVacationLedgerConsolidator`, `IReporteExcelImportService`, `IVacationDraftService`, `IVacationPreviewService` (los dos últimos apuntan a tabla ausente `Vacaciones_AsignacionBorrador`; decisión de producto/conciliación).
- `src/Ibr.Api/Controllers/MasterDataController.cs` ya devuelve 410; `BaseMaestra.razor` ya redirige. No requiere cambios de UI.
- `src/Ibr.Api/Controllers/VacationDraftsController.cs` + `RemuneracionesSaldos.razor` + `VacationDraftService`/`VacationPreviewService`: **decisión pendiente** por tabla ausente; no eliminar sin validar uso.
- `src/Ibr.Infrastructure/Persistence/IbrDbContext.cs` (líneas 11,35-38,41,43,45,67,82) y configuraciones asociadas: retirar solo las entidades obsoletas; **no tocar** `Conciliaciones` ni servicios de Conciliación mientras el rediseño esté en curso.
- Herramientas que dependen de columnas que se preservan: `tools/Ibr.VacationRegularizationAudit/Program.cs:181-188` depende de `LedgerFinal.OpeningRunId`; por eso `OpeningRunId` no se elimina.
- `tools/historico/Ibr.HistoricalIncorporationRunner` usa `Remuneraciones_Historico_Auditoria`; por eso esa tabla de auditoría se conserva.

### 9.3 Archivos del rediseño de Conciliación en curso — **PROHIBIDO TOCAR EN ESTA ETAPA**

Según `git status` actual (no modificados por este diagnóstico): `src/Ibr.Application/Remuneraciones/VacationManagementDtos.cs`, `src/Ibr.Infrastructure/Remuneraciones/VacationManagementService.cs`, `src/Ibr.Infrastructure/Vacations/OpeningPlanning/OfficialV2PlanningLedgerReader.cs`, `PlanningLedgerReader.cs`, `src/Ibr.Web/Components/Portals/Remuneraciones/RemuneracionesConvenios.razor(.css)`, `SolicitudesEmpleadoDialog.razor`, `VacacionesLedgerPanel.razor`, `src/Ibr.Web/Components/Portals/VacationUi.cs`, `tests/Ibr.Tests/VacationManagementServiceTests.cs`, y archivos de UI compartidos/Ekos. El plan de limpieza debe ejecutarse después o en coordinación con ese rediseño.

---

## 10. Estrategia de respaldo y recuperación

1. **Respaldo íntegro previo:** confirmar backup/PITR reciente de Azure SQL y exportar un `BACPAC` completo a almacenamiento externo con retención (fuera de `sqldb-ibrmanagement`), registrando fecha, LSN/restore point y SHA-256.
2. **Paquete de archivo del corte 100:** exportar las 22 tablas `Backup_Corte20261214_*` y los 9 objetos de reconstrucción/archivo (31 tablas) a un contenedor/almacén externo inmutable (Blob con retención/WORM o custodia local cifrada según `docs/auditoria/02-custodia-evidencias.md`), con:
   - datos en CSV/Parquet comprimido o BACPAC de las tablas;
   - DDL exacto, conteos, hashes SHA-256 por archivo y `manifest.json`;
   - copia del `Backup_Corte20261214_Manifest` y del script 100 (solo como evidencia, sin reejecutarlo).
3. **Prueba de recuperación obligatoria antes de cualquier `DROP`:** restaurar el paquete en una base aislada de QA; verificar conteos (p. ej., 12,280 movimientos de backup, 2,727 LedgerFinal backup, 5,099 reemplazos históricos, 4,252 LedgerFinal histórico) y totales del corte 100; documentar el procedimiento de restauración y el tiempo objetivo.
4. **Ventana de ejecución:** sincronización Buk pausada o en ventana acordada; bloquear escritores de staging/promoción; ejecutar `DROP` en una transacción por lotes ordenados (hijos antes que `Remapeo_Lotes`) con validación previa de ausencia de referencias.
5. **Recuperación rápida:** mientras el paquete externo esté vigente, cualquier necesidad de auditoría se resuelve restaurando la tabla desde el paquete o desde PITR; no se mantienen copias en el esquema operativo. La retención mínima debe cubrir la validación posterior a la siguiente sincronización Buk y el cierre del rediseño de Conciliación.

---

## 11. Plan de ejecución consolidado (propuesto; no ejecutado)

| Fase | Acción | Criterio de salida |
|---|---|---|
| 0. Aprobación y respaldo | Aprobar alcance, congelar cambios de esquema, ejecutar backup completo + export inicial de candidatos | Backup verificado y restaurable |
| 1. Coordinación Conciliación | Cerrar decisión sobre `Vacaciones_Conciliacion`, `Vacaciones_AsignacionBorrador`, `LoteOrigen`; no mezclar cambios con el rediseño activo | Alcance de Conciliación delimitado |
| 2. Retiro de código muerto | Retirar registros/servicios de apertura/staging/promoción y flujo C1; conservar lector oficial, consolidación, cierres y auditoría | `dotnet build` + pruebas focalizadas verdes; sin referencias a tablas residuales en runtime |
| 3. Archivo externo y prueba de restauración | Generar paquete de las 31 tablas + manifests/SHA-256; restaurar en QA aislada y comparar conteos/totales | Restauración validada y firmada |
| 4. Migración de limpieza | Script SQL idempotente de `DROP TABLE` de candidatos en orden de dependencias; sin tocar tablas operativas/auditoría/otros módulos; sin `SHRINK` | Script revisado, ejecutado en QA y luego en producción con backup |
| 5. Validación funcional y contable | Reproyección oficial dry-run (0 diferencias, 0 bloqueos), saldo total `17,120.3323`, 955 colaboradores, dashboard 0 hallazgos; prueba de job de consolidación y sync Buk | Evidencia adjunta; sin regresiones |
| 6. Validación post-sincronización Buk | Tras la siguiente ejecución de sync Buk y consolidación: repetir reproyección oficial y conciliación; revisar logs/errores y ausencia de referencias a tablas eliminadas | 0 diferencias contables; 0 errores de tabla inexistente |
| 7. Línea base de migraciones | Crear `db/baseline/` consolidado que represente el esquema limpio (excluyendo migraciones retiradas y tablas archivadas); documentar migraciones históricas/retiradas | Baseline reproducible en BD vacía + suite de pruebas |

**Restricciones del plan:** no eliminar `Vacaciones_Consolidacion_*`, `Vacaciones_Cierres`, `Vacaciones_Fraccionamiento_*`, `Remuneraciones_Historico_Auditoria`, `Log_Impersonation` ni tablas de otros módulos; no borrar filas de LedgerFinal/Movimientos; no reejecutar el script 100; no crear fórmulas alternativas; no modificar archivos del rediseño de Conciliación.

---

## 12. Estrategia de validación funcional y contable

1. **Pre/post limpieza (lectura):**
   - `Vacaciones_LedgerFinal`: `COUNT(*) = 2,290`, 955 colaboradores, `SUM(SaldoPendiente) = 17,120.3323`, 0 duplicados vigentes.
   - `Vacaciones_Movimientos`: 15,380 / 14,374 vigentes / 1,006 anulados; totales por bolsa y tipo idénticos antes/después (la limpieza no toca esta tabla).
   - `Vacaciones_Cierres`: 1,216; `Vacaciones_Consolidacion_*`: 67/584; `Vacaciones_ApiBuk`: 2,616.
   - Verificar que las 31 tablas candidatas no existan tras la limpieza y que todas las restantes mantengan PK/FK/índices/CHECK.
2. **Reproyección oficial:** ejecutar el dry-run oficial de reproyección con el engine actual sobre producción (solo lectura) y validar 955 colaboradores, 0 diferencias reales, 0 filas faltantes, 0 bloqueos, 0 filas solo almacenadas con datos; validar muestra 13,942 (98.9134 / 96 / 2.9134) si aplica.
3. **Funcional:** compilar solución; ejecutar pruebas de `Vacations` (lector oficial, proyección, consolidación, fraccionamiento, sync) y pruebas de servicios tocados; probar dashboard, saldos, planificación, alertas y consolidación en QA; verificar que ningún endpoint/servicio lance referencias a tablas ausentes/eliminadas.
4. **Post-sincronización Buk:** tras el siguiente ciclo (endpoints 3, 6 y 11; flujo `IntegrationFlows`), repetir reproyección y conciliación, revisar `IntegrationRuns`/logs, comprobar que no reaparecen tablas Temp/Remapeo y que el job de consolidación sigue creando/actualizando seguimiento y evidencia con los mismos criterios.
5. **Auditoría de recuperación:** probar restauración de una muestra del paquete externo (p. ej., una tabla `Backup` y `Vacaciones_LedgerFinal_Historico`) en base aislada y comparar hashes/conteos.

---

## 13. Decisiones que requieren aprobación antes de ejecutar

1. Autorizar el retiro del runtime de los servicios de apertura/staging/promoción y de la herramienta histórica asociada (o congelar su código fuera de `src`).
2. Definir el destino externo y retención del paquete de respaldo del corte 100 y de las 31 tablas candidatas.
3. Resolver con el rediseño de Conciliación: `Vacaciones_Conciliacion`, `Vacaciones_AsignacionBorrador`, `Vacaciones_ReporteExcel` y `LoteOrigen`.
4. Confirmar si `Remuneraciones_Historico_Auditoria` permanece como auditoría permanente (recomendado) o se archiva en una fase posterior.
5. Validar el dato `EmpleadoPeriodos` (1 fila) con negocio antes de cualquier cambio futuro en identidad contractual.
