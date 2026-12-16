# 17 — Normalización Fase 2: cambios, validación local y despliegue

**Fecha:** 2026-12-14  
**Rama:** rama actual del repositorio (sin worktrees ni ramas nuevas)  
**Alcance ejecutado:** preparación de código y script consolidado; validación sobre copia local de producción. **No se ejecutó DDL/DML en producción.**

---

## 1. Resultado local

Se exportó una copia de producción a BACPAC (lectura) y se importó en una base local aislada. Sobre esa copia se ejecutó el script consolidado:

- `DIAGNOSTICO`: OK. 31 tablas candidatas con conteos esperados, 0 dependencias externas, `LoteOrigen` sin dependencias de esquema.
- `APLICAR`: OK. **101 → 70 tablas de usuario**; 31 tablas eliminadas; `LoteOrigen` retirado.
- `Vacaciones_LedgerFinal`: 2,290 filas vigentes, 955 colaboradores, saldo **17,120.3323** (sin cambios).
- `Vacaciones_Movimientos`: 15,380 filas (14,374 vigentes / 1,006 anuladas, sin cambios).
- Reproyección oficial de control (lectura, fecha 2026-12-14): **0 diferencias, 0 bloqueos**.
- Dashboard de Gestión Vacacional (lectura): **0 hallazgos, 0 casos pendientes**.
- Comparación EF Core ↔ SQL Server local tras limpieza: **66 tablas mapeadas por EF, 0 ausentes en SQL**; 4 tablas de BD sin mapeo EF esperadas: `Notificaciones_Log`, `Portal_Notificaciones`, `Vacaciones_Fraccionamiento_Politica_Historial`, `Vacaciones_Fraccionamiento_Atribucion_Historial`.
- Reejecución del script en DIAGNOSTICO: reporta “limpieza ya aplicada” (idempotente).
- `tools/historico/Ibr.OpeningSimulation`: compila conservando su copia histórica en `Legacy/`.
- Compilación solución: correcta, 0 errores (1 advertencia preexistente en `VacationAlertOrchestratorServiceTests`).
- Suite completa: **1455 superadas, 56 omitidas (SQL Server/entorno), 0 errores**.
- Pruebas SQL Server de fraccionamiento local ejecutadas contra la instancia local: superadas tras añadir las tablas de consolidación al fixture aislado.

---

## 2. Cambios de código implementados

### 2.1 Retiro de apertura/staging/promoción del runtime

Se movieron a `tools/historico/Ibr.OpeningSimulation/Legacy/` (fuera de `src/`) y se retiraron de DI:

- `Application/Vacations/IVacationOpeningPromotionService.cs`, `VacationOpeningSimulation.cs`, `VacationOpeningPlanning.cs`, `VacationOpeningFifoCorrection.cs`, `VacationOpeningCorrectedScenarioBuilder.cs`.
- `Infrastructure/Vacations/VacationOpeningStagingWriter.cs`, `VacationOpeningPromotionService.cs`, `VacationOpeningSimulationService.cs`, `VacationOpeningScenarioBImporter.cs`.
- Registros eliminados en `DependencyInjection.cs` (apertura, staging, promoción).
- Pruebas de staging/promoción/simulación retiradas: `VacationOpeningPlanningTests`, `VacationOpeningFifoCorrectionTests`, `VacationOpeningSimulationServiceTests`, `VacationOpeningPromotionSqlServerTests`, `VacationOpeningStagingWriterAzureTests`.
- Se conserva el lector oficial (`OpeningPlanning/OfficialV2PlanningLedgerReader`, `VacationOpeningClassificationEvidence`, `VacationOpeningPlanningOptions`, `VacationOpeningReviewPolicy`).

### 2.2 Resolución de las 11 tablas EF ausentes

| Tabla ausente | Cambio realizado |
|---|---|
| `Auditoria_Discrepancias` | Eliminadas entidad, configuración, DbSet y tipo asociado. |
| `Vacaciones_MasterSnapshot` | Eliminadas entidad, configuración y DbSet. |
| `Vacaciones_MasterState` | Eliminadas entidad, configuración y DbSet. |
| `Vacaciones_Periodos` | Eliminados configuración y DbSet; `VacationPeriod` queda como modelo en memoria usado por servicios existentes, sin mapeo EF. |
| `Vacaciones_ReporteExcel` | Eliminadas entidad, configuración, DbSet, `ReporteExcelImportService`, `IReporteExcelImportService` y registro DI. El flujo C1 ya estaba retirado (`MasterDataController` devuelve 410). |
| `Vacaciones_Movimientos_Auditoria` | Eliminadas entidad, configuración, DbSet y pruebas de referencia. |
| `Vacaciones_Conciliacion` | Eliminadas entidad, configuración, DbSet y servicio consolidador C1/conciliación (`IVacationLedgerConsolidator`, `VacationLedgerConsolidatorService`, `LedgerAuditDtos`). Retirados endpoints antiguos de `RemuneracionesController` y UI antigua (`RemuneracionesConciliaciones`, `VacacionesConciliacionPanel`, `VacacionesAuditoriaGlobalPanel`, `EmpleadoWorkbenchSelector`). La funcionalidad vigente está reemplazada por `IVacationManagementService` y la página activa `/remuneraciones/vacaciones`. Se eliminó el chequeo roto a `Conciliaciones` en `RemuneracionesService.SimularConciliacionHistoricaAsync`. |
| `Vacaciones_AsignacionBorrador` | Eliminadas entidad, configuración, DbSet, `VacationDraftService`, `IVacationDraftService`, `VacationDraftsController`; retirada la lectura/limpieza de borradores en `VacationPreviewService`, `VacationMovementService` y la página obsoleta `/remuneraciones/saldos` (menú ya inactivo). Se conserva `VacationDraftSuggestionDto` como contrato de sugerencias FIFO. |
| `Users` / `UserRoles` | Eliminados entidad `User`, configuración `UserConfiguration` (join `UserRoles`), DbSet, `IUserService`, `UserService`, DTOs, `UsersController`, registro DI, catálogo `usuarios`; `IntegrationRun`/`IntegrationFlowRun` ahora navegan a `AppUser` (coherente con la FK real a `Usuarios`) y `Role` ya no expone `Users` legacy. Se eliminó `Argon2PasswordHasher` (autenticación vigente es Entra ID). |
| `Positions` | Eliminadas entidad `Position`, configuración, DbSet y catálogo legacy `posiciones`. |

### 2.3 LedgerFinal y Movimientos

- **`Vacaciones_LedgerFinal.LoteOrigen`**: eliminado de entidad/configuración y del script SQL. Era legado C1 con 45 filas; su único consumidor era el flujo retirado.
- **`EarningPeriodId`**: se conserva. Aunque hoy es alias exacto de `Periodo` en LedgerFinal, participa en 59 archivos (lector oficial, planificación, indicadores, fraccionamiento, alertas y servicios de gestión); consolidarlo exige tocar el rediseño en curso y se difiere.
- **`OpeningRunId`**, **`EsVigente`**, **`Vencidas`**: se conservan por uso funcional en lector oficial, reproyección, regularización, indicadores, planificación y herramientas de auditoría.
- **`Vacaciones_Movimientos`**: sin cambios de esquema ni de columnas; trazabilidad intacta.

### 2.4 Otros ajustes de código/pruebas

- `IRemuneracionesWorkbenchService`/`RemuneracionesWorkbenchService`: conserva búsqueda, períodos, detalle, ledger y edición de celda; se retiraron conciliación/sync/eliminar auditoría obsoletos.
- Pruebas actualizadas: `ApiAuthorizationMatrixTests`, `ApiHostSmokeTests`, `DbContextConcurrencyTests`, `ImpersonationWriteFunctionalTests`, `MaestrosServiceTests`, `RemuneracionesWorkbenchServiceTests`, `VacationMovementServiceTests`, `VacationActionServiceTests`, `VacationFifoProposalServiceTests`, `PortalServiceTests`, `IntegrationFlowRunnerTests`, `VacationFractionationSqlServerFixture` (soporte de consolidación).
- Archivos compartidos del rediseño de Conciliación (`VacationManagementService.cs`, `VacationManagementDtos.cs`, `OfficialV2PlanningLedgerReader.cs`, `PlanningLedgerReader.cs`, `RemuneracionesConvenios.razor`, `VacacionesConveniosPanel.razor`, `VacacionesLedgerPanel.razor`, `VacationUi.cs`, componentes Ekos y pruebas de gestión) **no fueron sobrescritos**.

---

## 3. Script consolidado de limpieza

Archivo único: `db/migrations/101_2026-12-14_normalizacion_definitiva_fase2.sql`

Características:

- Valor por defecto `@Modo = 'DIAGNOSTICO'`: no modifica nada.
- Para `APLICAR` exige `@Confirmacion = N'DEPURACION_NORMALIZACION_FASE2_20261214'`, `@RespaldoExternoVerificado = 1`, `@RutaRespaldoExterno` y `@HashRespaldoExterno`.
- Prevalidación: las 31 tablas existen con conteos exactos del corte 100; 101 tablas de usuario; 0 FK desde tablas operativas a candidatas; 0 módulos SQL dependientes; `LoteOrigen` sin índices/default/CHECK/FK/cálculo/dependencias SQL.
- Captura línea base de tablas operativas protegidas antes de modificar.
- Transacción única con `sp_getapplock`, `XACT_ABORT`, `TRY/CATCH` y `ROLLBACK` total.
- Elimina en orden hijos→padres y luego `ALTER TABLE dbo.Vacaciones_LedgerFinal DROP COLUMN LoteOrigen`.
- Postvalidación dentro de la transacción: 0 candidatas, `LoteOrigen` ausente, 70 tablas de usuario, línea base de tablas protegidas sin cambios.
- Idempotente si se vuelve a ejecutar tras aplicar.

---

## 4. Medición unificada de almacenamiento

Archivo: `docs/database/verificacion/09_medicion_almacenamiento_unificada.sql`

Metodología única: filas desde `sys.partitions` (index_id 0/1) sin unir con `allocation_units`; páginas agregadas por `partition_id` en subconsulta; `MB = páginas × 8 / 1024`. Para conteos contractuales se mantiene `COUNT_BIG(*)` (documento 16). Aplicando esta metodología al corte: **101 tablas, 62.08 MB reservados, 56.67 MB usados**; tras limpieza se estima **70 tablas, 26.71 MB reservados** en producción (la copia local reimportada puede variar el conteo de páginas según la instancia).

---

## 5. Secuencia de despliegue recomendada

> La app no aplica migraciones automáticamente. El script se ejecuta manualmente.

1. **Respaldo completo y externo (fuera de la BD operativa):**
   - Exportar la base completa a BACPAC con `sqlpackage /Action:Export` (incluye datos, esquema, restricciones e índices de las 31 tablas candidatas y de todas las operativas).
   - Guardar el archivo en almacenamiento externo con retención/control de acceso y calcular SHA-256.
   - **Probar la restauración** en una base aislada con `sqlpackage /Action:Import` y verificar conteos de las 31 candidatas (los mismos del script) y totales de Ledger/Movimientos.
   - Alternativa/complemento: exportar las 31 tablas candidatas a CSV/Parquet comprimido con manifiesto y hashes; conservar junto con el BACPAC.
2. **Pausar sincronización Buk y tráfico de escritura** durante la ventana de mantenimiento (el script bloquea objetos brevemente y elimina tablas).
3. **Ejecutar el script en DIAGNOSTICO** (valores por defecto) y revisar que imprima `DIAGNOSTICO OK` y los totales esperados.
4. **Desplegar el build nuevo** (compatible con el esquema anterior porque solo retira referencias; se recomienda app sin tráfico durante el paso 5).
5. **Editar parámetros del script** y ejecutar en `APLICAR`:
   - `@Modo = 'APLICAR'`
   - `@Confirmacion = N'DEPURACION_NORMALIZACION_FASE2_20261214'`
   - `@RespaldoExternoVerificado = 1`
   - `@RutaRespaldoExterno` y `@HashRespaldoExterno` del paquete verificado.
   Verificar salida `APLICAR OK ... 70 tablas` y totales.
6. **Reiniciar/verificar la aplicación**: no deben aparecer errores `Invalid object name`; revisar logs y endpoints principales.
7. **Reanudar sincronización Buk** y ejecutar validación posterior (sección 6).

### Rollback

El script no es reversible por sí solo porque elimina tablas. Ante cualquier anomalía: restaurar desde el BACPAC/PITR al punto previo al paso 5; si solo se requiere recuperar tablas candidatas concretas, importar el BACPAC en base aislada y copiar las tablas requeridas. La columna `LoteOrigen` puede recrearse como `INT NULL` solo si se restaura el código anterior; no es necesaria para el código nuevo.

---

## 6. Validación posterior a la sincronización Buk

1. Ejecutar una sincronización Buk y el job `vacation-consolidation` (EndpointID 11).
2. Ejecutar dry-run de reproyección oficial y confirmar: 0 diferencias, 0 bloqueos, saldo estable respecto al corte (17120.3323 si no hay cambios legítimos posteriores).
3. Verificar `Vacaciones_Movimientos`, `Vacaciones_LedgerFinal`, `Vacaciones_Cierres`, `Vacaciones_Consolidacion_*`, `Vacaciones_Fraccionamiento_*` sin pérdida de filas y sin errores `Invalid object name`.
4. Revisar `IntegrationRuns` (endpoints 3, 6, 11), logs de aplicación y ausencia de referencias a tablas eliminadas del catálogo SQL (`sys.sql_expression_dependencies`).
5. No iniciar la consolidación de las 100 migraciones hasta cerrar esta validación y la línea base definitiva.
