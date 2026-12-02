# 09 · Recomendaciones de índices y mantenimiento

> **Advertencia metodológica:** sin acceso a la instancia no se pudieron leer
> `sys.dm_db_index_usage_stats`, `sys.dm_db_index_physical_stats` ni el plan de ejecución. Por lo tanto:
> lo que sigue se basa en **los patrones de consulta del código** (evidencia estática, trazable) y en la
> **forma de los índices declarados**. Ninguna recomendación debe aplicarse sin medir antes con
> [`verificacion/06_uso_indices_y_estadisticas.sql`](verificacion/06_uso_indices_y_estadisticas.sql).

## 1. Punto de partida: lo que ya existe

Total declarado en migraciones: **~110 índices**, de los cuales **14 son filtrados** y **3 usan `INCLUDE`**.

| Tabla | Índices relevantes | Evaluación |
|---|---|---|
| `Empleados` | `IX_Empleados_CompanyID_FullName` **INCLUDE (Email)**, `IX_Empleados_PersonID` **INCLUDE (CompanyID, Status)**, `IX_Empleados_BossIDMap`, `IX_Empleados_NumeroDocumento` | **Bien cubierta.** Los dos `INCLUDE` corresponden exactamente al buscador Camaleón y a la reconciliación de personas |
| `Solicitudes_Vacaciones` | `IX_Solicitudes_Vacaciones_Employee_Status` **INCLUDE 11 columnas**, `IX_Solicitudes_EstadoMapeo_EmployeeID` | Cobertura amplia por empleado+estado; **falta** el patrón por rango de fechas (§3.1) |
| `Vacaciones_LedgerFinal` | `UX_Ledger_Empleado_Periodo_Tipo` **UQ FLT (EsVigente=1)**, `IX_Ledger_EsVigente`, `IX_Ledger_EmployeeID` | Solapamiento parcial: `IX_Ledger_EsVigente` es de baja selectividad (§4.1) |
| `Vacaciones_Movimientos` | `IX_Mov_Empleado_Fecha`, `IX_Mov_Empleado_Bolsa_Periodo`, `UX_Mov_Idempotencia` **UQ FLT**, `IX_Mov_MovimientoAnterior` | Buena base; conviene incorporar `Estado` al filtro real (§3.2) |
| `Planificacion_Vacaciones` | `IX_Planificacion_Vacaciones_Vigentes` **FLT (DeletedAt IS NULL)**, `IX_Planificacion_SolicitudID`, `IX_Planificacion_ConnectId` | Cubre el query filter del modelo |
| `Vacaciones_Alertas` | `UX_..._Periodo_Tipo_Aprobador`, `IX_..._Estado_Vencimiento` | Falta acceso por aprobador (§3.4) |
| `Vacaciones_Notificaciones` | `UX_..._Idempotencia`, `IX_..._Outbox`, `IX_..._Alerta` | Patrón outbox bien resuelto |
| `IntegrationRuns` | `IX_IntegrationRuns_Endpoint_StartedAt` (`StartedAt` **DESC**) | Correcto para «últimas corridas» |
| `Indicadores_Snapshot_Mensual` | `UX_Indicadores_Periodo_Empleado`, `IX_Indicadores_Empleado` | Dos órdenes distintos, ambos necesarios |
| `MPAV_Bloques` | `UX_MPAV_Bloques_Vivos_Orden` **UQ FLT** | Correcto: permite histórico cancelado sin bloquear el orden vivo |
| `UserPortals` | `PK_UserPortals` (`UserID`,`PortalID`) + `IX_UserPortals_UserID_PortalID` | **Redundante** (§4.2) |

## 2. Índices que ya están bien y no deben tocarse

- Los **filtrados de unicidad parcial** (`UX_Mov_Idempotencia`, `UX_Ledger_..._EsVigente`,
  `UX_Remapeo_Lotes_Empleado_Abierto`, `UX_MPAV_Bloques_Vivos_Orden`): son la garantía de idempotencia
  del modelo. Eliminarlos permitiría duplicados que el código ya asume imposibles.
- Los **`INCLUDE` de `Empleados`**: evitan el escaneo del clúster ancho en el buscador Camaleón y en la
  reconciliación de personas.
- `IX_IntegrationRuns_Endpoint_StartedAt` con `StartedAt DESC`: coincide con el `ORDER BY` de «última
  corrida» sin sort.

## 3. Índices candidatos a **crear** (con justificación de consulta)

### 3.1 `Solicitudes_Vacaciones` — detección de solapamiento por fecha

**Consulta que lo motiva** (`VacationTeamService.cs:764`, `:941`, `:1011`):

```sql
WHERE EmployeeID = @id AND Status <> 'rejected' AND RequiereAuditoria <> 1
  AND StartDate <= @end AND EndDate >= @start
```

**Por qué el índice actual no basta:** `IX_Solicitudes_Vacaciones_Employee_Status` cubre
`(EmployeeID, Status)` pero **no** filtra por rango de fechas; con 11 columnas en `INCLUDE`, el índice es
ancho y el rango se resuelve por escaneo del subconjunto.

**Propuesta (requiere aprobación de esquema):**

```sql
CREATE NONCLUSTERED INDEX IX_Solicitudes_Vacaciones_Employee_Fechas
    ON dbo.Solicitudes_Vacaciones (EmployeeID, StartDate, EndDate)
    INCLUDE (Status, RequiereAuditoria, WorkingDays);
```

**Beneficio esperado:** búsqueda por rango en el predicado de solapamiento, que es el más frecuente del
portal. **Medir antes:** si `IX_..._Employee_Status` ya tiene lecturas altas y el plan no hace scan, no
hace falta.

### 3.2 `Vacaciones_Movimientos` — el filtro real incluye `Estado`

**Consulta que lo motiva** (`VacationActionService.cs:56,117,159`; `VacationMovementService.cs:357,597`):

```sql
WHERE EmployeeID = @id AND Estado = 'Vigente' AND Bolsa = @bolsa
```

**Por qué:** `IX_Mov_Empleado_Bolsa_Periodo` no incluye `Estado`, así que el motor lee también los
anulados y filtra después.

**Propuesta:**

```sql
CREATE NONCLUSTERED INDEX IX_Mov_Empleado_Estado_Bolsa
    ON dbo.Vacaciones_Movimientos (EmployeeID, Estado, Bolsa)
    INCLUDE (Periodo, Dias, TipoMovimiento, Fecha);
```

**Alternativa de menor coste:** `INCLUDE (Estado)` en el índice existente. Preferible si la tabla es
grande.

### 3.3 `Usuarios` — falta el índice de la FK

**Evidencia:** `Usuarios.EmployeeID` → `Empleados` (`FK__Usuarios__Employ__07C12930`). SQL Server **no**
crea índices automáticamente para las FK. El join empleado→cuenta es frecuente
(`ImpersonationService.cs:47`, `AppUserDirectory.cs:35`, `BukSyncService.cs:954`).

```sql
CREATE NONCLUSTERED INDEX IX_Usuarios_EmployeeID ON dbo.Usuarios (EmployeeID);
```

**Beneficio:** joins y la comprobación de borrado en cascada lógica del sync.

### 3.4 `Vacaciones_Alertas` — consulta por aprobador

**Consulta que lo motiva** (`VacationAlertQueryService.cs:22,99`): el panel filtra por
`AprobadorEmployeeID` y `Estado`. El único índice único empieza por `Periodo`, no por aprobador.

```sql
CREATE NONCLUSTERED INDEX IX_Vacaciones_Alertas_Aprobador_Estado
    ON dbo.Vacaciones_Alertas (AprobadorEmployeeID, Estado)
    INCLUDE (Periodo, Tipo, FechaVencePlan, CerradaEl);
```

### 3.5 `EmpleadoPeriodos` — falta índice por empleado

**Evidencia:** no hay índice sobre `EmployeeID` en el modelo EF; el script 70 añade
`IX_EmpleadoPeriodos_Empleado_Fechas (EmployeeID, FechaCese)` — **si se aplicó**. Consultas frecuentes:
`VacationMatrixService.cs:31`, `VacationPeriodRollover.cs:34`, `VacationQueueService.cs:113`.

**Acción:** verificar si el índice del script 70 existe; si no, crearlo. No se propone duplicarlo.

### 3.6 `Vacaciones_Conciliacion` — conteo por estado

**Consulta que lo motiva** (`RemuneracionesWorkbenchService.cs:59`): agrega por `Estado`.

```sql
CREATE NONCLUSTERED INDEX IX_Conciliacion_Estado ON dbo.Vacaciones_Conciliacion (Estado) INCLUDE (EmployeeID, Periodo);
```

**Prioridad baja:** la tabla se vacía y repuebla por lote (`ExecuteDelete` + `AddRange`), así que el
beneficio depende de si se consulta el panel con frecuencia.

## 4. Índices candidatos a **revisar o retirar**

### 4.1 `IX_Ledger_EsVigente` (`EsVigente`) — baja selectividad

`EsVigente` es `bit` y la mayoría de filas son `1`. Un índice sobre un `bit` casi constante no ayuda al
optimizador y añade coste en cada escritura de la consolidación (que inserta por lotes).

**Antes de retirarlo, comprobar** `sys.dm_db_index_usage_stats`: si `user_seeks + user_scans = 0` y
`user_updates` es alto, es candidato claro. **No se retira sin ese dato.**

### 4.2 `IX_UserPortals_UserID_PortalID` — duplicado del clúster

La PK `PK_UserPortals` ya es `(UserID, PortalID)`, que en SQL Server es el índice clúster. El índice no
clúster `IX_UserPortals_UserID_PortalID` sobre las **mismas columnas y en el mismo orden** no aporta nada
al optimizador y sí coste de escritura.

**Evidencia:** `PortalConfiguration.cs:47` lo declara con el comentario «evita escanear la tabla puente»,
pero el clúster ya lo hace. El script `14:44-45` lo crea condicionalmente.

**Candidato a retiro de bajo riesgo** (índice, no tabla). Requiere aprobación de esquema.

### 4.3 Índices de tablas sin uso

`IX_MovAudit_Movimiento` (`Vacaciones_Movimientos_Auditoria`), `IX_Cierre_*` (`Vacaciones_Cierres`),
`IX_StgReporteExcel_*`, `IX_Auditoria_Discrepancias_EmployeeID` (tabla inexistente): **no se tocan**.
Siguen la suerte de su tabla en el [plan](10-plan-limpieza-progresivo.md); quitarlos antes no aporta y
complica la reversión.

## 5. Estadísticas

| Situación | Acción | Por qué |
|---|---|---|
| Tras la consolidación C4 (inserciones por lote) | `UPDATE STATISTICS dbo.Vacaciones_LedgerFinal WITH FULLSCAN` | El consolidado borra e inserta por lotes (`VacationLedgerConsolidatorService.cs:851-878`); las estadísticas quedan desactualizadas y el plan elige mal |
| Tras la importación de la Base Maestra | `UPDATE STATISTICS dbo.Vacaciones_ReporteExcel` | Un lote añade miles de filas de golpe (4,271 declaradas en `40:5`) |
| Tras el sync de Buk | `UPDATE STATISTICS dbo.Empleados` / `dbo.Solicitudes_Vacaciones` | Upsert masivo de todo el padrón |
| Índices filtrados | `UPDATE STATISTICS … WITH FULLSCAN` sobre el índice | Las estadísticas filtradas necesitan refresco explícito para que el optimizador use el índice filtrado |

**Recomendación:** no activar `AUTO_UPDATE_STATISTICS_ASYNC` sin medir; en una BD con ventanas de sync
nocturno el coste es bajo y suele ser beneficioso.

## 6. Mantenimiento de índices

| Operación | Umbral | Frecuencia | Notas |
|---|---|---|---|
| `REORGANIZE` | fragmentación 10 % – 30 % | semanal | siempre `ONLINE = ON` si la edición lo permite |
| `REBUILD` | fragmentación > 30 % | semanal/mensual | `ONLINE = ON`, `SORT_IN_TEMPDB = ON` |
| `UPDATE STATISTICS` | tras cargas masivas | por evento | ver §5 |
| `CHECKDB` | — | semanal | `WITH DATA_PURITY` en ventana de mantenimiento |

**Tablas que más crecen** (candidatas a ventana dedicada): `Vacaciones_LedgerFinal` (empleados ×
periodos × 3 tipos), `Vacaciones_ReporteExcel` (por lote), `Vacaciones_Movimientos` (histórico
inmutable), `IntegrationRuns`/`SyncBukLog` (bitácoras, candidatas a purga por antigüedad).

**Fill factor:** `Vacaciones_Movimientos` y `Vacaciones_LedgerFinal` reciben inserciones con clave
creciente (identity), así que el valor por defecto (100) es correcto. **No** bajar el fill factor en
tablas de solo lectura.

## 7. Recomendaciones de diseño que no son índices

1. **Purga de bitácoras:** no existe política de retención para `IntegrationRuns`, `SyncBukLog`,
   `Vacaciones_Notificaciones` (enviadas) ni `Log_Impersonation`. Definir retención (p. ej. 12–24 meses)
   con un job que borre por fecha **con aprobación**. `Log_Impersonation` **no** se toca salvo su ciclo
   de vida (`AGENTS.md` §4); su purga debe decidirse explícitamente.
2. **Compresión:** evaluar `DATA_COMPRESSION = PAGE` en `Vacaciones_Movimientos`,
   `Vacaciones_LedgerFinal` e `Indicadores_Snapshot_Mensual` (mucho dato numérico repetido). Requiere
   edición que lo soporte y medición de CPU.
3. **Sin particionado todavía:** los volúmenes actuales (padrón de ~3.000 empleados según la lista del
   script 55) no lo justifican. Revisar cuando `Vacaciones_Movimientos` supere varias decenas de millones
   de filas.
4. **Sin `Temporal`/CDC:** no hay tablas system-versioned; la auditoría es de aplicación. No se propone
   introducirlo.

## 8. Cómo validar estas propuestas antes de aplicarlas

1. Ejecutar [`verificacion/06_uso_indices_y_estadisticas.sql`](verificacion/06_uso_indices_y_estadisticas.sql)
   y quedarse con los índices con **0 lecturas y muchas escrituras** (candidatos a retiro) y las tablas
   con **más scans** (candidatos a índice nuevo).
2. Capturar los planes reales de las 5 consultas citadas en §3 con `SET STATISTICS IO, TIME ON`.
3. Crear los índices en un entorno de copia, medir y comparar. **Ningún índice se crea en producción sin
   ese paso.**
