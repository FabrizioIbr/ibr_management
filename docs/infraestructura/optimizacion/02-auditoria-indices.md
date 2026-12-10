# 02 · Auditoría de índices con recomendaciones de Azure SQL

> Las recomendaciones y contadores de búsquedas se consideran evidencia aportada por el solicitante; no fueron consultados en Azure. Un índice recomendado es una sugerencia basada en cargas observadas, no un mandato. Sin consultas, planes, índices existentes y escrituras de la misma ventana, no se propone DDL.

## Correspondencia probable de recomendaciones

| Recomendación reportada | Consulta/código candidato (no causalidad probada) | Índices EF/migraciones visibles | Evaluación y decisión provisional |
|---|---|---|---|
| `Vacaciones_LedgerFinal(EsVigente, EmployeeID)` prioridad 24.90, 223 búsquedas | `RemuneracionesWorkbenchService` (búsqueda de empleado/periodos vigentes), `RemuneracionesService` y `VacationHistoricalConciliationService`; buscar filtros `IsCurrent` + `EmployeeId`. | `UX_Ledger_Empleado_Periodo_Tipo` unique filtered vigente, `IX_Ledger_EsVigente`, `IX_Ledger_OpeningRun`, `IX_Ledger_Vinculo_Periodo`; `VacationLedgerFinalConfiguration.cs`; migraciones 34, 85. | Posible solapamiento con índice vigente de cobertura por empleado, pero las claves actuales no garantizan orden/INCLUDE requerido. Evaluar consolidación preservando unicidad. No crear duplicado antes de revisar planes y tamaños. |
| `Empleados(CompanyID, Status, EmployeeID)` 22.10, 245 | `RemuneracionesWorkbenchService.SearchEmployeesAsync` filtra CompanyID; búsquedas de `RemuneracionesService`/`MaestrosService` y servicios de ceses filtran estado/empresa. | `IX_Empleados_CompanyID_FullName`, `IX_Empleados_PersonID`, `IX_Empleados_BossIDMap`; migraciones 20/25/61 y configuración `EmployeeConfiguration.cs`. | Índice CompanyID+FullName no cubre Status ni acceso por EmployeeID; comprobar selectividad y predicates. La PK de EmployeeID normalmente ya permite búsqueda individual. No copiar INCLUDE de todos los datos de empleado. |
| `Indicadores_Snapshot_Mensual(Anio, Mes)` 11.38, 32 | `IndicatorSnapshotService` consultas históricas por período y empleado. | Único `(Anio, Mes, EmployeeId)` llamado `UX_Indicadores_Periodo_Empleado` en `IndicatorSnapshotConfiguration.cs`; migración 07. | El índice compuesto existente comienza por Anio, Mes y puede servir al filtro de periodo; comprobar si está presente en producción y filtro exacto. Recomendación adicional podría ser redundante. No sacrificar unicidad. |
| `Solicitudes_Vacaciones(Status, EmployeeID, EndDate)` 9.17, 333 | `RemuneracionesWorkbenchService` lee solicitudes por empleado/estado; `RemuneracionesService`, planificador y conciliación filtran estados y rangos EndDate. | Índice `(EmployeeId, Status)` con nombre `IX_Solicitudes_Vacaciones_Employee_Status` creado/ajustado en migración 32. `VacationRequestConfiguration.cs` mapea columnas/FK pero no declara índices. | Candidato adicional puede beneficiar consultas globales por Status/EndDate; validar consultas y distribución de estados. Colocar columnas según igualdad/rango real; no asumir orden de recomendación equivale a mejor orden de claves. |
| `Solicitudes_Vacaciones(EmployeeID, Status)` 8.52, 113 | Consultas por empleado y estado en remuneraciones, planificación/conciliación. | Existe `(EmployeeId, Status)` reportado por configuración/migración 32. | Probable duplicado exacto; verificar nombre, filtro, columnas y estado efectivo. No crear si ya existe y sirve. |
| `Solicitudes_Vacaciones(Status, EndDate)` 5.04, 68 | Consultas globales por estado y fechas límite, alertas o solicitudes pendientes. | No se confirmó un índice equivalente en EF/migraciones examinados. | Frecuencia/lecturas modestas en evidencia reportada; solo considerar si plan tiene scans/costo alto y la consulta es funcionalmente requerida. |
| `Vacaciones_Movimientos(Estado)` 3.28 | `VacationMovement` consultas por `Estado` además de vínculo/empleado, período, posting/source/reference. | Índices compuestos en `VacationMovementConfiguration.cs` y migraciones 36, 83, 85; muchos empiezan por empleado/vínculo o referencia y filtros únicos parciales. | Índice aislado de baja selectividad probablemente poco útil, salvo que Estado sea muy sesgado y filtre una consulta amplia. Medir antes; inserciones de ledger son frecuentes y cada índice cuesta mantenimiento. |
| Remapeo, apertura reemplazos, evidencia consolidación | procesos de remapeo/apertura/consolidación; referencias en migraciones 47/49/83/85/87/91. | Hay índices por lote/vínculo/periodo/run e integración. | Identificar tabla exacta, consulta y vigencia de tablas/procesos antes de actuar; no tratar familia como recomendación suficiente. |

## Reglas de decisión

1. Obtener `query_id`, texto parametrizado, plan real, lecturas lógicas, CPU, duración, frecuencia, parámetros y regresiones antes/después desde Query Store.
2. Contrastar índices de producción con sys.indexes y DDL migratorio; las migraciones no garantizan que todas se aplicaron ni detectan cambios manuales.
3. Revisar solapamiento por prefijo de claves, filtros, orden ASC/DESC, INCLUDE, unicidad y usage stats desde último reinicio. Un índice único puede ser requisito de integridad, no optimización removible.
4. Revisar `sys.dm_db_missing_index_*` con cautela: recomendaciones no consideran todos los índices superpuestos, coste de escritura, filtros parciales ni workload futuro; DMV es volátil y puede sugerir estructuras grandes.
5. Priorizar query shape y proyección antes de ampliar índices. Comprobar que predicados no conviertan columnas en expresiones no sargables.
6. Estimar costo de inserción/actualización/sincronización, espacio y tiempo de mantenimiento; movimientos, snapshots y evidencias son flujos de escritura.
7. Los índices filtrados/INCLUDE son candidatos condicionados por predicados exactos y selectividad. No se recomienda DDL en esta fase.

## Hallazgos completos requeridos antes de cambio

| Hallazgo | Evidencia actual | Pendiente | Riesgo/beneficio | Validación y aceptación | Rollback |
|---|---|---|---|---|---|
| Candidatos de índice faltante | Recomendaciones aportadas; configuraciones EF/migraciones anteriores | Captura completa de índice, Query Store plan y esquema real | Beneficio potencial de lecturas; costo en escritura/espacio | Prueba representativa con plan, IO, CPU, latencia y escrituras sin regresión medible | DDL de baja reversible aprobado, conservar índice anterior hasta ventana de aceptación |
| Índices compuestos duplicados | Solicitudes tiene candidato `(EmployeeId, Status)`; LedgerFinal contiene múltiples índices vigentes | Definición real/usage y dependencias | Reducir duplicación podría disminuir mantenimiento; riesgo de degradar otras consultas o unicidad | Workload representativo y Query Store; ninguna consulta crítica regresa sobre umbral acordado | Recrear inmediatamente índice quitado según script previamente probado |
| Estado aislado en Movimientos | Recomendación con menor prioridad reportada | Distribución de Estado y plan consumidor | Selectividad baja puede hacer índice ineficaz y encarecer escrituras | Plan y benchmark comparativo | Drop del nuevo índice |

## Hechos históricos de esquema

- Migración 34 introdujo índice de ledger vigente; migración 85 añade claves para apertura/run y vínculo/período.
- Migración 32 ajusta índices de solicitudes junto con mapeo de estado.
- Migración 07 y `IndicatorSnapshotConfiguration` declaran unicidad `(Anio, Mes, EmployeeId)`.
- Migración 36 y 83 construyen índices de movimientos por empleado/vínculo, referencia y origen como parte de ledger transaccional.
- La semántica de integridad y ledger V2 hace especialmente riesgoso retirar índices únicos o filtrados sin revisar el flujo de claim/idempotencia.

Consultar `06-diagnostico-produccion.sql` para extracción de metadatos, Query Store y DMVs. SQL solo lectura; cambiar estado de Query Store, forzar planes o crear índices queda fuera de alcance.
