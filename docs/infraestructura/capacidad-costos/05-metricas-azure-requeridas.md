# 05 · Métricas Azure requeridas y modelo de proyección de costos

> Este documento define **qué medir en Azure** para convertir la evidencia del repositorio
> (`01`–`04`) en una proyección financiera sustentada hasta **diciembre de 2030**.
> **No se accedió a Azure.** Todo lo marcado **[PENDIENTE]** debe extraerse con los permisos adecuados.
> No se ejecutó ningún cambio.

---

## 1. Objetivo y principio

La proyección de costo de Ibr.Management depende de **cuatro palancas**:

```
Costo total = Costo App Service
            + Costo Azure SQL (cómputo vCore-s/DTU + almacenamiento + backup)
            + Costo servicios de soporte (Key Vault, Log Analytics, egress)
            + Costo de integraciones externas (no facturado por Azure)
```

El repositorio demuestra que el **almacenamiento crece moderadamente** y que el **cómputo** (jobs,
pool, sincronización) es el verdadero driver (`04-riesgos-escalabilidad.md`). Por eso la prioridad de
medición es: **CPU/IO/sesiones de SQL + horas de App Service + vCore-segundos + auto-pausas**.

---

## 2. Inventario de recursos Azure a identificar **[PENDIENTE]**

| Recurso | Qué registrar | Comando de solo lectura |
|---|---|---|
| Suscripción / tenant | subscriptionId, tenantId, región | `az account show` |
| Resource Group(s) | nombre, región, tags | `az group list -o table` |
| App Service Plan | SKU, nº de instancias, autoscale | `az appservice plan list -o table` |
| App Service (Web App) | runtime, `alwaysOn`, `healthCheckPath`, slots | `az webapp show`; `az webapp config show` |
| Azure SQL Server | región, versión, firewall | `az sql server list -o table` |
| Azure SQL Database | SKU/edición, vCores/DTU, serverless, auto-pause delay, max size | `az sql db show` |
| Azure SQL Elastic Pool (si aplica) | vCores, límites | `az sql elastic-pool list` |
| Key Vault | SKU, operaciones | `az keyvault list -o table` |
| Log Analytics / App Insights | retención, ingestión | `az monitor log-analytics workspace list` |
| Almacenamiento de backups | LTR, retención | `az sql db ltr-policy show` |
| Red / Private Endpoints | salida, firewall | `az network private-endpoint list` |

Comandos concretos (reemplazar placeholders):

```powershell
az account show -o json

# SQL
az sql server list -o table
az sql db list --server <server> --resource-group <rg> -o table
az sql db show --name <db> --server <server> --resource-group <rg> -o json
# -> observar: sku.name, sku.tier, sku.capacity, autoPauseDelay, minCapacity, maxSizeBytes, zoneRedundant

# App Service
az appservice plan list -o table
az webapp show --name <app> --resource-group <rg> -o json
az webapp config show --name <app> --resource-group <rg> -o json
# -> observar: alwaysOn, healthCheckPath, numberOfWorkers, sku

# Métricas (ejemplo CPU SQL, últimos 30 días, granularidad 1 h)
az monitor metrics list `
  --resource "/subscriptions/<sub>/resourceGroups/<rg>/providers/Microsoft.Sql/servers/<server>/databases/<db>" `
  --metric "cpu_percent" "dtu_consumption_percent" "storage" "workers_percent" "sessions_percent" `
  --interval PT1H --start-time 2026-11-01T00:00:00Z --end-time 2026-12-01T00:00:00Z -o json
```

---

## 3. Métricas de Azure Monitor a recopilar

### 3.1 Azure SQL Database — namespace `Microsoft.Sql/servers/databases`

| Métrica | Unidad | Para qué | Umbral de atención |
|---|---|---|---|
| `cpu_percent` | % | Driver principal de vCore-s | > 70 % sostenido |
| `physical_data_read_percent` | % | IO de datos | > 70 % |
| `log_write_percent` | % | IO de log | > 70 % |
| `dtu_consumption_percent` | % | Si el SKU es DTU | > 70 % |
| `workers_percent` | % | Concurrencia de workers | > 70 % |
| `sessions_percent` | % | Concurrencia de sesiones | > 70 % |
| `storage` / `storage_percent` | bytes / % | Crecimiento real | Tendencia mensual |
| `sqlserver_process_memory_percent` | % | Memoria del motor | > 80 % |
| `connection_successful` / `connection_failed` | count | Salud de conexión | Fallos > 0 |
| `deadlock` / `blocked_by_firewall` | count | Bloqueos/red | > 0 recurrente |
| `full_backup_size_bytes` / `diff_*` / `log_*` | bytes | Costo de backup | Tendencia |
| `tempdb_log_used_percent` | % | Presión de tempdb | > 70 % |

### 3.2 App Service — namespace `Microsoft.Web/sites` y `serverfarms`

| Métrica | Para qué |
|---|---|
| `CpuPercentage` | Saturación del proceso único |
| `MemoryPercentage` / `AverageMemoryWorkingSet` | Presión de RAM (feeds Buk + snapshots) |
| `WorkingSet` | Consumo absoluto |
| `Requests` | Volumen de uso |
| `HttpResponseTime` | Latencia percibida (picos de sync) |
| `Http5xx` | Errores bajo carga |
| `Threads` / `AppConnections` | Concurrencia |
| `BytesReceived` / `BytesSent` | Egress (costo de red) |
| `InstanceCount` | Escalado |
| `DiskQueueLength` | IO del plan |

### 3.3 Auto-pausa / reanudación (Azure SQL Serverless)

La pausa no es una métrica directa; se infiere de:

| Fuente | Qué buscar |
|---|---|
| **Activity Log** (`AzureActivity`) | Operaciones `.../PAUSE/ACTION` y `.../RESUME/ACTION` (o "Pause database"/"Resume database") |
| `sys.dm_db_resource_stats` (en la BD) | Huecos de actividad y reanudaciones |
| `sys.resource_stats` (en `master`) | Series de 5 min; caídas a 0 |
| Azure Monitor → "Database wait statistics" | Esperas tras reanudar |

KQL sugerido (Log Analytics, si los logs de Activity están exportados):

```kusto
AzureActivity
| where OperationNameValue has_any ("PAUSE", "RESUME")
| where ResourceProviderValue =~ "MICROSOFT.SQL"
| project TimeGenerated, OperationNameValue, ResourceId, Caller, ResultType
| order by TimeGenerated desc
```

### 3.4 KQL de capacidad (Azure Monitor)

```kusto
// SQL: CPU, IO, workers, sesiones por hora y recurso
AzureMetrics
| where ResourceProvider == "MICROSOFT.SQL"
| where MetricName in ("cpu_percent","physical_data_read_percent","log_write_percent",
                       "workers_percent","sessions_percent","storage")
| summarize Promedio = avg(Average), Maximo = max(Maximum)
    by Resource, MetricName, bin(TimeGenerated, 1h)
| order by TimeGenerated desc

// App Service: CPU, memoria, latencia, 5xx
AzureMetrics
| where ResourceProvider == "MICROSOFT.WEB"
| where MetricName in ("CpuPercentage","MemoryPercentage","HttpResponseTime","Http5xx","Requests")
| summarize Promedio = avg(Average), Maximo = max(Maximum)
    by Resource, MetricName, bin(TimeGenerated, 1h)
| order by TimeGenerated desc
```

> Si no hay Log Analytics, usar `az monitor metrics list` (§2) y exportar a CSV.

### 3.5 Azure Resource Graph (inventario)

```kusto
Resources
| where type =~ 'microsoft.sql/servers/databases'
| project name, resourceGroup, location, sku = sku.name, tier = sku.tier,
          capacity = sku.capacity, autoPauseDelay = properties.autoPauseDelay
| union (
    Resources
    | where type =~ 'microsoft.web/serverfarms'
    | project name, resourceGroup, location, sku = sku.name, tier = sku.tier,
            capacity = sku.capacity, autoPauseDelay = tostring(properties.maximumElasticWorkerCount)
)
```

---

## 4. Datos de uso funcional a extraer (complementan `03-auditoria-produccion.sql`)

| Dato | Fuente | Frecuencia | Uso |
|---|---|---|---|
| Empleados activos / cesados por mes | `Empleados` (`Status`, `FechaCese`) | mensual | Driver de filas |
| Solicitudes/mes | `Solicitudes_Vacaciones` | mensual | Driver de movimientos/planes |
| Movimientos/mes | `Vacaciones_Movimientos` | mensual | Driver del libro |
| Envíos/mes y tamaño de `CuerpoHtml` | `Planificacion_Envios` | mensual | Driver de almacenamiento |
| Evidencias de consolidación/mes | `Vacaciones_Consolidacion_Evidencia` | mensual | **Mayor incertidumbre** |
| Corridas de integración/mes | `IntegrationRuns` | mensual | Driver de vCore-s |
| Snapshots/mes | `Indicadores_Snapshot_Mensual` | mensual | Driver de filas |
| Ceses/mes y eventos de historial | `CesadoProceso`, `CesadoProcesoHistorial` | mensual | Driver de historial |
| Filas/MB por tabla | `03` §2 | mensual | Tendencia real |

---

## 5. Plantilla de recolección (completar con producción)

| # | Métrica | Valor medido | Periodo | Fuente | Estado |
|---|---|---|---:|---|---|
| M1 | Empleados activos | | hoy | `Empleados` | PENDIENTE |
| M2 | Tamaño total BD (GB) | | hoy | `03` §1 | PENDIENTE |
| M3 | Crecimiento mensual (GB/mes) | | 6–12 meses | `03` §5 | PENDIENTE |
| M4 | `cpu_percent` promedio / máx | | 30 días | Azure Monitor | PENDIENTE |
| M5 | `physical_data_read_percent` prom/máx | | 30 días | Azure Monitor | PENDIENTE |
| M6 | `sessions_percent` prom/máx | | 30 días | Azure Monitor | PENDIENTE |
| M7 | Auto-pausas / mes | | 30 días | Activity Log | PENDIENTE |
| M8 | Horas App Service activas / mes | | 30 días | Azure Monitor | PENDIENTE |
| M9 | CPU/memoria App Service prom/máx | | 30 días | Azure Monitor | PENDIENTE |
| M10 | vCore-segundos / mes | | 30 días | Cost Management | PENDIENTE |
| M11 | Costo mensual actual Azure | | 6–12 meses | Cost Management | PENDIENTE |
| M12 | `MinPoolSize` y `healthCheckPath` efectivos | | hoy | App Service config | PENDIENTE |
| M13 | Cron real de `employees`/`companies` | | hoy | `IntegrationEndpoints` | PENDIENTE |
| M14 | Tamaño de correos/JSON (prom/máx) | | hoy | `03` §9 | PENDIENTE |

---

## 6. Modelo de proyección financiera 2026–2030

### 6.1 Fórmulas

```
SQL_cómputo_mes  = vCore_segundos_mes × precio_vCore_segundo(región, moneda)
SQL_almacen_mes  = GB_almacenados_mes × precio_GB_mes
SQL_backup_mes   = GB_backup × precio_backup_GB
AppService_mes   = precio_plan_mes (o métricas de autoscale)
Soporte_mes      = KeyVault_ops + LogAnalytics_GB + Egress_GB + (otros)
Total_mes        = SQL_cómputo + SQL_almacen + SQL_backup + AppService + Soporte
```

> **Precios:** deben tomarse del **Azure Pricing Calculator** y de la **calculadora de ahorro por
> auto-pausa** para la región/moneda reales. No se fijan aquí para no inventar tarifas.

### 6.2 Drivers y sensibilidad

| Driver | Sensibilidad al costo | Cómo se reduce |
|---|---|---|
| vCore-segundos SQL | **Alta** | `MinPoolSize=0`, menos jobs, auto-pausa, SKU adecuado |
| Horas App Service | Media | Plan correcto; separar jobs si crece |
| GB almacenados | Baja-Media | Retención de logs/evidencias; compresión |
| Backup (LTR) | Media | Política de retención |
| Egress / Log Analytics | Baja | Retención y filtrado |
| Integraciones externas | Fuera de Azure | Acuerdos con Buk/Zoho |

### 6.3 Escenarios de proyección (estructura)

Usar tres escenarios alineados con `02-matriz-crecimiento-por-modulo.md` §5.3:

| Escenario | Empleados 2030 | Crecimiento datos | vCore-s | Supuesto de pausa |
|---|---:|---|---:|---|
| **Base** | ~3.400 | 2–6 GB acumulados | Moderado | Pausa efectiva en inactividad |
| **Alto** | ~4.500 | 6–11 GB | Alto | Pausa parcial |
| **Estrés** | ~5.000+ | 12–20 GB | Muy alto | Pausa poco efectiva |

Para cada escenario y cada año (2027, 2028, 2029, 2030), calcular:

1. **Filas/año** por módulo (modelo de `02` §5.2).
2. **GB acumulados** = GB actual + Σ crecimiento anual.
3. **vCore-s/año** = base medida (M10) × factor de crecimiento de jobs/empleados.
4. **Costo anual** = fórmula §6.1 con precios reales.
5. **Sensibilidad**: repetir con +25 %/−25 % en vCore-s y en GB.

### 6.4 Ejemplo de hoja de cálculo (plantilla)

| Año | Empleados | GB total | vCore-s/mes | Costo SQL/mes | Costo App/mes | Soporte/mes | **Total/mes** | **Total/año** |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 2026 (real) | PENDIENTE | PENDIENTE | PENDIENTE | PENDIENTE | PENDIENTE | PENDIENTE | PENDIENTE | PENDIENTE |
| 2027 | | | | | | | | |
| 2028 | | | | | | | | |
| 2029 | | | | | | | | |
| 2030 | | | | | | | | |

> La columna 2026 debe ser **medida**, no estimada. Sin M10/M11 no hay proyección defendible.

### 6.5 Reglas de decisión para 2030

1. Si el **almacenamiento** crece por debajo de ~20 GB, el costo dominante será **cómputo**, no storage.
2. Si la **pausa automática** es efectiva (M7 > 0 y horas activas bajas), el costo SQL puede caer
   significativamente frente a un SKU siempre activo.
3. Si aparecen **2+ instancias** de App Service o se externalizan jobs, revisar el modelo (nuevo
   componente de costo).
4. Si `Vacaciones_Consolidacion_Evidencia` o `Planificacion_Envios` superan el 50 % del tamaño, aplicar
   **retención/archivo** antes de escalar storage.

---

## 7. Checklist mínimo para entregar la proyección financiera

- [ ] Ejecutar `03-auditoria-produccion.sql` completo y guardar resultados.
- [ ] Extraer M1–M14 de §5.
- [ ] Confirmar SKU/región/auto-pause de Azure SQL y plan de App Service.
- [ ] Obtener precios oficiales (Pricing Calculator) para la región/moneda.
- [ ] Calcular escenarios Base/Alto/Estrés para 2027–2030.
- [ ] Documentar supuestos y sensibilidades.
- [ ] Validar con Finanzas/TI y firmar.

---

## 8. Advertencias

1. **No** cambiar `MinPoolSize`, health checks, SKUs ni jobs como parte de esta auditoría; los cambios
   requieren aprobación y ventana.
2. Los **precios** y la **región** son la mayor fuente de error de una proyección; deben provenir de
   fuentes oficiales, no del repositorio.
3. Los volúmenes de `02` son **estimaciones**; la proyección final debe reemplazarlos por M1–M14.
4. El estado actual de pausa es **[PENDIENTE]**: el código sugiere que hoy **no** pausa por
   `MinPoolSize=5` (`04` §2), pero solo Azure Monitor lo confirma.
